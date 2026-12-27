using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Services.Profiles;

namespace SecRandom.Core.Services.Draw;

internal sealed class DrawProgressReadException(string path, Exception inner)
    : IOException($"无法读取临时抽取记录 {path}", inner);

/// <summary>
///     Temporary-record scope compensation used by <see cref="DrawCommitCoordinator"/>. A null snapshot means
///     the scope did not exist before the commit and is removed on rollback.
/// </summary>
internal interface IDrawTemporaryRecordCompensation
{
    string? CaptureStudentScopeSnapshot(string listName, string gender, string group);
    void RestoreStudentScopeSnapshot(string listName, string gender, string group, string? snapshotJson);
    string? CapturePrizeScopeSnapshot(string listName);
    void RestorePrizeScopeSnapshot(string listName, string? snapshotJson);
}

/// <summary>One independently verified column of a single, multi-profile draw.</summary>
internal sealed record DrawBatchEntry(DrawListKey List, IReadOnlyDictionary<string, int> Counts,
    StudentDrawCommit? Student, LotteryDrawCommit? Lottery, bool DrawGroups = false)
{
    // 成员筛选共用整份名单的次数，按小组抽取则独立计数。验证前和提交时必须读取同一份进度。
    internal static IReadOnlyDictionary<string, int> ReadCounts(IDrawTemporaryRecordService records,
        DrawListKey list, bool drawGroups) => list.IsPrize ? records.GetPrizeCounts(list.Name)
        : drawGroups ? records.GetGroupCounts(list.Name) : records.GetStudentCounts(list.Name, "", "");
}

/// <summary>
///     Single transactional commit boundary for all draw channels. Order: temporary records first, then
///     persistent history, all under one DrawRoundId. Any failure restores the pre-commit snapshots so a partial
///     commit cannot desync repeat limits (temporary records) from fairness weights (persistent history).
///     Proof export and attestation dispatch are app-layer stages that run after the draw service completes
///     its history decision, so a failed history commit is never published as a completed draw.
/// </summary>
internal sealed class DrawCommitCoordinator(
    ILogger<DrawCommitCoordinator> logger,
    IProfileHistoryStore historyStore,
    IDrawTemporaryRecordService temporaryRecordService) : IDrawCommitService
{
    private readonly object _gate = (historyStore as ProfileHistoryStore)?.CommitGate ?? new();

    internal bool ChangeRosterLayout(Func<bool> change)
    {
        lock (_gate) return change();
    }

    // No asynchronous work (including verification) may run under the commit gate. Recheck all
    // scopes here: a quick draw or another session may have used a column during verification.
    internal bool CommitBatch(IProfileService profiles, IReadOnlyList<DrawBatchEntry> entries, string roundId)
    {
        lock (_gate)
        {
            foreach (var entry in entries)
            {
                if (!ProfileRosterPaths.Exists(entry.List.Name, entry.List.Kind)) return false;
                var current = DrawBatchEntry.ReadCounts(temporaryRecordService, entry.List, entry.DrawGroups);
                if (current.Count != entry.Counts.Count || current.Any(pair =>
                        !entry.Counts.TryGetValue(pair.Key, out var previous) || previous != pair.Value))
                    return false;
            }

            var completed = new Stack<Action>();
            try
            {
                if (historyStore is ProfileHistoryStore store)
                    store.WithDeferredOverview(Persist);
                else
                    Persist();
                return true;
            }
            catch
            {
                while (completed.TryPop(out var rollback))
                    TryCompensate(rollback, roundId);
                throw;
            }

            void Persist()
            {
                foreach (var entry in entries)
                {
                    Activate(entry.List);
                    if (entry.Lottery is { } lottery)
                        CommitLotteryDraw(lottery, rollback => RegisterRollback(entry.List, rollback));
                    else if (entry.Student is { } student)
                        CommitStudentDraw(student, rollback => RegisterRollback(entry.List, rollback));
                }
            }

            void RegisterRollback(DrawListKey list, Action rollback) => completed.Push(() =>
            {
                Activate(list);
                rollback();
            });

            // Each previous column has already flushed its own history. Saving it again could
            // block rollback of the earlier columns if the failing database is unwritable.
            void Activate(DrawListKey list)
            {
                if (list.IsPrize)
                {
                    if (profiles.PrizeListConfig?.Name != list.Name || profiles.PrizeHistoryConfig?.Name != list.Name)
                        profiles.LoadPrizeProfile(list.Name, saveCurrent: false);
                }
                else if (profiles.StudentListConfig?.Name != list.Name || profiles.StudentHistoryConfig?.Name != list.Name)
                    profiles.LoadStudentProfile(list.Name, saveCurrent: false);
            }
        }
    }

    internal string? TryCommitStudentDraw(StudentDrawCommit commit, Func<bool> stillEligible)
    {
        lock (_gate) return stillEligible() ? CommitStudentDraw(commit) : null;
    }

    public string CommitStudentDraw(StudentDrawCommit commit) => CommitStudentDraw(commit, null);

    private string CommitStudentDraw(StudentDrawCommit commit, Action<Action>? registerRollback)
    {
        ArgumentNullException.ThrowIfNull(commit);
        var roundId = ResolveRoundId(commit.DrawRoundId);
        if (commit.Winners.Count == 0)
            return roundId;

        lock (_gate)
        {
            (historyStore as ProfileHistoryStore)?.EnsureActive(commit.ListName, null);
            var recordCompensation = temporaryRecordService as IDrawTemporaryRecordCompensation;
            object? historySnapshot;
            string? recordSnapshot;
            using (DrawExecutionTrace.Measure("commit.capture-rollback-snapshots"))
            {
                historySnapshot = historyStore.CaptureStudentHistorySnapshot();
                recordSnapshot = recordCompensation?.CaptureStudentScopeSnapshot(commit.ListName, commit.GenderScope, commit.GroupScope);
            }

            try
            {
                using (DrawExecutionTrace.Measure("commit.persist-student-draw"))
                {
                    historyStore.ExecuteHistoryBatch(includeStudent: true, includePrize: false, () =>
                    {
                        if (commit.GroupWinners is not null)
                        {
                            temporaryRecordService.RecordGroups(commit.ListName, commit.GroupWinners);
                            historyStore.RecordGroupHistory(commit.Winners, commit.DrawTime, commit.RequestedCount,
                                commit.GenderScope, commit.CourseName, roundId, commit.RecordGroup ?? commit.HistoryGroup,
                                commit.IncludeGroupMember);
                            return;
                        }
                        if (commit.StartNewRound)
                            temporaryRecordService.ClearStudentScope(commit.ListName, "", "");
                        if (commit.NextRoundStart is { } split)
                        {
                            if (split <= 0 || split >= commit.Winners.Count || commit.GroupScope.Length != 0 || commit.GenderScope.Length != 0
                                || commit.Winners.Select(s => s.RecordId).Distinct().Count() != commit.Winners.Count)
                                throw new InvalidOperationException("Invalid roll-call round boundary.");
                            var counts = temporaryRecordService.GetStudentCounts(commit.ListName, "", "");
                            for (var i = 0; i < commit.Winners.Count; i++)
                                if (counts.ContainsKey(commit.Winners[i].RecordId.ToString("D")) != (i >= split))
                                    throw new InvalidOperationException("Roll-call round changed during the draw.");
                            temporaryRecordService.ClearStudentScope(commit.ListName, "", "");
                            temporaryRecordService.RecordStudents(commit.ListName, "", "", commit.Winners.Skip(split));
                        }
                        else
                            temporaryRecordService.RecordStudents(commit.ListName, commit.GenderScope, commit.GroupScope, commit.Winners);
                        historyStore.RecordStudentHistory(
                            commit.Winners,
                            commit.DrawTime,
                            commit.RequestedCount,
                            commit.GroupScope,
                            commit.GenderScope,
                            commit.DrawMethod,
                            commit.Weights,
                            commit.CourseName,
                            roundId,
                            commit.RecordGroup ?? commit.HistoryGroup);
                    });
                }
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "学生抽取提交失败，执行补偿回滚：DrawRoundId={DrawRoundId}。", roundId);
                Restore();
                throw;
            }

            registerRollback?.Invoke(Restore);
            DrawExecutionTrace.MarkMilestone("draw-commit-completed");
            return roundId;

            void Restore()
            {
                using var trace = DrawExecutionTrace.Measure("commit.rollback-student-draw");
                TryCompensate(() => historyStore.RestoreStudentHistorySnapshot(historySnapshot!), roundId);
                if (recordCompensation is not null)
                    TryCompensate(() => recordCompensation.RestoreStudentScopeSnapshot(commit.ListName, commit.GenderScope, commit.GroupScope, recordSnapshot), roundId);
            }
        }
    }

    public string CommitLotteryDraw(LotteryDrawCommit commit) => CommitLotteryDraw(commit, null);

    private string CommitLotteryDraw(LotteryDrawCommit commit, Action<Action>? registerRollback)
    {
        ArgumentNullException.ThrowIfNull(commit);
        var roundId = ResolveRoundId(commit.DrawRoundId);
        if (commit.Prizes.Count == 0)
            return roundId;

        lock (_gate)
        {
            var hasAssignedStudents = commit.AssignedStudents is { Count: > 0 } && commit.GroupWinners is null;
            var hasGroups = commit.GroupWinners is { Count: > 0 };
            var studentListName = commit.StudentListName ?? string.Empty;
            (historyStore as ProfileHistoryStore)?.EnsureActive(
                hasAssignedStudents || hasGroups ? studentListName : null, commit.PrizeListName);
            var recordCompensation = temporaryRecordService as IDrawTemporaryRecordCompensation;
            object? prizeHistorySnapshot;
            string? prizeRecordSnapshot;
            object? studentHistorySnapshot;
            string? studentRecordSnapshot;
            using (DrawExecutionTrace.Measure("commit.capture-rollback-snapshots"))
            {
                prizeHistorySnapshot = historyStore.CapturePrizeHistorySnapshot();
                prizeRecordSnapshot = recordCompensation?.CapturePrizeScopeSnapshot(commit.PrizeListName);
                studentHistorySnapshot = hasAssignedStudents || hasGroups
                    ? historyStore.CaptureStudentHistorySnapshot()
                    : null;
                studentRecordSnapshot = hasAssignedStudents || hasGroups
                    ? recordCompensation?.CaptureStudentScopeSnapshot(studentListName, commit.StudentGenderScope, commit.StudentGroupScope)
                    : null;
            }

            try
            {
                using (DrawExecutionTrace.Measure("commit.persist-lottery-draw"))
                {
                    historyStore.ExecuteHistoryBatch(hasAssignedStudents || hasGroups, includePrize: true, () =>
                    {
                        if (commit.StartNewRound) temporaryRecordService.ResetPrizeList(commit.PrizeListName);
                        temporaryRecordService.RecordPrizes(commit.PrizeListName, commit.Prizes);
                        historyStore.RecordPrizeHistory(commit.Prizes, commit.DrawTime, commit.RequestedCount, commit.PrizeDrawMethod, roundId,
                            commit.CourseName, commit.RecordGroup ?? commit.HistoryGroup);
                        if (hasGroups)
                        {
                            temporaryRecordService.RecordGroups(studentListName, commit.GroupWinners!);
                            historyStore.RecordGroupHistory(commit.AssignedStudents!, commit.DrawTime, commit.RequestedCount,
                                commit.StudentGenderScope, commit.CourseName, roundId, commit.StudentRecordGroup ?? commit.RecordGroup ?? commit.HistoryGroup,
                                commit.IncludeGroupMember);
                        }
                        if (hasAssignedStudents)
                        {
                            temporaryRecordService.RecordStudents(studentListName, commit.StudentGenderScope, commit.StudentGroupScope, commit.AssignedStudents!);
                            historyStore.RecordStudentHistory(
                                commit.AssignedStudents!,
                                commit.DrawTime,
                                commit.AssignedStudents!.Count,
                                commit.StudentGroupScope,
                                commit.StudentGenderScope,
                                commit.StudentDrawMethod,
                                weights: null,
                                commit.CourseName,
                                roundId,
                                commit.StudentRecordGroup ?? commit.RecordGroup ?? commit.HistoryGroup);
                        }
                    });
                }
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "抽奖提交失败，执行补偿回滚：DrawRoundId={DrawRoundId}。", roundId);
                Restore();
                throw;
            }

            registerRollback?.Invoke(Restore);
            DrawExecutionTrace.MarkMilestone("draw-commit-completed");
            return roundId;

            void Restore()
            {
                using (DrawExecutionTrace.Measure("commit.rollback-lottery-draw"))
                {
                    if (hasAssignedStudents || hasGroups)
                    {
                        if (studentHistorySnapshot is not null)
                            TryCompensate(() => historyStore.RestoreStudentHistorySnapshot(studentHistorySnapshot), roundId);
                        if (recordCompensation is not null)
                            TryCompensate(() => recordCompensation.RestoreStudentScopeSnapshot(studentListName, commit.StudentGenderScope, commit.StudentGroupScope, studentRecordSnapshot), roundId);
                    }

                    if (prizeHistorySnapshot is not null)
                        TryCompensate(() => historyStore.RestorePrizeHistorySnapshot(prizeHistorySnapshot), roundId);
                    if (recordCompensation is not null)
                        TryCompensate(() => recordCompensation.RestorePrizeScopeSnapshot(commit.PrizeListName, prizeRecordSnapshot), roundId);
                }
            }
        }
    }

    public string CommitNumberDraw(NumberDrawCommit commit)
    {
        ArgumentNullException.ThrowIfNull(commit);
        var roundId = ResolveRoundId(commit.DrawRoundId);
        var hasStudents = commit.Students is { Count: > 0 } && !string.IsNullOrWhiteSpace(commit.StudentScopeName);
        var hasPrizes = commit.Prizes is { Count: > 0 } && !string.IsNullOrWhiteSpace(commit.PrizeScopeName);
        if (!hasStudents && !hasPrizes)
            return roundId;

        lock (_gate)
        {
            var recordCompensation = temporaryRecordService as IDrawTemporaryRecordCompensation;
            string? studentSnapshot;
            string? prizeSnapshot;
            using (DrawExecutionTrace.Measure("commit.capture-temporary-snapshots"))
            {
                studentSnapshot = hasStudents
                    ? recordCompensation?.CaptureStudentScopeSnapshot(
                        commit.StudentScopeName!, commit.StudentGenderScope, commit.StudentGroupScope)
                    : null;
                prizeSnapshot = hasPrizes
                    ? recordCompensation?.CapturePrizeScopeSnapshot(commit.PrizeScopeName!)
                    : null;
            }

            try
            {
                using (DrawExecutionTrace.Measure("commit.persist-temporary-records"))
                {
                    if (hasStudents)
                        temporaryRecordService.RecordStudents(commit.StudentScopeName!, commit.StudentGenderScope,
                            commit.StudentGroupScope, commit.Students!);
                    if (hasPrizes)
                        temporaryRecordService.RecordPrizes(commit.PrizeScopeName!, commit.Prizes!);
                }
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "数字抽取提交失败，执行补偿回滚：DrawRoundId={DrawRoundId}。", roundId);
                using (DrawExecutionTrace.Measure("commit.rollback-temporary-records"))
                {
                    if (hasStudents && recordCompensation is not null)
                        TryCompensate(() => recordCompensation.RestoreStudentScopeSnapshot(
                            commit.StudentScopeName!, commit.StudentGenderScope, commit.StudentGroupScope,
                            studentSnapshot), roundId);
                    if (hasPrizes && recordCompensation is not null)
                        TryCompensate(() => recordCompensation.RestorePrizeScopeSnapshot(
                            commit.PrizeScopeName!, prizeSnapshot), roundId);
                }
                throw;
            }

            DrawExecutionTrace.MarkMilestone("draw-commit-completed");
            return roundId;
        }
    }

    private static string ResolveRoundId(string? drawRoundId) =>
        string.IsNullOrWhiteSpace(drawRoundId) ? Guid.NewGuid().ToString("N") : drawRoundId;

    private void TryCompensate(Action compensate, string roundId)
    {
        try
        {
            compensate();
        }
        catch (Exception compensationException)
        {
            logger.LogError(compensationException, "抽取提交补偿回滚失败：DrawRoundId={DrawRoundId}。", roundId);
        }
    }
}
