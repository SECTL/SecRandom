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

/// <summary>Shared roll-call use case. Presentation layers own authorization, preview, media, and result projection.</summary>
public sealed class RollCallDrawService(
    MainConfigHandler configHandler,
    IProfileService profileService,
    IProfileCatalogManager profileCatalogManager,
    IDrawTemporaryRecordService temporaryRecords,
    IDrawCommitService drawCommits,
    VerificationDrawCoordinator verification,
    PlatformUsageReportService usageReport,
    ILogger<RollCallDrawService> logger,
    IDrawPipelineService? pipeline = null,
    IPluginEventBus? eventBus = null,
    IRandomNumberStatisticsService? randomNumberStatistics = null,
    IHistoryGroupCatalog? historyGroupCatalog = null,
    IOrchestrationStore? orchestrationStore = null,
    OrchestrationScheduler? orchestrationScheduler = null,
    IRandomSource? randomSource = null,
    RosterRuleService? rules = null)
{
    private static readonly CryptoRandomSource FallbackRandom = new();

    public RollCallDrawSnapshot GetSnapshot(
        string group,
        string gender,
        bool drawGroups = false,
        string courseName = "",
        string? listName = null)
    {
        try { return ReadSnapshot(group, gender, drawGroups, courseName, listName ?? GetListName(), includeOptions: true); }
        catch (DrawProgressReadException)
        {
            return new(profileCatalogManager.GetStudentListNames(), [], [], [], []);
        }
    }

    // 预览、计数与抽取不需要重建下拉框，公开快照仍返回完整选项。
    internal RollCallDrawSnapshot GetDrawSnapshot(string group, string gender, bool drawGroups, string courseName,
        string listName, string tag = "")
    {
        try { return ReadSnapshot(group, gender, drawGroups, courseName, listName, tag: tag); }
        catch (DrawProgressReadException) { return new([], [], [], [], []); }
    }

    internal RollCallDrawSnapshot ReadSnapshot(string group, string gender, bool drawGroups, string courseName, string listName,
        bool includeOptions = false, string tag = "")
    {
        using var scope = rules?.Use(new DrawListKey(listName, false));
        var students = ResolveList(listName)?.Students ?? [];
        IReadOnlyList<string> Values(Func<Student, string> selector) => !includeOptions ? []
            : DrawFilterOptions.Names(students.Where(s => s.IsCandidate).Select(selector)).ToArray();
        var candidates = students.Where(student => DrawCandidateFilter.MatchesScope(student, group, gender, tag))
            .OrderForList().ToArray();
        // 插件候选集过滤器在"谁可能被抽到"这一层生效：预览与真正抽签共用同一份候选集，
        // 抽取证明与历史因此也只覆盖过滤后的范围。
        candidates = [.. ApplyCandidateFilters(candidates, group, gender, courseName, listName)
            .DistinctBy(ProfileRecordIdentity.EnsureRecordId)];
        if (drawGroups)
        {
            var groups = GroupDrawCandidates.Build(candidates, gender);
            var groupCounts = temporaryRecords.GetGroupCounts(listName);
            var eligibleGroups = FilterEligibleGroups(groups, groupCounts);
            return new RollCallDrawSnapshot(
                includeOptions ? profileCatalogManager.GetStudentListNames() : [],
                Values(student => student.Group),
                Values(student => student.Gender),
                groups.Select(group => new Student { Group = group.Name, Name = group.Name, RecordId = Guid.NewGuid() }).ToArray(),
                eligibleGroups.Select(group => new Student { Group = group.Name, Name = group.Name, RecordId = Guid.NewGuid() }).ToArray())
            {
                TemporaryCounts = groupCounts,
                TracksRound = DrawModeSelection.ResolveRepeatPolicy(configHandler.Data.EffectiveRollCallSettings) == DrawMode.NoRepeat
            };
        }

        var settings = configHandler.Data.EffectiveRollCallSettings;
        var profile = settings.DrawMode == DrawMode.Orchestrated && orchestrationScheduler is not null
            ? OrchestrationSelection.ForList(configHandler.Data.EffectiveRollCallSettings, orchestrationStore, new(listName, false))
            : null;
        var mode = profile is null ? DrawModeSelection.ResolveRepeatPolicy(settings) : DrawMode.Orchestrated;
        var threshold = DrawRepeatPolicy.ResolveThreshold(mode, settings.HalfRepeat);
        var counts = temporaryRecords.GetStudentCounts(listName, gender, group);
        var selection = profile is null ? null : OrchestrationSelection.Resolve(profile, orchestrationStore!,
            candidates.Select(s => s.RecordId), counts, group.Length == 0 && gender.Length == 0 && tag.Length == 0);
        var remaining = DrawCandidateFilter.FilterEligibleStudents(candidates, group, gender, counts, threshold,
            student => selection is null || selection.Eligible.Contains(student.RecordId)).OrderForList().ToArray();
        return new RollCallDrawSnapshot(
            includeOptions ? profileCatalogManager.GetStudentListNames() : [],
            Values(student => student.Group),
            Values(student => student.Gender),
            candidates,
            remaining)
        {
            ActiveOrchestration = selection,
            TemporaryCounts = selection is null ? counts : null,
            TracksRound = mode == DrawMode.NoRepeat
        };
    }

    public bool ResetIfExhausted(
        string group,
        string gender,
        bool drawGroups = false,
        string courseName = "",
        string? listName = null)
    {
        if (group.Length != 0 || gender.Length != 0)
            return false;
        listName ??= GetListName();
        var snapshot = GetDrawSnapshot(group, gender, drawGroups, courseName, listName);
        if (snapshot.ActiveOrchestration is not null || snapshot.TotalCount <= 0 || snapshot.RemainingCount > 0)
            return false;

        Reset(group, gender, drawGroups, listName);
        return true;
    }

    public bool ResetNumbersIfExhausted(
        int rangeStart,
        int rangeEnd,
        RandomNumberResetBehavior behavior = RandomNumberResetBehavior.TemporaryOnly)
    {
        var snapshot = GetNumberSnapshot(rangeStart, rangeEnd);
        if (snapshot.TotalCount <= 0 || snapshot.RemainingCount > 0)
            return false;

        ResetNumbers(behavior);
        return true;
    }

    public void SwitchList(string name, bool persistAsDefault = true)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;

        PrepareList(name);
        if (IsActive(name))
            return;

        profileService.LoadStudentProfile(name);
        if (persistAsDefault)
            profileCatalogManager.SetDefaultStudentList(name);
    }

    public void ClearTemporaryRecords(string listName)
    {
        temporaryRecords.ClearStudentList(listName);
        eventBus?.Publish(new DrawProgressReset(new(listName, false)));
    }

    internal void PrepareList(string name)
    {
        using var scope = rules?.Use(new DrawListKey(name, false));
        if (configHandler.Data.EffectiveRollCallSettings.ClearRecord == ClearRecordMode.Restarted)
            temporaryRecords.ClearStudentListOnce(name);
    }

    public Task<RollCallDrawResult?> DrawAsync(RollCallDrawRequest request, CancellationToken cancellationToken = default) =>
        DrawCoreAsync(request, null, cancellationToken);

    internal async Task<RollCallDrawResult?> DrawCoreAsync(RollCallDrawRequest request, PendingDrawColumn? pending,
        CancellationToken cancellationToken)
    {
        if (request.Count <= 0)
            return null;

        using var scope = rules?.Use(new DrawListKey(request.ListName, false));
        using var drawTrace = DrawExecutionTrace.BeginIfMissing(logger, "roll-call");
        using (DrawExecutionTrace.Measure("roll-call.profile-switch"))
            SwitchList(request.ListName, persistAsDefault: pending is null);
        if (request.DrawGroups)
            return await DrawGroupsAsync(request, pending, cancellationToken).ConfigureAwait(false);
        RollCallDrawSnapshot snapshot;
        using (DrawExecutionTrace.Measure("roll-call.snapshot"))
            snapshot = GetDrawSnapshot(request.Group, request.Gender, false, request.CourseName, request.ListName, request.Tag);
        if (snapshot.RemainingCount == 0 || request.Count > snapshot.TotalCount)
            return null;
        // 本次抽取和预览使用同一份编排名单。仅缺少名单时恢复保存的抽样算法和重复规则。
        using var fallback = snapshot.ActiveOrchestration is null && configHandler.Data.EffectiveRollCallSettings.DrawMode == DrawMode.Orchestrated
            ? configHandler.Data.UseSampledFallback(isPrize: false) : null;
        var count = Math.Min(request.Count, snapshot.RemainingCount);
        if (request.NextRoundStart is not null && (request.NextRoundStart != snapshot.RemainingCount
            || request.Count <= snapshot.RemainingCount || request.Group.Length != 0 || request.Gender.Length != 0 || request.Tag.Length != 0
            || configHandler.Data.EffectiveRollCallSettings.DrawMode != DrawMode.NoRepeat))
            return null;

        var plan = PrepareOrchestration(request, snapshot);
        VerificationDrawOutcome<Student>? outcome;
        using (DrawExecutionTrace.Measure("roll-call.verified-draw"))
        {
            if (plan is not null)
            {
                if (plan.Order.Count == 0) return null;
                count = Math.Min(count, plan.Order.Count);
                outcome = await verification.DrawOrchestratedStudentsAsync(
                    plan.Order.Take(count).ToArray(),
                    plan.Round,
                    plan.RoundCount,
                    DrawProofExportContext.ForStudents(request.ListName, request.Group, request.Gender, request.CourseName),
                    courseName: request.CourseName,
                    historyGroup: request.HistoryGroup,
                    cancellationToken: cancellationToken,
                    rosterMethod: snapshot.ActiveOrchestration!.Profile.RosterMethod).ConfigureAwait(false);
            }
            else
            {
                outcome = await verification.DrawStudentsAsync(
                    count,
                    snapshot.Remaining,
                    DrawSettingsType.RollCall,
                    DrawProofExportContext.ForStudents(request.ListName, request.Group, request.Gender, request.CourseName),
                    courseName: request.CourseName,
                    historyGroup: request.HistoryGroup,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }
        // Every remaining member can be temporarily excluded (post-draw shield), so nothing is drawable yet.
        if (outcome is null)
            return null;

        VerificationDrawOutcome<Student>? supplement = null;
        var winners = outcome.Winners;
        var frozenWeights = outcome.FrozenWeights;
        if (request.NextRoundStart is { } split)
        {
            // The first proof exhausts the old round. Excluding its winners keeps a single reveal duplicate-free.
            if (!IsActive(request.ListName))
                return null;
            var taken = winners.Select(s => s.RecordId).ToHashSet();
            var nextPool = snapshot.Candidates.Where(s => !taken.Contains(s.RecordId)).ToArray();
            supplement = await verification.DrawStudentsAsync(request.Count - split, nextPool, DrawSettingsType.RollCall,
                DrawProofExportContext.ForStudents(request.ListName, "", "", request.CourseName),
                parentProofId: outcome.Proof.ProofId, courseName: request.CourseName, historyGroup: request.HistoryGroup,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (supplement is null)
                return null;
            winners = [.. winners, .. supplement.Winners];
            frozenWeights = frozenWeights.Concat(supplement.FrozenWeights).ToDictionary(p => p.Key, p => p.Value);
            count = winners.Count;
        }
        if (!IsActive(request.ListName))
            return null;

        // 插件结果后处理器：可以批注这次抽签、决定要不要写历史、要不要让宿主跳过自己的呈现动画。
        // 抽中的名单本身不允许改——抽取证明已经生成，改写会破坏凭证与审计链。
        DrawResultEdit? edit;
        using (DrawExecutionTrace.Measure("roll-call.plugin-postprocess"))
            edit = DrawResultPostProcessor.Apply(
                pipeline,
                BuildRollCallContext(request.Group, request.Gender, request.CourseName, count, request.ListName),
                new DrawResultEdit(winners, []),
                logger,
                "点名");

        var weights = winners.ToDictionary(student => student, student =>
        {
            ProfileRecordIdentity.EnsureRecordId(student);
            // 编排的位置写在证明的权重槽里，它不是一个抽样权重，不能当权重记进结果。
            return plan is null ? frozenWeights.GetValueOrDefault(student.RecordId, 1d) : 1d;
        });
        var recordGroup = HistoryRecordGroup.Resolve(historyGroupCatalog, logger, HistoryGroupKind.RollCall,
            configHandler.Data.EffectiveRollCallSettings.HistoryGroup, request.HistoryGroup);
        if (!IsActive(request.ListName))
            return null;
        var commit = new StudentDrawCommit(
                winners,
                pending?.DrawTime ?? DateTime.Now,
                count,
                request.ListName,
                request.Group,
                request.Gender,
                (int)configHandler.Data.EffectiveRollCallSettings.DrawType,
                weights,
                request.CourseName,
                pending?.RoundId ?? edit?.OverrideRoundId,
                request.HistoryGroup,
                recordGroup)
        {
            NextRoundStart = request.NextRoundStart,
            StartNewRound = snapshot.ActiveOrchestration?.StartsNewRound == true
        };
        string drawRoundId;
        if (pending is not null)
        {
            drawRoundId = pending.RoundId;
            pending.Student = edit?.SuppressHistory == true ? null : commit;
            pending.Publish = Publish;
        }
        else
        {
            using (DrawExecutionTrace.Measure("roll-call.history-commit"))
                drawRoundId = edit?.SuppressHistory == true
                    ? edit.OverrideRoundId ?? string.Empty
                    : drawCommits.CommitStudentDraw(commit);
            Publish();
        }
        return new RollCallDrawResult(winners, outcome.Proof.ProofId, drawRoundId, frozenWeights,
            edit?.Note, edit?.SuppressPresentation ?? false) { NextRoundProofId = supplement?.Proof.ProofId };

        void Publish()
        {
            PublishProof(outcome);
            if (supplement is not null)
                PublishProof(supplement);
            if (plan is not null && request.Group.Length == 0 && request.Gender.Length == 0 && request.Tag.Length == 0)
            {
                var exhausted = count >= plan.Order.Count;
                snapshot.ActiveOrchestration!.Complete(orchestrationStore!, exhausted);
                if (exhausted) temporaryRecords.ClearStudentScope(request.ListName, "", "");
            }
            usageReport.RecordRollCall();
            using (DrawExecutionTrace.Measure("roll-call.event-publish"))
                eventBus?.Publish(new HostEvents.DrawCompleted(
                    DrawPresentationChannel.RollCall, winners, [], request.ListName, string.Empty,
                    drawRoundId, commit.DrawTime, count) { DrawType = (DrawType)commit.DrawMethod });
            DrawExecutionTrace.MarkMilestone("draw-service-result-ready");
        }
    }

    private void PublishProof(VerificationDrawOutcome<Student> outcome)
    {
        try
        {
            using (DrawExecutionTrace.Measure("roll-call.proof-publish"))
                verification.Publish(outcome);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "点名已提交，但抽取证明发布失败。ProofId={ProofId}", outcome.Proof.ProofId);
        }
    }

    internal IReadOnlyList<GroupDrawCandidates.Group> GetEligibleGroups(string listName, string gender, string courseName,
        string tag = "")
    {
        using var scope = rules?.Use(new DrawListKey(listName, false));
        var members = GetDrawSnapshot("", gender, false, courseName, listName, tag).Candidates;
        return members.Count == 0 ? [] : FilterEligibleGroups(GroupDrawCandidates.Build(members, gender), temporaryRecords.GetGroupCounts(listName));
    }

    private async Task<RollCallDrawResult?> DrawGroupsAsync(RollCallDrawRequest request, PendingDrawColumn? pending,
        CancellationToken cancellationToken)
    {
        using var drawTrace = DrawExecutionTrace.BeginIfMissing(logger, "roll-call-group");
        var settings = configHandler.Data.EffectiveRollCallSettings;
        var eligible = GetEligibleGroups(request.ListName, request.Gender, request.CourseName, request.Tag);
        if (request.Count > eligible.Count)
            return null;
        VerificationDrawOutcome<Student>? outcome;
        using (DrawExecutionTrace.Measure("roll-call-group.verified-draw"))
            outcome = await verification.DrawGroupsAsync(request.Count, eligible, DrawSettingsType.RollCall,
                DrawProofExportContext.ForStudents(request.ListName, "", request.Gender, request.CourseName),
                courseName: request.CourseName, historyGroup: request.HistoryGroup, cancellationToken: cancellationToken,
                drawMode: DrawModeSelection.ResolveRepeatPolicy(settings),
                halfRepeat: settings.HalfRepeat).ConfigureAwait(false);
        if (outcome is null)
            return null;

        DrawResultEdit? edit;
        using (DrawExecutionTrace.Measure("roll-call-group.plugin-postprocess"))
            edit = DrawResultPostProcessor.Apply(
                pipeline,
                BuildRollCallContext(request.Group, request.Gender, request.CourseName, request.Count, request.ListName),
                new DrawResultEdit(outcome.Winners, []),
                logger,
                "点名");

        if (!IsActive(request.ListName))
            return null;
        var commit = new StudentDrawCommit(outcome.Winners, pending?.DrawTime ?? DateTime.Now,
            request.Count, request.ListName, GenderScope: request.Gender,
            CourseName: request.CourseName, DrawRoundId: pending?.RoundId, HistoryGroup: request.HistoryGroup,
            RecordGroup: HistoryRecordGroup.Resolve(historyGroupCatalog, logger, HistoryGroupKind.RollCall,
                settings.HistoryGroup, request.HistoryGroup),
            GroupWinners: outcome.Winners.Select(student => student.Group.Trim()).ToArray(),
            IncludeGroupMember: settings.GroupMemberDisplay != GroupMemberDisplayMode.GroupOnly);
        string roundId;
        if (pending is not null)
        {
            roundId = pending.RoundId;
            pending.Student = edit?.SuppressHistory == true ? null : commit;
            pending.Publish = Publish;
        }
        else
        {
            using (DrawExecutionTrace.Measure("roll-call-group.history-commit"))
                roundId = edit?.SuppressHistory == true
                    ? edit.OverrideRoundId ?? string.Empty
                    : drawCommits.CommitStudentDraw(commit);
            Publish();
        }
        return new RollCallDrawResult(
            outcome.Winners, outcome.Proof.ProofId, roundId, outcome.FrozenWeights,
            edit?.Note, edit?.SuppressPresentation ?? false);

        void Publish()
        {
            PublishProof(outcome);
            usageReport.RecordRollCall();
            using (DrawExecutionTrace.Measure("roll-call-group.event-publish"))
                eventBus?.Publish(new HostEvents.DrawCompleted(
                    DrawPresentationChannel.RollCall, outcome.Winners, [], request.ListName, string.Empty,
                    roundId, commit.DrawTime, request.Count) { DrawType = settings.DrawType });
            DrawExecutionTrace.MarkMilestone("draw-service-result-ready");
        }
    }

    public void Reset(string group, string gender, bool drawGroups = false, string? listName = null) =>
        Reset(group, gender, drawGroups, listName ?? GetListName(), "");

    internal void Reset(string group, string gender, bool drawGroups, string listName, string tag)
    {
        using var scope = rules?.Use(new DrawListKey(listName, false));
        if (group.Length != 0 || gender.Length != 0 || tag.Length != 0)
        {
            var members = (ResolveList(listName)?.Students ?? [])
                .Where(s => DrawCandidateFilter.MatchesScope(s, group, gender, tag)).ToArray();
            if (drawGroups)
                temporaryRecords.ClearGroupMembers(listName, GroupDrawCandidates.Build(members).Select(g => g.Name));
            else
                temporaryRecords.ClearStudentMembers(listName, members.Select(s => ProfileRecordIdentity.EnsureRecordId(s)));
            eventBus?.Publish(new DrawProgressReset(new(listName, false)));
            return;
        }
        // 编排里「重置」也算一轮：即使没抽完，也按用户的语义进入下一轮。
        if (!drawGroups
            && configHandler.Data.EffectiveRollCallSettings.DrawMode == DrawMode.Orchestrated
            && orchestrationStore is not null)
        {
            var profile = OrchestrationSelection.ForList(configHandler.Data.EffectiveRollCallSettings, orchestrationStore, new(listName, false));
            if (profile is not null)
                orchestrationStore.SaveRuntime(AdvanceRuntime(profile, orchestrationStore.GetRuntime(profile)));
        }

        if (drawGroups)
            temporaryRecords.ClearGroups(listName);
        else
            temporaryRecords.ClearStudentScope(listName, gender, group);
        eventBus?.Publish(new DrawProgressReset(new(listName, false)));
    }

    private OrchestrationPlan? PrepareOrchestration(RollCallDrawRequest request, RollCallDrawSnapshot snapshot)
    {
        if (orchestrationStore is null || orchestrationScheduler is null)
            return null;
        if (snapshot.ActiveOrchestration is not { } selection) return null;
        var profile = selection.Profile;
        var order = orchestrationScheduler.OrderRound(profile, profile.GetRound(selection.Round),
            snapshot.Candidates, selection.Counts.Keys.ToHashSet(), randomSource ?? FallbackRandom,
            request.CourseName, request.HistoryGroup);
        return new OrchestrationPlan(selection.Round, profile.EffectiveRoundCount, order);
    }

    private IReadOnlyList<GroupDrawCandidates.Group> FilterEligibleGroups(
        IReadOnlyList<GroupDrawCandidates.Group> groups, IReadOnlyDictionary<string, int> counts)
    {
        var settings = configHandler.Data.EffectiveRollCallSettings;
        return GroupDrawCandidates.Eligible(
            groups,
            counts,
            DrawModeSelection.ResolveRepeatPolicy(settings),
            settings.HalfRepeat);
    }

    private static OrchestrationRuntime AdvanceRuntime(OrchestrationProfile profile, OrchestrationRuntime runtime)
    {
        runtime.Round = runtime.Round >= profile.EffectiveRoundCount ? 1 : runtime.Round + 1;
        runtime.UpdatedAt = DateTime.UtcNow;
        return runtime;
    }

    private sealed record OrchestrationPlan(int Round, int RoundCount, IReadOnlyList<Student> Order);

    /// <summary>Legacy display name for number draws. Storage uses a separate scope.</summary>
    public const string NumberListName = "__number_list__";

    public RollCallNumberSnapshot GetNumberSnapshot(int rangeStart, int rangeEnd)
    {
        if (!RosterSelection.IsValidRange(rangeStart, rangeEnd))
            return new RollCallNumberSnapshot(rangeStart, rangeEnd, []);
        var tickets = NumberTickets.CreateStudents(rangeStart, rangeEnd);
        var settings = configHandler.Data.EffectiveRollCallSettings;
        IReadOnlyDictionary<string, int> counts;
        try { counts = temporaryRecords.GetStudentCounts(NumberTickets.RecordScope, "", ""); }
        catch (DrawProgressReadException) { return new(rangeStart, rangeEnd, []) { ProgressUnavailable = true }; }
        var remaining = DrawCandidateFilter.FilterEligibleStudents(
            tickets, string.Empty, string.Empty, counts,
            DrawRepeatPolicy.ResolveThreshold(DrawModeSelection.ResolveRepeatPolicy(settings), settings.HalfRepeat));
        return new RollCallNumberSnapshot(rangeStart, rangeEnd, remaining.ToArray());
    }

    public async Task<RollCallNumberDrawResult?> DrawNumbersAsync(RollCallNumberDrawRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Count <= 0)
            return null;

        using var drawTrace = DrawExecutionTrace.BeginIfMissing(logger, "roll-call-number");
        // 数字证明使用区间内本轮仍可抽取的号码。
        RollCallNumberSnapshot snapshot;
        using (DrawExecutionTrace.Measure("roll-call-number.snapshot"))
            snapshot = GetNumberSnapshot(request.RangeStart, request.RangeEnd);
        if (snapshot.RemainingCount == 0)
            return null;
        var count = Math.Min(request.Count, snapshot.RemainingCount);
        VerificationDrawOutcome<Student>? outcome;
        using (DrawExecutionTrace.Measure("roll-call-number.verified-draw"))
            outcome = await verification.DrawNumberStudentsAsync(
                count, request.RangeStart, request.RangeEnd, snapshot.Remaining,
                DrawProofExportContext.ForStudents(NumberListName, string.Empty, string.Empty, request.CourseName),
                cancellationToken).ConfigureAwait(false);
        if (outcome is null)
            return null;

        DrawResultEdit? edit;
        using (DrawExecutionTrace.Measure("roll-call-number.plugin-postprocess"))
            edit = DrawResultPostProcessor.Apply(
                pipeline,
                BuildNumberContext(request.CourseName, count),
                new DrawResultEdit(outcome.Winners, []),
                logger,
                "数字点名");

        var weights = outcome.Winners.ToDictionary(student => student, student =>
        {
            ProfileRecordIdentity.EnsureRecordId(student);
            return outcome.FrozenWeights.GetValueOrDefault(student.RecordId, 1d);
        });
        string drawRoundId;
        using (DrawExecutionTrace.Measure("roll-call-number.history-commit"))
            drawRoundId = edit?.SuppressHistory == true
                ? edit.OverrideRoundId ?? string.Empty
                : drawCommits.CommitNumberDraw(new NumberDrawCommit(
            outcome.Winners,
            NumberTickets.RecordScope,
            string.Empty,
            string.Empty,
            null,
            null,
            DateTime.Now,
            count,
            request.RangeStart,
            request.RangeEnd));
        try
        {
            using (DrawExecutionTrace.Measure("roll-call-number.proof-publish"))
                verification.Publish(outcome);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "数字点名已提交，但抽取证明发布失败，证明将保持待发布状态。ProofId={ProofId}", outcome.Proof.ProofId);
        }

        randomNumberStatistics?.Record(
            "draw",
            request.RangeStart,
            request.RangeEnd,
            ExtractNumbers(outcome.Winners));
        usageReport.RecordRollCall();
        eventBus?.Publish(new HostEvents.DrawCompleted(
            DrawPresentationChannel.RollCall,
            outcome.Winners,
            [],
            NumberListName,
            string.Empty,
            drawRoundId,
            DateTime.Now,
            count)
        {
            IsNumberDraw = true,
            DrawType = configHandler.Data.EffectiveRollCallSettings.DrawType
        });
        DrawExecutionTrace.MarkMilestone("draw-service-result-ready");
        return new RollCallNumberDrawResult(
            outcome.Winners, outcome.Proof.ProofId, drawRoundId, outcome.FrozenWeights,
            edit?.Note, edit?.SuppressPresentation ?? false);
    }

    public void ResetNumbers(
        RandomNumberResetBehavior behavior = RandomNumberResetBehavior.TemporaryOnly)
    {
        temporaryRecords.ClearStudentScope(NumberTickets.RecordScope, string.Empty, string.Empty);
        if (behavior == RandomNumberResetBehavior.TemporaryAndStatistics)
            randomNumberStatistics?.Clear();
    }

    private DrawPipelineContext BuildRollCallContext(string group, string gender, string courseName, int requestedCount, string? listName = null) =>
        new(DrawPresentationChannel.RollCall,
            listName ?? GetListName(),
            string.Empty,
            group ?? string.Empty,
            gender ?? string.Empty,
            courseName ?? string.Empty,
            requestedCount,
            (int)configHandler.Data.EffectiveRollCallSettings.DrawType)
        {
            TraceId = DrawExecutionTrace.CurrentTraceId
        };

    private DrawPipelineContext BuildNumberContext(string courseName, int requestedCount) =>
        new(DrawPresentationChannel.RollCall,
            NumberListName,
            string.Empty,
            string.Empty,
            string.Empty,
            courseName ?? string.Empty,
            requestedCount,
            (int)configHandler.Data.EffectiveRollCallSettings.DrawType)
        {
            TraceId = DrawExecutionTrace.CurrentTraceId
        };

    private IReadOnlyList<Student> ApplyCandidateFilters(
        IReadOnlyList<Student> candidates, string group, string gender, string courseName, string listName) =>
        pipeline is null
            ? candidates
            : pipeline.ApplyFilters(BuildRollCallContext(group, gender, courseName, 0, listName), candidates, []).Students;

    private bool IsActive(string listName) => string.Equals(profileService.StudentListConfig?.Name, listName, StringComparison.Ordinal);

    private StudentList? ResolveList(string listName) => IsActive(listName)
        ? profileService.CurrentStudentList : profileCatalogManager.LoadStudentList(listName);

    private string GetListName() => profileService.StudentListConfig?.Name ?? "default";

    private static IReadOnlyList<int> ExtractNumbers(IEnumerable<Student> students) =>
        students.Select(student => ParseNumber(student.Name)).Where(number => number is not null)
            .Select(number => number!.Value).ToArray();

    private static int? ParseNumber(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;
}
