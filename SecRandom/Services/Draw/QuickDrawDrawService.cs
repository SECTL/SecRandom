using System.Globalization;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Abstraction.Services.Messaging;
using SecRandom.Core.Abstraction.Services.Pipeline;
using SecRandom.Core.Abstraction.Services.Presentation;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Orchestration;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Orchestration;
using SecRandom.Core.Services.Profiles;
using SecRandom.Core.Services.Stats;
using SecRandom.Services.Verification;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Services.Draw;

/// <summary>Quick-draw use case shared by the floating window and remote triggers.</summary>
public sealed class QuickDrawDrawService(
    MainConfigHandler configHandler,
    IProfileService profileService,
    IDrawTemporaryRecordService temporaryRecords,
    IDrawCommitService drawCommits,
    VerificationDrawCoordinator verification,
    ILogger<QuickDrawDrawService> logger,
    IDrawPipelineService? pipeline = null,
    IPluginEventBus? eventBus = null,
    IHistoryGroupCatalog? historyGroupCatalog = null,
    IOrchestrationStore? orchestrationStore = null,
    OrchestrationScheduler? orchestrationScheduler = null,
    IRandomNumberStatisticsService? randomNumberStatistics = null,
    RosterRuleService? rules = null)
{
    private bool IsActiveList(string listName) => RosterSelection.IsUsable(listName)
        && string.Equals(profileService.StudentListConfig?.Name, listName, StringComparison.Ordinal)
        && string.Equals(profileService.StudentHistoryConfig?.Name, listName, StringComparison.Ordinal);

    public IReadOnlyList<Student> GetCandidatePool(string listName, string courseName)
    {
        if (!IsActiveList(listName))
            return [];
        var students = (profileService.CurrentStudentList?.Students ?? [])
            .Where(static student => student.IsCandidate)
            .ToArray();
        var filtered = pipeline?.ApplyFilters(
            BuildContext(listName, courseName, 0), students, []);
        return filtered?.Students ?? students;
    }

    public IReadOnlyList<Student> GetEligibleCandidates(string listName, string courseName)
    {
        return GetCandidateSnapshot(listName, courseName).EligibleCandidates;
    }

    public IReadOnlyList<Student> GetCandidatesForDraw(string listName, string courseName)
    {
        var snapshot = GetCandidateSnapshot(listName, courseName);
        if (snapshot.CandidatePool.Count == 0 || snapshot.EligibleCandidates.Count > 0 || !IsActiveList(listName))
            return snapshot.EligibleCandidates;

        temporaryRecords.ResetStudentList(listName);
        return FilterEligible(snapshot.CandidatePool, listName);
    }

    public bool ResetRoundIfExhausted(string listName, string courseName)
    {
        var snapshot = GetCandidateSnapshot(listName, courseName);
        if (snapshot.CandidatePool.Count == 0 || snapshot.EligibleCandidates.Count > 0 || !IsActiveList(listName))
            return false;

        temporaryRecords.ResetStudentList(listName);
        return true;
    }

    public void Reset(string listName, bool allowStatisticsReset = false)
    {
        if (RosterSelection.IsNone(listName))
        {
            temporaryRecords.ClearStudentScope(NumberTickets.RecordScope, string.Empty, string.Empty);
            if (allowStatisticsReset && configHandler.Data.EffectiveRandomNumberSettings.ResetBehavior
                == RandomNumberResetBehavior.TemporaryAndStatistics)
                randomNumberStatistics?.Clear();
            return;
        }

        if (!RosterSelection.IsUsable(listName))
            return;
        using var scope = rules?.Use(new DrawListKey(listName, false));
        if (configHandler.Data.EffectiveQuickDrawSettings.DrawMode == DrawMode.Orchestrated
            && orchestrationStore is not null)
        {
            var profile = orchestrationStore.FindActive(OrchestrationTarget.RollCall, listName).FirstOrDefault();
            if (profile is not null)
                orchestrationStore.SaveRuntime(AdvanceRuntime(profile, orchestrationStore.GetRuntime(profile)));
        }

        temporaryRecords.ClearStudentScope(listName, string.Empty, string.Empty);
    }

    private void ClearRestartRecordsOnce(string listName)
    {
        using var scope = rules?.Use(new DrawListKey(listName, false));
        if (configHandler.Data.EffectiveRollCallSettings.ClearRecord == ClearRecordMode.Restarted)
            temporaryRecords.ClearStudentListOnce(listName);
    }

    public void SwitchList(string listName)
    {
        if (!RosterSelection.IsUsable(listName))
            return;

        ClearRestartRecordsOnce(listName);
        if (!IsActiveList(listName))
            profileService.LoadStudentProfile(listName);
    }

    private QuickDrawCandidateSnapshot GetCandidateSnapshot(string listName, string courseName)
    {
        var candidates = GetCandidatePool(listName, courseName);
        if (candidates.Count == 0)
            return new QuickDrawCandidateSnapshot([], []);
        return new QuickDrawCandidateSnapshot(candidates, FilterEligible(candidates, listName));
    }

    private IReadOnlyList<Student> FilterEligible(IReadOnlyList<Student> candidates, string listName)
    {
        using var scope = listName == NumberTickets.RecordScope ? null : rules?.Use(new DrawListKey(listName, false));
        var settings = configHandler.Data.EffectiveQuickDrawSettings;
        var hasPlan = settings.DrawMode == DrawMode.Orchestrated && listName != NumberTickets.RecordScope
            && orchestrationScheduler is not null && orchestrationStore?.FindActive(OrchestrationTarget.RollCall, listName).Any() == true;
        var mode = hasPlan ? DrawMode.Orchestrated : DrawModeSelection.ResolveRepeatPolicy(settings);
        var threshold = DrawRepeatPolicy.ResolveThreshold(mode, settings.HalfRepeat);
        var counts = temporaryRecords.GetStudentCounts(listName, string.Empty, string.Empty);
        return DrawCandidateFilter.FilterEligibleStudents(
            candidates, string.Empty, string.Empty, counts, threshold);
    }

    // 闪抽和点名共用数字票与临时记录，但重复上限取自闪抽；预览和证明使用同一份冻结快照。
    internal RollCallNumberSnapshot GetNumbersForDraw()
    {
        var settings = configHandler.Data.EffectiveRandomNumberSettings;
        var start = Math.Max(0, settings.RollCallRangeStart);
        var end = RosterSelection.ClampEnd(start, settings.RollCallRangeEnd);
        var tickets = NumberTickets.CreateStudents(start, end);
        IReadOnlyList<Student> remaining;
        try { remaining = FilterEligible(tickets, NumberTickets.RecordScope); }
        catch (DrawProgressReadException) { return new(start, end, []) { ProgressUnavailable = true }; }
        if (remaining.Count == 0 && tickets.Count > 0)
        {
            Reset(RosterSelection.None);
            remaining = tickets;
        }
        return new RollCallNumberSnapshot(start, end, remaining);
    }

    internal Task<QuickDrawDrawResult?> DrawNumbersAsync(RollCallNumberSnapshot numbers, int count,
        string courseName, CancellationToken cancellationToken = default) =>
        DrawCoreAsync(new QuickDrawExecutionRequest(RollCallDrawService.NumberListName, numbers.Remaining,
            count, courseName, null), numbers, cancellationToken);

    public Task<QuickDrawDrawResult?> DrawAsync(
        QuickDrawExecutionRequest request,
        CancellationToken cancellationToken = default) => DrawCoreAsync(request, null, cancellationToken);

    private async Task<QuickDrawDrawResult?> DrawCoreAsync(QuickDrawExecutionRequest request,
        RollCallNumberSnapshot? numbers, CancellationToken cancellationToken)
    {
        if (request.Count <= 0)
            return null;

        using var scope = numbers is null ? rules?.Use(new DrawListKey(request.ListName, false)) : null;
        using var drawTrace = DrawExecutionTrace.BeginIfMissing(logger, "quick-draw");
        if (numbers is null && !IsActiveList(request.ListName))
            throw new InvalidOperationException("The active quick-draw roster changed before verification.");
        var plan = request.OrchestrationPlan;
        if (numbers is null && plan is null && configHandler.Data.EffectiveQuickDrawSettings.DrawMode == DrawMode.Orchestrated)
            plan = PrepareOrchestrationPlan(request.ListName, request.Candidates, request.CourseName, request.HistoryGroup);
        using var fallback = numbers is null && plan is null && configHandler.Data.EffectiveQuickDrawSettings.DrawMode == DrawMode.Orchestrated
            ? configHandler.Data.UseSampledFallback(isPrize: false) : null;
        if (plan is not null && plan.Order.Count == 0)
        {
            if (plan.CanAdvanceWhenEmpty)
                AdvanceOrchestration(plan);
            return null;
        }

        var drawCount = Math.Min(request.Count, plan?.Order.Count ?? request.Candidates.Count);
        if (drawCount <= 0)
            return null;

        VerificationDrawOutcome<Student>? outcome;
        using (DrawExecutionTrace.Measure("quick-draw.verified-draw"))
        {
            if (numbers is not null)
            {
                outcome = await verification.DrawNumberStudentsAsync(
                    drawCount, numbers.RangeStart, numbers.RangeEnd, numbers.Remaining,
                    DrawProofExportContext.ForStudents(request.ListName, courseName: request.CourseName),
                    cancellationToken).ConfigureAwait(false);
            }
            else if (plan is not null)
            {
                outcome = await verification.DrawOrchestratedStudentsAsync(
                    plan.Order.Take(drawCount).ToArray(),
                    plan.Round,
                    plan.RoundCount,
                    DrawProofExportContext.ForStudents(request.ListName, courseName: request.CourseName),
                    courseName: request.CourseName,
                    historyGroup: request.HistoryGroup,
                    cancellationToken: cancellationToken,
                    channel: "quick-draw").ConfigureAwait(false);
            }
            else
            {
                outcome = await verification.DrawStudentsAsync(
                    drawCount,
                    request.Candidates,
                    DrawSettingsType.QuickDraw,
                    DrawProofExportContext.ForStudents(request.ListName, courseName: request.CourseName),
                    courseName: request.CourseName,
                    historyGroup: request.HistoryGroup,
                    cancellationToken: cancellationToken,
                    channel: "quick-draw").ConfigureAwait(false);
            }
        }

        if (outcome is null)
            return null;

        DrawResultEdit? edit;
        using (DrawExecutionTrace.Measure("quick-draw.plugin-postprocess"))
            edit = DrawResultPostProcessor.Apply(
                pipeline,
                BuildContext(request.ListName, request.CourseName, drawCount),
                new DrawResultEdit(outcome.Winners, []),
                logger,
                "闪抽");

        var drawTime = DateTime.Now;
        string drawRoundId;
        using (DrawExecutionTrace.Measure("quick-draw.history-commit"))
        {
            if (edit?.SuppressHistory == true)
                drawRoundId = edit.OverrideRoundId ?? string.Empty;
            else if (numbers is not null)
            {
                drawRoundId = drawCommits.CommitNumberDraw(new NumberDrawCommit(
                    outcome.Winners, NumberTickets.RecordScope, string.Empty, string.Empty, null, null,
                    drawTime, drawCount, numbers.RangeStart, numbers.RangeEnd, edit?.OverrideRoundId));
                randomNumberStatistics?.Record("quick_draw", numbers.RangeStart, numbers.RangeEnd,
                    outcome.Winners.Select(ticket => int.Parse(ticket.Id, CultureInfo.InvariantCulture)).ToArray());
            }
            else
            {
                var weights = outcome.Winners.ToDictionary(
                    student => student,
                    student => plan is null
                        ? outcome.FrozenWeights.GetValueOrDefault(student.RecordId, 1d)
                        : 1d);
                var commit = new StudentDrawCommit(
                    outcome.Winners,
                    drawTime,
                    drawCount,
                    request.ListName,
                    DrawMethod: (int)configHandler.Data.EffectiveQuickDrawSettings.DrawType,
                    Weights: weights,
                    CourseName: request.CourseName,
                    DrawRoundId: edit?.OverrideRoundId,
                    HistoryGroup: request.HistoryGroup,
                    RecordGroup: HistoryRecordGroup.Resolve(
                        historyGroupCatalog,
                        logger,
                        HistoryGroupKind.RollCall,
                        configHandler.Data.EffectiveQuickDrawSettings.HistoryGroup,
                        request.HistoryGroup));
                // 验证可能等待网络，后处理插件也可能切换名单。绝不能把结果写入别班的活动历史。
                if (!IsActiveList(request.ListName))
                    throw new InvalidOperationException("The active quick-draw roster changed before commit.");
                drawRoundId = drawCommits.CommitStudentDraw(commit);
            }
        }

        using (DrawExecutionTrace.Measure("quick-draw.event-publish"))
            eventBus?.Publish(new HostEvents.DrawCompleted(
                numbers is null ? DrawPresentationChannel.RollCall : DrawPresentationChannel.QuickDraw,
                outcome.Winners,
                [],
                request.ListName,
                string.Empty,
                drawRoundId,
                drawTime,
                drawCount)
            {
                IsNumberDraw = numbers is not null,
                DrawType = numbers is null ? configHandler.Data.EffectiveQuickDrawSettings.DrawType : DrawType.Random
            });

        try
        {
            using (DrawExecutionTrace.Measure("quick-draw.proof-publish"))
                verification.Publish(outcome);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "闪抽已提交，但抽取证明发布失败，证明将保持待发布状态。ProofId={ProofId}",
                outcome.Proof.ProofId);
        }

        if (plan is not null && drawCount >= plan.Order.Count)
            AdvanceOrchestration(plan);

        DrawExecutionTrace.MarkMilestone("draw-service-result-ready");
        return new QuickDrawDrawResult(
            outcome.Winners,
            outcome.Proof.ProofId,
            drawRoundId,
            outcome.FrozenWeights,
            edit?.Note,
            edit?.SuppressPresentation ?? false);
    }

    public QuickDrawOrchestrationPlan? PrepareOrchestrationPlan(
        string listName,
        IReadOnlyList<Student> candidates,
        string courseName,
        string? historyGroup)
    {
        using var scope = rules?.Use(new DrawListKey(listName, false));
        if (configHandler.Data.EffectiveQuickDrawSettings.DrawMode != DrawMode.Orchestrated
            || orchestrationStore is null
            || orchestrationScheduler is null)
            return null;

        var profile = orchestrationStore.FindActive(OrchestrationTarget.RollCall, listName).FirstOrDefault();
        if (profile is null)
            return null;

        var runtime = orchestrationStore.GetRuntime(profile);
        var drawn = new HashSet<Guid>();
        foreach (var key in temporaryRecords.GetStudentCounts(listName, string.Empty, string.Empty).Keys)
        {
            if (Guid.TryParse(key, out var recordId))
                drawn.Add(recordId);
        }

        var round = profile.GetRound(runtime.Round);
        var order = orchestrationScheduler.OrderRound(
            profile,
            round,
            candidates,
            drawn,
            new CryptoRandomSource(),
            courseName,
            historyGroup);
        var nonExcludedIds = candidates
            .Select(student =>
            {
                ProfileRecordIdentity.EnsureRecordId(student);
                return student.RecordId;
            })
            .Where(recordId => profile.FindMember(recordId) is not { IsExcluded: true })
            .Distinct()
            .ToArray();
        var canAdvanceWhenEmpty = nonExcludedIds.Length > 0
            && (nonExcludedIds.All(drawn.Contains)
                || (profile.Rules.Defer && round.Skipped.Count > 0 && nonExcludedIds.All(round.Skipped.Contains)));
        return new QuickDrawOrchestrationPlan(
            profile, listName, runtime.Round, profile.EffectiveRoundCount, order, canAdvanceWhenEmpty);
    }

    private void AdvanceOrchestration(QuickDrawOrchestrationPlan plan)
    {
        if (orchestrationStore is null)
            return;

        orchestrationStore.SaveRuntime(AdvanceRuntime(plan.Profile, orchestrationStore.GetRuntime(plan.Profile)));
        temporaryRecords.ClearStudentScope(plan.ListName, string.Empty, string.Empty);
    }

    private static OrchestrationRuntime AdvanceRuntime(OrchestrationProfile profile, OrchestrationRuntime runtime)
    {
        runtime.Round = runtime.Round >= profile.EffectiveRoundCount ? 1 : runtime.Round + 1;
        runtime.UpdatedAt = DateTime.UtcNow;
        return runtime;
    }

    private DrawPipelineContext BuildContext(string listName, string courseName, int requestedCount) =>
        new(DrawPresentationChannel.QuickDraw,
            listName ?? string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            courseName ?? string.Empty,
            requestedCount,
            (int)configHandler.Data.EffectiveQuickDrawSettings.DrawType)
        {
            TraceId = DrawExecutionTrace.CurrentTraceId
        };

    private sealed record QuickDrawCandidateSnapshot(
        IReadOnlyList<Student> CandidatePool,
        IReadOnlyList<Student> EligibleCandidates);
}
