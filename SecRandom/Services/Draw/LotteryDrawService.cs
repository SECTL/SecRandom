using System.Globalization;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Abstraction.Services.Messaging;
using SecRandom.Core.Abstraction.Services.Pipeline;
using SecRandom.Core.Abstraction.Services.Presentation;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Draw;
using SecRandom.Core.Interfaces;
using SecRandom.Core.Models.Orchestration;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Orchestration;
using SecRandom.Core.Services.Profiles;
using SecRandom.Core.Services.Stats;
using SecRandom.Services.Verification;
using SecRandom.Shared.Extensions;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Services.Draw;

public sealed record LotteryPrizeProgress(Prize Prize, int DrawnCount, int RemainingCount);

// 页面要区分奖品不足和无法分配成员；插件仍沿用原来的可空结果契约。
internal readonly record struct LotteryDrawAttempt<T>(T? Result, bool InsufficientStudents = false) where T : class;

public sealed record LotteryDrawSnapshot(
    IReadOnlyList<string> PrizePoolNames,
    IReadOnlyList<string> StudentListNames,
    IReadOnlyList<string> Groups,
    IReadOnlyList<string> Genders,
    IReadOnlyList<Prize> Prizes,
    IReadOnlyList<Prize> Remaining,
    IReadOnlyList<Student> EligibleStudents)
{
    public int TotalCount { get; init; }
    public int RemainingCount { get; init; }
    internal OrchestrationSelection? ActiveOrchestration { get; init; }
    internal bool HasDeferredStock { get; init; }
    internal bool IsInventory { get; init; }
    internal bool TracksRound { get; init; }
    public IReadOnlyList<LotteryPrizeProgress> Progress { get; init; } = [];
}

public sealed record LotteryDrawRequest(
    string PrizePoolName,
    string StudentListName,
    string Group,
    string Gender,
    int Count,
    string CourseName,
    string? HistoryGroup = null,
    bool DrawGroups = false)
{
    internal string Tag { get; init; } = string.Empty;
    internal DrawPresentationChannel Channel { get; init; } = DrawPresentationChannel.Lottery;
}

public sealed record LotteryDrawResult(
    IReadOnlyList<Prize> Prizes,
    IReadOnlyList<Student> AssignedStudents,
    Guid PrizeProofId,
    string DrawRoundId,
    string? Note = null,
    bool SuppressPresentation = false);

/// <summary>One "no roster" number draw for the lottery page; members may still be assigned from a roster.</summary>
public sealed record LotteryNumberDrawRequest(
    int RangeStart,
    int RangeEnd,
    int Count,
    string CourseName,
    string StudentListName,
    string Group,
    string Gender,
    string? HistoryGroup = null);

public sealed record LotteryNumberDrawResult(
    IReadOnlyList<Prize> Numbers,
    IReadOnlyList<Student> AssignedStudents,
    Guid PrizeProofId,
    string DrawRoundId,
    string? Note = null,
    bool SuppressPresentation = false);

public sealed record LotteryNumberSnapshot(int RangeStart, int RangeEnd, IReadOnlyList<Prize> Remaining)
{
    internal bool ProgressUnavailable { get; init; }
    public int TotalCount => !ProgressUnavailable && RosterSelection.IsValidRange(RangeStart, RangeEnd) ? RangeEnd - RangeStart + 1 : 0;
    public int RemainingCount => Remaining.Count;
    public IReadOnlyList<LotteryPrizeProgress> Progress { get; init; } = [];
}

/// <summary>
/// Shared lottery use case. It preserves one transactional draw round for prizes and assignments.
/// </summary>
public sealed class LotteryDrawService(
    MainConfigHandler configHandler,
    IProfileService profileService,
    IProfileCatalogManager profileCatalogManager,
    IDrawTemporaryRecordService temporaryRecords,
    IDrawCommitService drawCommits,
    VerificationDrawCoordinator verification,
    PlatformUsageReportService usageReport,
    ILogger<LotteryDrawService> logger,
    IDrawPipelineService? pipeline = null,
    IPluginEventBus? eventBus = null,
    IRandomNumberStatisticsService? randomNumberStatistics = null,
    IHistoryGroupCatalog? historyGroupCatalog = null,
    IOrchestrationStore? orchestrationStore = null,
    OrchestrationScheduler? orchestrationScheduler = null,
    IRandomSource? randomSource = null,
    RosterRuleService? rules = null)
{
    public LotteryDrawSnapshot GetSnapshot(
        string studentListName,
        string group,
        string gender,
        string courseName = "",
        string? prizePoolName = null)
    {
        // 刷新页面时不能抢占闪抽等会话的活动档案；名单和临时计数必须来自同一个选择。
        try { return ReadSnapshot(studentListName, group, gender, courseName, prizePoolName ?? GetPrizePoolName(),
            includeOptions: true, includeProgress: true); }
        catch (DrawProgressReadException)
        {
            return new(profileCatalogManager.GetPrizeListNames(), profileCatalogManager.GetStudentListNames(), [], [], [], [], []);
        }
    }

    internal LotteryDrawSnapshot GetDrawSnapshot(string studentListName, string group, string gender, string courseName,
        string prizePoolName, bool includeProgress = false, string tag = "",
        DrawPresentationChannel channel = DrawPresentationChannel.Lottery)
    {
        try { return ReadSnapshot(studentListName, group, gender, courseName, prizePoolName, includeProgress: includeProgress, tag: tag, channel: channel); }
        catch (DrawProgressReadException) { return new([], [], [], [], [], [], []); }
    }

    internal LotteryDrawSnapshot ReadSnapshot(string studentListName, string group, string gender, string courseName,
        string prizePoolName, bool includeOptions = false, bool includeProgress = false, string tag = "",
        DrawPresentationChannel channel = DrawPresentationChannel.Lottery)
    {
        using var scope = rules?.Use(new DrawListKey(prizePoolName, true));
        using var recipients = UseStudentRules(studentListName);
        var prizes = GetPoolPrizes(prizePoolName, tag);
        var settings = configHandler.Data.EffectiveLotterySettings;
        var counts = temporaryRecords.GetPrizeCounts(prizePoolName);
        var roster = GetRosterStudents(studentListName);
        var students = GetEligibleStudents(studentListName, group, gender, roster);
        // 插件候选集过滤器同时作用于奖池与参与学生（与点名通道共用同一套过滤点）。
        var filtered = pipeline?.ApplyFilters(
            BuildLotteryContext(group, gender, courseName, 0, studentListName, prizePoolName, channel), students, prizes);
        if (filtered is not null)
        {
            prizes = [.. filtered.Prizes.DistinctBy(ProfileRecordIdentity.EnsureRecordId)];
            students = [.. filtered.Students.DistinctBy(ProfileRecordIdentity.EnsureRecordId)];
        }
        var profile = settings.DrawMode == DrawMode.Orchestrated && orchestrationScheduler is not null
            ? OrchestrationSelection.ForList(configHandler.Data.EffectiveLotterySettings, orchestrationStore, new(prizePoolName, true))
            : null;
        var mode = profile is null ? DrawModeSelection.ResolveRepeatPolicy(settings) : DrawMode.Orchestrated;
        if (profile is null && DrawCandidateFilter.UsesPrizeWeights(settings))
            prizes = prizes.Where(DrawCandidateFilter.HasPositiveWeight).ToArray();
        var remaining = DrawCandidateFilter.FilterEligiblePrizes(prizes, counts, settings.DrawType,
            DrawRepeatPolicy.ResolveThreshold(mode, settings.HalfRepeat)).OrderForList().ToArray();
        var inventory = settings.DrawType == LotteryDrawType.Count;
        var selection = profile is null ? null : OrchestrationSelection.Resolve(profile, orchestrationStore!,
            remaining.Select(p => p.RecordId), counts, allowAdvance: tag.Length == 0, inventory: inventory);
        var deferred = selection is not null && inventory && remaining.Any(p => !selection.Eligible.Contains(p.RecordId)
            && (!profile!.Rules.Exclude || profile.FindMember(p.RecordId)?.IsExcluded != true));
        if (selection is not null) remaining = remaining.Where(p => selection.Eligible.Contains(p.RecordId)).ToArray();
        var progress = includeProgress ? BuildPrizeProgress(prizes.OrderForList(), counts, settings.DrawType, mode, settings.HalfRepeat) : [];
        if (includeProgress && selection is not null)
            progress = progress.Select(row => row with
            {
                RemainingCount = !selection.Eligible.Contains(row.Prize.RecordId) ? 0 : inventory ? row.RemainingCount : 1,
                DrawnCount = !inventory && selection.StartsNewRound ? 0 : row.DrawnCount
            }).ToArray();
        return new LotteryDrawSnapshot(
            includeOptions ? profileCatalogManager.GetPrizeListNames() : [],
            includeOptions ? profileCatalogManager.GetStudentListNames() : [],
            includeOptions ? GetStudentScopeValues(roster, student => student.Group) : [],
            includeOptions ? GetStudentScopeValues(roster, student => student.Gender) : [],
            prizes,
            remaining,
            students)
        {
            IsInventory = inventory,
            TracksRound = selection is null && (inventory || mode == DrawMode.NoRepeat),
            TotalCount = inventory ? CountUnits(prizes, null) : prizes.Length,
            RemainingCount = inventory ? CountUnits(remaining, counts) : remaining.Length,
            Progress = progress,
            ActiveOrchestration = selection,
            HasDeferredStock = deferred
        };
    }

    private static int CountUnits(IEnumerable<Prize> prizes, IReadOnlyDictionary<string, int>? counts) =>
        (int)Math.Min(int.MaxValue, prizes.Sum(prize => Math.Max(0L, (long)prize.Count -
            (counts?.GetValueOrDefault(ProfileRecordIdentity.EnsureRecordId(prize)) ?? 0))));

    public void SwitchPrizePool(string name, bool persistAsDefault = true)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;

        PrepareList(name);
        if (string.Equals(name, profileService.PrizeListConfig?.Name, StringComparison.Ordinal))
            return;

        profileService.LoadPrizeProfile(name);
        if (persistAsDefault)
            profileCatalogManager.SetDefaultPrizePool(name);
    }

    internal void PrepareList(string name)
    {
        using var scope = rules?.Use(new DrawListKey(name, true));
        if (configHandler.Data.EffectiveLotterySettings.ClearRecord == ClearRecordMode.Restarted)
            temporaryRecords.ClearPrizeListOnce(name);
    }

    private IDisposable? UseStudentRules(string name) => string.IsNullOrWhiteSpace(name)
        ? null : rules?.Use(new DrawListKey(name, false));

    public void SwitchStudentList(string name, bool persistAsDefault = true)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;

        using var scope = UseStudentRules(name);
        if (configHandler.Data.EffectiveRollCallSettings.ClearRecord == ClearRecordMode.Restarted)
            temporaryRecords.ClearStudentListOnce(name);
        if (string.Equals(name, profileService.StudentListConfig?.Name, StringComparison.Ordinal))
            return;

        profileService.LoadStudentProfile(name);
        if (persistAsDefault)
            profileCatalogManager.SetDefaultStudentList(name);
    }

    public void ClearTemporaryRecords(string prizePoolName, string? studentListName = null)
    {
        temporaryRecords.ClearPrizeList(prizePoolName);
        NotifyPrizeReset(prizePoolName);
        if (!string.IsNullOrWhiteSpace(studentListName))
        {
            temporaryRecords.ClearStudentList(studentListName);
            NotifyRecipientReset(studentListName);
        }
    }

    public async Task<LotteryDrawResult?> DrawAsync(LotteryDrawRequest request, CancellationToken cancellationToken = default) =>
        (await TryDrawAsync(request, cancellationToken).ConfigureAwait(false)).Result;

    internal async Task<LotteryDrawAttempt<LotteryDrawResult>> TryDrawAsync(
        LotteryDrawRequest request, CancellationToken cancellationToken = default, PendingDrawColumn? pending = null)
    {
        if (request.Count <= 0)
            return default;

        using var scope = rules?.Use(new DrawListKey(string.IsNullOrWhiteSpace(request.PrizePoolName)
            ? GetPrizePoolName() : request.PrizePoolName, true));
        using var recipients = UseStudentRules(request.StudentListName);
        using var drawTrace = DrawExecutionTrace.BeginIfMissing(logger, "lottery");
        using (DrawExecutionTrace.Measure("lottery.profile-switch"))
            SwitchPrizePool(request.PrizePoolName, persistAsDefault: pending is null);
        var hasStudentAssignment = !string.IsNullOrWhiteSpace(request.StudentListName);
        if (hasStudentAssignment)
        {
            using (DrawExecutionTrace.Measure("lottery.student-profile-switch"))
                SwitchStudentList(request.StudentListName);
        }

        var prizePoolName = string.IsNullOrWhiteSpace(request.PrizePoolName) ? GetPrizePoolName() : request.PrizePoolName;
        LotteryDrawSnapshot snapshot;
        using (DrawExecutionTrace.Measure("lottery.snapshot"))
            snapshot = GetDrawSnapshot(request.StudentListName, request.Group, request.Gender, request.CourseName,
                prizePoolName, tag: request.Tag, channel: request.Channel);
        if (snapshot.RemainingCount == 0)
            return default;
        var count = Math.Min(request.Count, snapshot.RemainingCount);
        // 普通库存多抽的证明需要每一份库存占一个候选项。无法放入数组时在展开前结束，
        // 单抽使用压缩权重，编排只展开本次所需数量，均不受库存总量限制。
        if (count > 1 && snapshot.ActiveOrchestration is null && snapshot.RemainingCount > Array.MaxLength
            && configHandler.Data.EffectiveLotterySettings.DrawType == LotteryDrawType.Count)
            return default;
        using var fallback = snapshot.ActiveOrchestration is null && configHandler.Data.EffectiveLotterySettings.DrawMode == DrawMode.Orchestrated
            ? configHandler.Data.UseSampledFallback(isPrize: true) : null;
        var plan = PrepareOrchestration(snapshot, count);
        if (plan is not null)
        {
            if (plan.Order.Count == 0) return default;
            count = Math.Min(count, plan.Order.Count);
        }
        var groupCandidates = request.DrawGroups && hasStudentAssignment
            ? GetEligibleGroups(request.Gender, request.CourseName, request.StudentListName, prizePoolName)
            : [];
        if (hasStudentAssignment && (request.DrawGroups ? groupCandidates.Count : snapshot.EligibleStudents.Count) < count)
            return new(null, InsufficientStudents: true);

        VerificationDrawOutcome<Prize>? prizes;
        using (DrawExecutionTrace.Measure("lottery.verified-draw"))
        {
            if (plan is not null)
            {
                prizes = await verification.DrawOrchestratedPrizesAsync(
                    plan.Order.Take(count).ToArray(),
                    plan.Round,
                    plan.RoundCount,
                    DrawProofExportContext.ForPrizes(prizePoolName),
                    cancellationToken,
                    countMode: configHandler.Data.EffectiveLotterySettings.DrawType == LotteryDrawType.Count,
                    rosterMethod: snapshot.ActiveOrchestration!.Profile.RosterMethod).ConfigureAwait(false);
            }
            else
            {
                prizes = await verification.DrawPrizesAsync(count,
                    temporaryRecords.GetPrizeCounts(prizePoolName), snapshot.Remaining,
                    DrawProofExportContext.ForPrizes(prizePoolName),
                    request.HistoryGroup,
                    cancellationToken).ConfigureAwait(false);
            }
        }
        if (prizes is null)
            return default;
        IReadOnlyList<Student> assigned = [];
        VerificationDrawOutcome<Student>? assignedOutcome = null;
        if (hasStudentAssignment)
        {
            // 附带分配不执行点名编排，筛选和证明都使用接收名单的抽样重复规则。
            var settings = configHandler.Data.EffectiveRollCallSettings;
            var repeat = DrawModeSelection.ResolveRepeatPolicy(settings);
            using (DrawExecutionTrace.Measure("lottery.student-assignment-draw"))
                assignedOutcome = request.DrawGroups
                    ? await verification.DrawGroupsAsync(count, groupCandidates, DrawSettingsType.RollCall,
                        DrawProofExportContext.ForStudents(request.StudentListName, request.Group, request.Gender, request.CourseName),
                        parentProofId: prizes.Proof.ProofId, courseName: request.CourseName, historyGroup: request.HistoryGroup,
                        drawMode: repeat, halfRepeat: settings.HalfRepeat, channel: "lottery", cancellationToken: cancellationToken).ConfigureAwait(false)
                    : await verification.DrawStudentsAsync(count, snapshot.EligibleStudents, DrawSettingsType.RollCall,
                        DrawProofExportContext.ForStudents(request.StudentListName, request.Group, request.Gender, request.CourseName),
                        prizes.Proof.ProofId, request.CourseName, request.HistoryGroup, cancellationToken,
                        drawModeOverride: repeat,
                        channel: "lottery").ConfigureAwait(false);
            if (assignedOutcome is null)
                return new(null, InsufficientStudents: true);
            assigned = assignedOutcome.Winners;
            if (assigned.Count != prizes.Winners.Count)
                return new(null, InsufficientStudents: true);
        }

        // 插件结果后处理器：同点名通道，只能批注 / 决定是否写历史 / 是否让宿主跳过自己的呈现动画，
        // 抽出的奖与分配名单本身不允许改——抽取证明已经生成，改写会破坏凭证与审计链。
        DrawResultEdit? edit;
        using (DrawExecutionTrace.Measure("lottery.plugin-postprocess"))
            edit = DrawResultPostProcessor.Apply(
                pipeline,
                BuildLotteryContext(request.Group, request.Gender, request.CourseName, count, request.StudentListName, prizePoolName, request.Channel),
                new DrawResultEdit(assigned, prizes.Winners),
                logger,
                "抽奖");

        var recordGroup = HistoryRecordGroup.Resolve(historyGroupCatalog, logger, HistoryGroupKind.Lottery,
            request.Channel == DrawPresentationChannel.QuickDraw ? configHandler.Data.EffectiveQuickDrawSettings.HistoryGroup
                : configHandler.Data.EffectiveLotterySettings.HistoryGroup, request.HistoryGroup);
        // 抽奖附带抽中的学生在学生历史里另算一条通道：未按组筛选时落点名通道的默认记录组，
        // 而不是奖池那一组的名字（两边是两份独立的历史文件，组名互不可见）。
        var studentRecordGroup = HistoryRecordGroup.Resolve(historyGroupCatalog, logger, HistoryGroupKind.RollCall,
            configHandler.Data.EffectiveRollCallSettings.HistoryGroup, request.HistoryGroup);
        // 验证期间闪抽或其他入口可能已切换档案，不能将本次结果写进另一份历史。
        if (profileService.PrizeListConfig?.Name != prizePoolName ||
            (hasStudentAssignment && profileService.StudentListConfig?.Name != request.StudentListName))
            return default;
        var commit = new LotteryDrawCommit(
                prizes.Winners,
                pending?.DrawTime ?? DateTime.Now,
                count,
                prizePoolName,
                assigned,
                hasStudentAssignment ? request.StudentListName : null,
                request.Group,
                request.Gender,
                (int)configHandler.Data.EffectiveLotterySettings.DrawType,
                (int)configHandler.Data.EffectiveRollCallSettings.DrawType,
                request.CourseName,
                pending?.RoundId ?? edit?.OverrideRoundId,
                request.HistoryGroup,
                recordGroup,
                studentRecordGroup,
                request.DrawGroups ? assigned.Select(student => student.Group.Trim()).ToArray() : null,
                request.DrawGroups && configHandler.Data.EffectiveLotterySettings.ShowGroupMember)
        {
            StartNewRound = snapshot.ActiveOrchestration?.StartsNewRound == true &&
                            configHandler.Data.EffectiveLotterySettings.DrawType != LotteryDrawType.Count
        };
        string roundId;
        if (pending is not null)
        {
            roundId = pending.RoundId;
            pending.Lottery = edit?.SuppressHistory == true ? null : commit;
            pending.Publish = Publish;
        }
        else
        {
            using (DrawExecutionTrace.Measure("lottery.history-commit"))
                roundId = edit?.SuppressHistory == true
                    ? edit.OverrideRoundId ?? string.Empty
                    : drawCommits.CommitLotteryDraw(commit);
            Publish();
        }
        return new(new LotteryDrawResult(prizes.Winners, assigned, prizes.Proof.ProofId, roundId,
            edit?.Note, edit?.SuppressPresentation ?? false));

        void Publish()
        {
            using (DrawExecutionTrace.Measure("lottery.proof-publish"))
            {
                PublishProof(prizes);
                if (assignedOutcome is not null)
                    PublishProof(assignedOutcome);
            }
            // 实物库存耗尽时等明确重置再推进，避免重置时跳过一轮。延后项尚有库存时只推进编排。
            if (request.Tag.Length == 0 && snapshot.ActiveOrchestration is { } selection)
            {
                var inventory = commit.PrizeDrawMethod == (int)LotteryDrawType.Count;
                var exhausted = count >= snapshot.RemainingCount && (!inventory || snapshot.HasDeferredStock);
                selection.Complete(orchestrationStore!, exhausted);
                if (exhausted && !inventory) temporaryRecords.ClearPrizeList(prizePoolName);
            }
            usageReport.RecordLottery();
            using (DrawExecutionTrace.Measure("lottery.event-publish"))
                eventBus?.Publish(new HostEvents.DrawCompleted(
                    request.Channel, assigned, prizes.Winners,
                    hasStudentAssignment ? request.StudentListName : string.Empty,
                    prizePoolName, roundId, commit.DrawTime, count));
            DrawExecutionTrace.MarkMilestone("draw-service-result-ready");
        }
    }

    public void Reset(string studentListName, string group, string gender, bool drawGroups = false,
        string? prizePoolName = null)
    {
        prizePoolName ??= GetPrizePoolName();
        using var scope = rules?.Use(new DrawListKey(prizePoolName, true));
        // 编排里「重置」也算一轮：即使没抽完，也按用户的语义进入下一轮。
        if (configHandler.Data.EffectiveLotterySettings.DrawMode == DrawMode.Orchestrated
            && orchestrationStore is not null)
        {
            var profile = OrchestrationSelection.ForList(configHandler.Data.EffectiveLotterySettings, orchestrationStore, new(prizePoolName, true));
            if (profile is not null)
                orchestrationStore.SaveRuntime(AdvanceRuntime(profile, orchestrationStore.GetRuntime(profile)));
        }

        temporaryRecords.ClearPrizeList(prizePoolName);
        NotifyPrizeReset(prizePoolName);
        ResetRecipients(studentListName, group, gender, drawGroups);
    }

    internal void NotifyPrizeReset(string listName) => eventBus?.Publish(new DrawProgressReset(new(listName, true)));

    private void NotifyRecipientReset(string listName) => eventBus?.Publish(new DrawProgressReset(new(listName, false)));

    private void ResetRecipients(string studentListName, string group, string gender, bool drawGroups)
    {
        if (string.IsNullOrWhiteSpace(studentListName))
            return;

        if (string.IsNullOrEmpty(group) && string.IsNullOrEmpty(gender))
        {
            if (drawGroups)
                temporaryRecords.ClearGroups(studentListName);
            else
                temporaryRecords.ClearStudentScope(studentListName, gender, group);
            NotifyRecipientReset(studentListName);
            return;
        }

        var members = GetStudentPoolCandidates(studentListName, group, gender);
        if (drawGroups)
            temporaryRecords.ClearGroupMembers(studentListName, GroupDrawCandidates.Build(members).Select(item => item.Name));
        else
            temporaryRecords.ClearStudentMembers(studentListName, members.Select(student => ProfileRecordIdentity.EnsureRecordId(student)));
        NotifyRecipientReset(studentListName);
    }

    public bool ResetExhaustedTemporaryRecords(
        string studentListName,
        string group,
        string gender,
        bool assignStudents,
        bool drawGroups,
        bool numberPrizeMode,
        int numberRangeStart,
        int numberRangeEnd,
        string courseName,
        string? prizePoolName = null,
        DrawPresentationChannel channel = DrawPresentationChannel.Lottery)
    {
        prizePoolName ??= GetPrizePoolName();
        using var scope = numberPrizeMode ? null : rules?.Use(new DrawListKey(prizePoolName, true));
        using var recipients = UseStudentRules(studentListName);
        int totalCount;
        int remainingCount;
        if (numberPrizeMode)
        {
            var snapshot = GetNumberSnapshot(numberRangeStart, numberRangeEnd);
            totalCount = snapshot.TotalCount;
            remainingCount = snapshot.RemainingCount;
        }
        else
        {
            var snapshot = GetDrawSnapshot(studentListName, group, gender, courseName, prizePoolName, channel: channel);
            if (snapshot.ActiveOrchestration is not null && snapshot.RemainingCount == 0) return false;
            totalCount = snapshot.TotalCount;
            remainingCount = snapshot.RemainingCount;
        }

        if (totalCount <= 0 || (remainingCount <= 0 && !numberPrizeMode
                && configHandler.Data.EffectiveLotterySettings.DrawType == LotteryDrawType.Count))
            return false;

        var reset = false;
        if (remainingCount <= 0)
        {
            temporaryRecords.ResetPrizeList(numberPrizeMode ? NumberTickets.RecordScope : prizePoolName);
            if (!numberPrizeMode) NotifyPrizeReset(prizePoolName);
            reset = true;
        }

        if (!assignStudents || !string.IsNullOrEmpty(group) || !string.IsNullOrEmpty(gender))
            return reset;

        var studentPool = GetStudentPoolCandidates(studentListName, group, gender);
        if (drawGroups)
        {
            var groups = GroupDrawCandidates.Build(studentPool, gender);
            var settings = configHandler.Data.EffectiveRollCallSettings;
            if (groups.Count > 0 && GroupDrawCandidates.Eligible(groups, temporaryRecords.GetGroupCounts(studentListName),
                    settings.DrawMode == DrawMode.Orchestrated ? settings.SampledDrawMode : settings.DrawMode, settings.HalfRepeat).Count == 0)
            {
                temporaryRecords.ClearGroups(studentListName);
                NotifyRecipientReset(studentListName);
                reset = true;
            }
        }
        else if (studentPool.Count > 0
                 && GetEligibleStudents(studentListName, group, gender).Count == 0)
        {
            temporaryRecords.ClearStudentScope(studentListName, gender, group);
            NotifyRecipientReset(studentListName);
            reset = true;
        }

        return reset;
    }

    private static readonly CryptoRandomSource FallbackRandom = new();

    private LotteryOrchestrationPlan? PrepareOrchestration(LotteryDrawSnapshot snapshot, int count)
    {
        if (orchestrationScheduler is null || snapshot.ActiveOrchestration is not { } selection) return null;
        var profile = selection.Profile;
        var order = orchestrationScheduler.OrderRound(profile, profile.GetRound(selection.Round),
            snapshot.Remaining, selection.Counts, randomSource ?? FallbackRandom,
            configHandler.Data.EffectiveLotterySettings.DrawType == LotteryDrawType.Count, count);
        return new LotteryOrchestrationPlan(selection.Round, profile.EffectiveRoundCount, order);
    }

    private static OrchestrationRuntime AdvanceRuntime(OrchestrationProfile profile, OrchestrationRuntime runtime)
    {
        runtime.Round = runtime.Round >= profile.EffectiveRoundCount ? 1 : runtime.Round + 1;
        runtime.UpdatedAt = DateTime.UtcNow;
        return runtime;
    }

    private sealed record LotteryOrchestrationPlan(int Round, int RoundCount, IReadOnlyList<Prize> Order);

    /// <summary>Legacy display name for number draws. Storage uses a separate scope.</summary>
    public const string NumberPrizePoolName = "__number_prize_pool__";

    public LotteryNumberSnapshot GetNumberSnapshot(int rangeStart, int rangeEnd)
    {
        if (!RosterSelection.IsValidRange(rangeStart, rangeEnd))
            return new LotteryNumberSnapshot(rangeStart, rangeEnd, []);
        var prizes = NumberTickets.CreatePrizes(rangeStart, rangeEnd);
        var settings = configHandler.Data.EffectiveLotterySettings;
        IReadOnlyDictionary<string, int> counts;
        try { counts = temporaryRecords.GetPrizeCounts(NumberTickets.RecordScope); }
        catch (DrawProgressReadException) { return new(rangeStart, rangeEnd, []) { ProgressUnavailable = true }; }
        var mode = DrawModeSelection.ResolveRepeatPolicy(settings);
        var remaining = DrawCandidateFilter.FilterEligiblePrizes(
            prizes, counts, settings.DrawType,
            DrawRepeatPolicy.ResolveThreshold(mode, settings.HalfRepeat));
        return new LotteryNumberSnapshot(rangeStart, rangeEnd, remaining.ToArray())
        {
            Progress = BuildPrizeProgress(prizes, counts, settings.DrawType, mode, settings.HalfRepeat)
        };
    }

    private static IReadOnlyList<LotteryPrizeProgress> BuildPrizeProgress(
        IEnumerable<Prize> prizes,
        IReadOnlyDictionary<string, int> counts,
        LotteryDrawType drawType,
        DrawMode drawMode,
        int halfRepeat)
    {
        var threshold = DrawRepeatPolicy.ResolveThreshold(drawMode, halfRepeat);
        var displayThreshold = threshold <= 0 ? int.MaxValue : threshold;
        return prizes.Select(prize =>
        {
            var drawn = counts.GetValueOrDefault(ProfileRecordIdentity.EnsureRecordId(prize));
            var remaining = drawType == LotteryDrawType.Count
                ? Math.Max(0, prize.Count - drawn)
                : drawMode == DrawMode.Repeat
                    ? Math.Max(1, drawn + 1)
                    : Math.Max(0, displayThreshold - drawn);
            return new LotteryPrizeProgress(prize, drawn, remaining);
        }).ToArray();
    }

    public async Task<LotteryNumberDrawResult?> DrawNumbersAsync(LotteryNumberDrawRequest request,
        CancellationToken cancellationToken = default) =>
        (await TryDrawNumbersAsync(request, cancellationToken).ConfigureAwait(false)).Result;

    internal async Task<LotteryDrawAttempt<LotteryNumberDrawResult>> TryDrawNumbersAsync(LotteryNumberDrawRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Count <= 0)
            return default;

        using var drawTrace = DrawExecutionTrace.BeginIfMissing(logger, "lottery-number");
        using var recipients = UseStudentRules(request.StudentListName);
        // 数字证明使用区间内本轮仍可抽取的号码。
        var hasStudentAssignment = !string.IsNullOrWhiteSpace(request.StudentListName);
        if (hasStudentAssignment)
        {
            using (DrawExecutionTrace.Measure("lottery-number.student-profile-switch"))
                SwitchStudentList(request.StudentListName);
        }

        LotteryNumberSnapshot snapshot;
        using (DrawExecutionTrace.Measure("lottery-number.snapshot"))
            snapshot = GetNumberSnapshot(request.RangeStart, request.RangeEnd);
        if (snapshot.RemainingCount == 0)
            return default;
        var count = Math.Min(request.Count, snapshot.RemainingCount);
        IReadOnlyList<Student> eligible = hasStudentAssignment
            ? GetEligibleStudents(request.StudentListName, request.Group, request.Gender)
            : [];
        if (hasStudentAssignment && eligible.Count < count)
            return new(null, InsufficientStudents: true);

        VerificationDrawOutcome<Prize>? prizes;
        using (DrawExecutionTrace.Measure("lottery-number.verified-draw"))
            prizes = await verification.DrawNumberPrizesAsync(
                count, request.RangeStart, request.RangeEnd, snapshot.Remaining,
                DrawProofExportContext.ForPrizes(NumberPrizePoolName),
                cancellationToken).ConfigureAwait(false);
        if (prizes is null)
            return default;

        IReadOnlyList<Student> assigned = [];
        VerificationDrawOutcome<Student>? assignedOutcome = null;
        if (hasStudentAssignment)
        {
            using (DrawExecutionTrace.Measure("lottery-number.student-assignment-draw"))
                assignedOutcome = await verification.DrawStudentsAsync(count, eligible, DrawSettingsType.RollCall,
                    DrawProofExportContext.ForStudents(request.StudentListName, request.Group, request.Gender, request.CourseName),
                    prizes.Proof.ProofId, request.CourseName, request.HistoryGroup, cancellationToken,
                    drawModeOverride: DrawModeSelection.ResolveRepeatPolicy(configHandler.Data.EffectiveRollCallSettings),
                    channel: "lottery").ConfigureAwait(false);
            if (assignedOutcome is null)
                return new(null, InsufficientStudents: true);
            assigned = assignedOutcome.Winners;
            if (assigned.Count != prizes.Winners.Count)
                return new(null, InsufficientStudents: true);
        }

        DrawResultEdit? edit;
        using (DrawExecutionTrace.Measure("lottery-number.plugin-postprocess"))
            edit = DrawResultPostProcessor.Apply(
                pipeline,
                BuildLotteryNumberContext(
                    hasStudentAssignment ? request.StudentListName : string.Empty,
                    request.Group,
                    request.Gender,
                    request.CourseName,
                    count),
                new DrawResultEdit(assigned, prizes.Winners),
                logger,
                "数字抽奖");

        if (hasStudentAssignment && profileService.StudentListConfig?.Name != request.StudentListName)
            return default;
        string drawRoundId;
        using (DrawExecutionTrace.Measure("lottery-number.history-commit"))
            drawRoundId = edit?.SuppressHistory == true
                ? edit.OverrideRoundId ?? string.Empty
                : drawCommits.CommitNumberDraw(new NumberDrawCommit(
            hasStudentAssignment ? assigned : null,
            hasStudentAssignment ? request.StudentListName : null,
            request.Group,
            request.Gender,
            prizes.Winners,
            NumberTickets.RecordScope,
            DateTime.Now,
            count,
            request.RangeStart,
            request.RangeEnd));
        using (DrawExecutionTrace.Measure("lottery-number.proof-publish"))
        {
            PublishProof(prizes);
            if (assignedOutcome is not null)
                PublishProof(assignedOutcome);
        }

        randomNumberStatistics?.Record(
            "draw",
            request.RangeStart,
            request.RangeEnd,
            ExtractNumbers(prizes.Winners));
        usageReport.RecordLottery();
        using (DrawExecutionTrace.Measure("lottery-number.event-publish"))
            eventBus?.Publish(new HostEvents.DrawCompleted(
                DrawPresentationChannel.Lottery,
                assigned,
                prizes.Winners,
                hasStudentAssignment ? request.StudentListName : string.Empty,
                NumberPrizePoolName,
                drawRoundId,
                DateTime.Now,
                count) { IsNumberDraw = true });
        DrawExecutionTrace.MarkMilestone("draw-service-result-ready");
        return new(new LotteryNumberDrawResult(
            prizes.Winners, assigned, prizes.Proof.ProofId, drawRoundId,
            edit?.Note, edit?.SuppressPresentation ?? false));
    }

    public void ResetNumbers(string studentListName, string group, string gender,
        RandomNumberResetBehavior behavior = RandomNumberResetBehavior.TemporaryOnly)
    {
        temporaryRecords.ResetPrizeList(NumberTickets.RecordScope);
        ResetRecipients(studentListName, group, gender, drawGroups: false);
        if (behavior == RandomNumberResetBehavior.TemporaryAndStatistics)
            randomNumberStatistics?.Clear();
    }

    private DrawPipelineContext BuildLotteryContext(string group, string gender, string courseName, int requestedCount,
        string? studentListName = null, string? prizePoolName = null,
        DrawPresentationChannel channel = DrawPresentationChannel.Lottery) =>
        new(channel,
            studentListName ?? GetStudentListName(),
            prizePoolName ?? GetPrizePoolName(),
            group ?? string.Empty,
            gender ?? string.Empty,
            courseName ?? string.Empty,
            requestedCount,
            (int)configHandler.Data.EffectiveLotterySettings.DrawType)
        {
            TraceId = DrawExecutionTrace.CurrentTraceId
        };

    private DrawPipelineContext BuildLotteryNumberContext(
        string studentListName, string group, string gender, string courseName, int requestedCount) =>
        new(DrawPresentationChannel.Lottery,
            studentListName,
            NumberPrizePoolName,
            group ?? string.Empty,
            gender ?? string.Empty,
            courseName ?? string.Empty,
            requestedCount,
            (int)configHandler.Data.EffectiveLotterySettings.DrawType)
        {
            TraceId = DrawExecutionTrace.CurrentTraceId
        };

    private void PublishProof<TCandidate>(VerificationDrawOutcome<TCandidate> outcome)
        where TCandidate : class
    {
        try
        {
            verification.Publish(outcome);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "抽奖已提交，但抽取证明发布失败，证明将保持待发布状态。ProofId={ProofId}", outcome.Proof.ProofId);
        }
    }

    private IReadOnlyList<Student> GetRosterStudents(string selectedList)
    {
        if (string.IsNullOrWhiteSpace(selectedList))
            return [];
        var roster = selectedList == profileService.StudentListConfig?.Name
            ? profileService.CurrentStudentList
            : profileCatalogManager.LoadStudentList(selectedList);
        return roster?.Students ?? [];
    }

    internal IReadOnlyList<Student> GetEligibleStudents(string selectedList, string group, string gender,
        IReadOnlyList<Student>? roster = null)
    {
        if (string.IsNullOrWhiteSpace(selectedList))
            return [];
        using var scope = roster is null ? UseStudentRules(selectedList) : null;
        var settings = configHandler.Data.EffectiveRollCallSettings;
        var threshold = DrawRepeatPolicy.ResolveThreshold(DrawModeSelection.ResolveRepeatPolicy(settings), settings.HalfRepeat);
        return DrawCandidateFilter.FilterEligibleStudents(roster ?? GetRosterStudents(selectedList), group, gender,
            temporaryRecords.GetStudentCounts(selectedList, gender, group), threshold).ToArray();
    }

    public IReadOnlyList<Student> GetStudentPoolCandidates(string selectedList, string group, string gender)
    {
        if (string.IsNullOrWhiteSpace(selectedList))
            return [];

        return GetRosterStudents(selectedList)
            .Where(student => DrawCandidateFilter.MatchesScope(student, group, gender))
            .ToArray();
    }

    internal Prize[] GetPoolPrizes(string prizePoolName, string tag = "")
    {
        var pool = prizePoolName == profileService.PrizeListConfig?.Name
            ? profileService.CurrentPrizeList
            : string.IsNullOrWhiteSpace(prizePoolName) ? null : profileCatalogManager.LoadPrizeList(prizePoolName);
        return (pool?.Prizes ?? []).Where(prize => prize.IsCandidate && DrawCandidateFilter.MatchesTag(prize.Tags, tag)).ToArray();
    }

    public IReadOnlyList<GroupDrawCandidates.Group> GetEligibleGroups(string gender, string courseName = "",
        string? studentListName = null, string? prizePoolName = null)
    {
        studentListName ??= GetStudentListName();
        prizePoolName ??= GetPrizePoolName();
        using var recipients = UseStudentRules(studentListName);
        var students = GetStudentPoolCandidates(studentListName, "", gender);
        var prizes = GetPoolPrizes(prizePoolName);
        var filtered = pipeline?.ApplyFilters(BuildLotteryContext("", gender, courseName, 0, studentListName, prizePoolName), students, prizes);
        var groups = GroupDrawCandidates.Build(filtered?.Students ?? students, gender);
        var settings = configHandler.Data.EffectiveRollCallSettings;
        return GroupDrawCandidates.Eligible(groups, temporaryRecords.GetGroupCounts(studentListName),
            DrawModeSelection.ResolveRepeatPolicy(settings), settings.HalfRepeat);
    }

    private static IReadOnlyList<string> GetStudentScopeValues(IEnumerable<Student> students, Func<Student, string> selector) =>
        DrawFilterOptions.Names(students.Where(student => student.IsCandidate).Select(selector)).ToArray();

    private string GetPrizePoolName() => profileService.PrizeListConfig?.Name ?? "default";
    private string GetStudentListName() => profileService.StudentListConfig?.Name ?? "default";

    private static IReadOnlyList<int> ExtractNumbers(IEnumerable<Prize> prizes) =>
        prizes.Select(prize => ParseNumber(prize.Name)).Where(number => number is not null)
            .Select(number => number!.Value).ToArray();

    private static int? ParseNumber(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;
}
