using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Stats;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Services.Profiles;

internal sealed class ProfileHistoryStore(
    Func<IProfileHistoryState> profileState,
    IOverviewStatisticsService overviewStatistics,
    ILogger<ProfileHistoryStore> logger) : IProfileHistoryStore
{
    private int _historyBatchDepth;
    private List<Action>? _deferredOverview;
    private readonly Func<IProfileHistoryState> _profileState = profileState;
    private readonly IOverviewStatisticsService _overviewStatistics = overviewStatistics;
    private readonly ILogger<ProfileHistoryStore> _logger = logger;

    private IProfileHistoryState ActiveProfile => _profileState();
    private StudentList? CurrentStudentList => ActiveProfile.CurrentStudentList;
    private StudentHistory? CurrentStudentHistory => ActiveProfile.CurrentStudentHistory;
    private PrizeList? CurrentPrizeList => ActiveProfile.CurrentPrizeList;
    private PrizeHistory? CurrentPrizeHistory => ActiveProfile.CurrentPrizeHistory;
    private StudentListConfig? StudentListConfig => ActiveProfile.StudentListConfig;
    private StudentHistoryConfig? StudentHistoryConfig => ActiveProfile.StudentHistoryConfig;
    private PrizeListConfig? PrizeListConfig => ActiveProfile.PrizeListConfig;
    private PrizeHistoryConfig? PrizeHistoryConfig => ActiveProfile.PrizeHistoryConfig;

    // 活动配置切换与提交（含补偿）必须共用同一把锁，不能在快照与落盘之间换班。
    internal object CommitGate { get; } = new();

    internal void EnsureActive(string? studentList, string? prizeList)
    {
        if (studentList is not null && (StudentListConfig?.Name != studentList || StudentHistoryConfig?.Name != studentList) ||
            prizeList is not null && (PrizeListConfig?.Name != prizeList || PrizeHistoryConfig?.Name != prizeList))
            throw new InvalidOperationException("抽取期间活动名单已变更，已取消本次记录提交。");
    }

    public void RecordStudentHistory(
        IReadOnlyList<Student> students,
        DateTime now,
        int requestedCount,
        string drawGroup = "",
        string drawGender = "",
        int drawMethod = 0,
        IReadOnlyDictionary<Student, double>? weights = null,
        string courseName = "",
        string? drawRoundId = null,
        string? historyGroup = null)
    {
        var history = CurrentStudentHistory;
        if (history is null || students.Count == 0)
            return;

        using var autoSave = StudentHistoryConfig?.SuspendAutoSave();

        history.TotalRounds++;
        history.TotalStats += students.Count;
        var roundId = string.IsNullOrWhiteSpace(drawRoundId) ? Guid.NewGuid().ToString("N") : drawRoundId;
        var allStudents = CurrentStudentList?.Students ?? [];
        var uniqueLegacyKeys = ProfileRecordIdentity.BuildUniqueStudentLegacyKeySet(allStudents);
        HashSet<string> drawnKeys = [];

        foreach (var student in students)
        {
            var key = ProfileRecordIdentity.EnsureRecordId(student);
            drawnKeys.Add(key);

            var item = ProfileRecordIdentity.GetStudentHistory(history, student, uniqueLegacyKeys.Contains);
            if (item is null)
            {
                item = new History();
                history.Students[key] = item;
            }

            item.TotalCount++;
            item.LastDrawnTime = now;
            item.RoundsMissed = 0;
            item.Histories.Add(new HistoryItem
            {
                RecordId = key,
                RecordNumber = student.Id,
                RecordName = student.Name,
                RecordGender = student.Gender,
                RecordGroup = student.Group,
                DrawTime = now,
                DrawRoundId = roundId,
                DrawNumbers = requestedCount,
                DrawGroup = drawGroup,
                DrawGender = drawGender,
                DrawMethod = drawMethod,
                CourseName = courseName,
                HistoryGroup = historyGroup ?? string.Empty,
                Weight = weights?.GetValueOrDefault(student, 1) ?? 1
            });

            if (!string.IsNullOrWhiteSpace(student.Group))
                history.GroupStats[student.Group] = history.GroupStats.GetValueOrDefault(student.Group) + 1;
            if (!string.IsNullOrWhiteSpace(student.Gender))
                history.GenderStatus[student.Gender] = history.GenderStatus.GetValueOrDefault(student.Gender) + 1;
        }

        foreach (var student in allStudents)
        {
            var key = ProfileRecordIdentity.EnsureRecordId(student);
            if (drawnKeys.Contains(key))
                continue;

            var existing = ProfileRecordIdentity.GetStudentHistory(history, student, uniqueLegacyKeys.Contains);
            if (existing is not null)
                existing.RoundsMissed++;
        }

        SaveStudentHistoryIfNeeded();
        RecordOverview(() => _overviewStatistics.RecordStudentDraw(history.Name, students.Count, now));

        _logger.LogInformation(
            "已记录点名历史：学生名单={StudentListName}，抽取数量={StudentCount}。",
            StudentListConfig?.Name,
            students.Count);
    }

    public void RecordGroupHistory(IReadOnlyList<Student> representatives, DateTime now, int requestedCount,
        string drawGender = "", string courseName = "", string? drawRoundId = null, string? historyGroup = null,
        bool includeMember = false)
    {
        var history = CurrentStudentHistory;
        if (history is null || representatives.Count == 0)
            return;
        using var autoSave = StudentHistoryConfig?.SuspendAutoSave();
        history.TotalRounds++;
        history.TotalStats += representatives.Count;
        var roundId = string.IsNullOrWhiteSpace(drawRoundId) ? Guid.NewGuid().ToString("N") : drawRoundId;
        foreach (var student in representatives)
        {
            var key = GroupDrawCandidates.HistoryKey(student.Group);
            if (!history.Students.TryGetValue(key, out var entry))
                history.Students[key] = entry = new History();
            entry.TotalCount++;
            entry.LastDrawnTime = now;
            entry.Histories.Add(new HistoryItem
            {
                RecordId = key,
                RecordName = !includeMember || string.IsNullOrWhiteSpace(student.Name) ? student.Group : $"{student.Group} - {student.Name}",
                RecordGroup = student.Group,
                DrawGroup = student.Group,
                DrawGender = drawGender,
                DrawTime = now,
                DrawRoundId = roundId,
                DrawNumbers = requestedCount,
                DrawMethod = (int)DrawType.Random,
                CourseName = courseName,
                HistoryGroup = historyGroup ?? string.Empty
            });
        }
        SaveStudentHistoryIfNeeded();
        RecordOverview(() => _overviewStatistics.RecordStudentDraw(history.Name, representatives.Count, now));
    }

    public void RecordPrizeHistory(IReadOnlyList<Prize> prizes, DateTime now, int requestedCount, int drawMethod = 0, string? drawRoundId = null, string courseName = "", string? historyGroup = null)
    {
        var history = CurrentPrizeHistory;
        if (history is null || prizes.Count == 0)
            return;
        using var autoSave = PrizeHistoryConfig?.SuspendAutoSave();

        history.TotalRounds++;
        history.TotalStats += prizes.Count;
        var roundId = string.IsNullOrWhiteSpace(drawRoundId) ? Guid.NewGuid().ToString("N") : drawRoundId;
        var allPrizes = CurrentPrizeList?.Prizes ?? [];
        var uniqueLegacyKeys = ProfileRecordIdentity.BuildUniquePrizeLegacyKeySet(allPrizes);
        HashSet<string> drawnKeys = [];

        foreach (var prize in prizes)
        {
            var key = ProfileRecordIdentity.EnsureRecordId(prize);
            drawnKeys.Add(key);

            var item = ProfileRecordIdentity.GetPrizeHistory(history, prize, uniqueLegacyKeys.Contains);
            if (item is null)
            {
                item = new History();
                history.Prizes[key] = item;
            }

            item.TotalCount++;
            item.LastDrawnTime = now;
            item.RoundsMissed = 0;
            item.Histories.Add(new HistoryItem
            {
                RecordId = key,
                RecordNumber = prize.Id,
                RecordName = prize.Name,
                DrawTime = now,
                DrawRoundId = roundId,
                DrawNumbers = requestedCount,
                DrawGroup = string.Empty,
                DrawGender = string.Empty,
                DrawMethod = drawMethod,
                CourseName = courseName,
                HistoryGroup = historyGroup ?? string.Empty,
                Weight = prize.Weight
            });
        }

        foreach (var prize in allPrizes)
        {
            var key = ProfileRecordIdentity.EnsureRecordId(prize);
            if (drawnKeys.Contains(key))
                continue;

            var existing = ProfileRecordIdentity.GetPrizeHistory(history, prize, uniqueLegacyKeys.Contains);
            if (existing is not null)
                existing.RoundsMissed++;
        }

        SavePrizeHistoryIfNeeded();
        RecordOverview(() => _overviewStatistics.RecordPrizeDraw(history.Name, prizes.Count, now));

        _logger.LogInformation(
            "已记录抽奖历史：奖品池={PrizeListName}，抽取数量={PrizeCount}。",
            PrizeListConfig?.Name,
            prizes.Count);
    }

    public void ClearStudentHistory()
    {
        var history = CurrentStudentHistory;
        if (history is null)
            return;

        history.TotalRounds = 0;
        history.TotalStats = 0;
        history.Students.Clear();
        history.GroupStats.Clear();
        history.GenderStatus.Clear();
        StudentHistoryConfig?.Save();

        _logger.LogInformation("已清空当前点名历史：学生名单={StudentListName}。", StudentHistoryConfig?.Name);
    }

    public void ClearPrizeHistory()
    {
        var history = CurrentPrizeHistory;
        if (history is null)
            return;

        history.TotalRounds = 0;
        history.TotalStats = 0;
        history.Prizes.Clear();
        history.GroupStats.Clear();
        history.GenderStatus.Clear();
        PrizeHistoryConfig?.Save();

        _logger.LogInformation("已清空当前抽奖历史：奖品池={PrizeListName}。", PrizeHistoryConfig?.Name);
    }

    public object CaptureStudentHistorySnapshot() => CloneStudentHistory(CurrentStudentHistory);

    public void RestoreStudentHistorySnapshot(object snapshot)
    {
        if (snapshot is StudentHistory historySnapshot && CurrentStudentHistory is { } history)
        {
            using (StudentHistoryConfig?.SuspendAutoSave())
                CopyStudentHistory(historySnapshot, history);
            StudentHistoryConfig?.Save();
        }
    }

    public object CapturePrizeHistorySnapshot() => ClonePrizeHistory(CurrentPrizeHistory);

    public void RestorePrizeHistorySnapshot(object snapshot)
    {
        if (snapshot is PrizeHistory historySnapshot && CurrentPrizeHistory is { } history)
        {
            using (PrizeHistoryConfig?.SuspendAutoSave())
                CopyPrizeHistory(historySnapshot, history);
            PrizeHistoryConfig?.Save();
        }
    }

    // Each profile has its own SQLite transaction. Overview counters cannot be compensated by
    // restoring those databases, so only emit them after every column has been persisted.
    internal void WithDeferredOverview(Action persist)
    {
        List<Action> counters = [];
        _deferredOverview = counters;
        try
        {
            persist();
        }
        finally
        {
            _deferredOverview = null;
        }
        foreach (var record in counters)
            record();
    }

    private void RecordOverview(Action record)
    {
        if (_deferredOverview is { } counters)
            counters.Add(record);
        else
            record();
    }

    public void ExecuteHistoryBatch(bool includeStudent, bool includePrize, Action action)
    {
        using var studentAutoSave = includeStudent ? StudentHistoryConfig?.SuspendAutoSave() : null;
        using var prizeAutoSave = includePrize ? PrizeHistoryConfig?.SuspendAutoSave() : null;
        _historyBatchDepth++;
        var succeeded = false;
        try
        {
            action();
            succeeded = true;
        }
        finally
        {
            _historyBatchDepth--;
            if (succeeded)
            {
                if (includeStudent)
                {
                    using (DrawExecutionTrace.Measure("history.flush-student"))
                        StudentHistoryConfig?.Save();
                }
                if (includePrize)
                {
                    using (DrawExecutionTrace.Measure("history.flush-prize"))
                        PrizeHistoryConfig?.Save();
                }
            }
        }
    }

    private void SaveStudentHistoryIfNeeded()
    {
        if (_historyBatchDepth == 0)
            StudentHistoryConfig?.Save();
    }

    private void SavePrizeHistoryIfNeeded()
    {
        if (_historyBatchDepth == 0)
            PrizeHistoryConfig?.Save();
    }

    private static StudentHistory CloneStudentHistory(StudentHistory? source)
    {
        var clone = new StudentHistory(source?.Name ?? string.Empty)
        {
            TotalRounds = source?.TotalRounds ?? 0,
            TotalStats = source?.TotalStats ?? 0
        };
        if (source is null)
            return clone;

        foreach (var pair in source.Students)
            clone.Students[pair.Key] = CloneHistory(pair.Value);
        foreach (var pair in source.GroupStats)
            clone.GroupStats[pair.Key] = pair.Value;
        foreach (var pair in source.GenderStatus)
            clone.GenderStatus[pair.Key] = pair.Value;
        foreach (var pair in source.HistoryGroups)
            clone.HistoryGroups[pair.Key] = new HistoryGroupInfo
            {
                CreatedAt = pair.Value.CreatedAt,
                LastUsedAt = pair.Value.LastUsedAt
            };
        return clone;
    }

    private static PrizeHistory ClonePrizeHistory(PrizeHistory? source)
    {
        var clone = new PrizeHistory(source?.Name ?? string.Empty)
        {
            TotalRounds = source?.TotalRounds ?? 0,
            TotalStats = source?.TotalStats ?? 0
        };
        if (source is null)
            return clone;

        foreach (var pair in source.Prizes)
            clone.Prizes[pair.Key] = CloneHistory(pair.Value);
        foreach (var pair in source.GroupStats)
            clone.GroupStats[pair.Key] = pair.Value;
        foreach (var pair in source.GenderStatus)
            clone.GenderStatus[pair.Key] = pair.Value;
        foreach (var pair in source.HistoryGroups)
            clone.HistoryGroups[pair.Key] = new HistoryGroupInfo
            {
                CreatedAt = pair.Value.CreatedAt,
                LastUsedAt = pair.Value.LastUsedAt
            };
        return clone;
    }

    private static History CloneHistory(History source)
    {
        var clone = new History
        {
            LastDrawnTime = source.LastDrawnTime,
            RoundsMissed = source.RoundsMissed,
            TotalCount = source.TotalCount
        };
        foreach (var item in source.Histories)
            clone.Histories.Add(new HistoryItem
            {
                RecordId = item.RecordId,
                RecordNumber = item.RecordNumber,
                RecordName = item.RecordName,
                RecordGender = item.RecordGender,
                RecordGroup = item.RecordGroup,
                DrawGender = item.DrawGender,
                DrawGroup = item.DrawGroup,
                CourseName = item.CourseName,
                HistoryGroup = item.HistoryGroup,
                DrawMethod = item.DrawMethod,
                DrawNumbers = item.DrawNumbers,
                DrawTime = item.DrawTime,
                DrawRoundId = item.DrawRoundId,
                Weight = item.Weight
            });
        return clone;
    }

    private static void CopyStudentHistory(StudentHistory source, StudentHistory target)
    {
        target.TotalRounds = source.TotalRounds;
        target.TotalStats = source.TotalStats;
        target.Students.Clear();
        foreach (var pair in source.Students)
            target.Students[pair.Key] = CloneHistory(pair.Value);
        target.GroupStats.Clear();
        foreach (var pair in source.GroupStats)
            target.GroupStats[pair.Key] = pair.Value;
        target.GenderStatus.Clear();
        foreach (var pair in source.GenderStatus)
            target.GenderStatus[pair.Key] = pair.Value;
        target.HistoryGroups.Clear();
        foreach (var pair in source.HistoryGroups)
            target.HistoryGroups[pair.Key] = new HistoryGroupInfo { CreatedAt = pair.Value.CreatedAt, LastUsedAt = pair.Value.LastUsedAt };
    }

    private static void CopyPrizeHistory(PrizeHistory source, PrizeHistory target)
    {
        target.TotalRounds = source.TotalRounds;
        target.TotalStats = source.TotalStats;
        target.Prizes.Clear();
        foreach (var pair in source.Prizes)
            target.Prizes[pair.Key] = CloneHistory(pair.Value);
        target.GroupStats.Clear();
        foreach (var pair in source.GroupStats)
            target.GroupStats[pair.Key] = pair.Value;
        target.GenderStatus.Clear();
        foreach (var pair in source.GenderStatus)
            target.GenderStatus[pair.Key] = pair.Value;
        target.HistoryGroups.Clear();
        foreach (var pair in source.HistoryGroups)
            target.HistoryGroups[pair.Key] = new HistoryGroupInfo { CreatedAt = pair.Value.CreatedAt, LastUsedAt = pair.Value.LastUsedAt };
    }
}
