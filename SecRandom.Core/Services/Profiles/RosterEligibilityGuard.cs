using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Services.Profiles;

/// <summary>
///     名单管理侧的资格体检实现：历史次数只取持久化历史里的<em>默认记录组</em>，
///     不读本轮的临时记录；门槛交给 <see cref="StudentEligibilityGate" />，与抽取引擎同一份公式。
/// </summary>
/// <remarks>
///     这里的读必须是只读的：<see cref="ProfileRecordIdentity.PeekStudentHistory" /> 不做 RecordId 迁移，
///     所以打开名单页、勾一下启用不会顺手改写历史数据库。
/// </remarks>
internal sealed class RosterEligibilityGuard(
    MainConfigHandler configHandler,
    IHistoryQueryService historyQueryService,
    IProfileService profileService,
    RosterRuleService rosterRules) : IRosterEligibilityGuard
{
    private const string RandomAlgorithmId = "builtin.random";

    public RosterEligibilityResult AssessStudents(string listName, StudentList list, RosterChangeKind change,
        Student? target = null)
    {
        ArgumentNullException.ThrowIfNull(list);

        var counts = BuildStudentHistoryCounts(listName, list.Students);
        var pool = BuildStudentPool(list, change, target, counts);
        using var scope = rosterRules.Use(new DrawListKey(listName, false));
        var rollCall = configHandler.Data.EffectiveRollCallSettings;
        var fair = configHandler.Data.EffectiveFairDrawSettings;

        var assessment = StudentEligibilityGate.AssessStudents(
            pool,
            rollCall.DrawMode,
            fairDraw: !string.Equals(rollCall.AlgorithmId, RandomAlgorithmId, StringComparison.OrdinalIgnoreCase),
            fair.Mode,
            rollCall.HalfRepeat);

        return new RosterEligibilityResult(
            assessment.Status,
            assessment.Reason,
            listName,
            assessment.Average,
            assessment.Threshold,
            target is not null && assessment.IsBlocked(target),
            target is null ? 0 : counts.GetValueOrDefault(target),
            assessment.Blocked.Select(member => member.DisplayName).ToArray(),
            IsActiveStudentList(listName));
    }

    public RosterEligibilityResult AssessPrizes(string listName, PrizeList list, RosterChangeKind change,
        Prize? target = null)
    {
        ArgumentNullException.ThrowIfNull(list);

        var counts = BuildPrizeHistoryCounts(listName, list.Prizes);
        var pool = BuildPrizePool(list, change, target, counts);
        using var scope = rosterRules.Use(new DrawListKey(listName, true));
        var lottery = configHandler.Data.EffectiveLotterySettings;
        if (lottery.DrawMode != DrawMode.Orchestrated && DrawCandidateFilter.UsesPrizeWeights(lottery))
            pool.RemoveAll(item => !DrawCandidateFilter.HasPositiveWeight(item.Prize));

        var assessment = StudentEligibilityGate.AssessPrizes(pool, lottery.DrawType, lottery.DrawMode,
            lottery.HalfRepeat);

        return new RosterEligibilityResult(
            assessment.Status,
            assessment.Reason,
            listName,
            Average: 0,
            assessment.Threshold,
            target is not null && assessment.IsBlocked(target),
            target is null ? 0 : counts.GetValueOrDefault(target),
            assessment.Blocked.Select(member => member.DisplayName).ToArray(),
            IsActivePrizeList(listName));
    }

    private Dictionary<Student, int> BuildStudentHistoryCounts(string listName, IEnumerable<Student> students)
    {
        var snapshot = students as IReadOnlyCollection<Student> ?? students.ToArray();
        var counts = new Dictionary<Student, int>();
        var history = historyQueryService.LoadStudentHistory(listName);
        if (history is null)
        {
            foreach (var student in snapshot)
                counts[student] = 0;
            return counts;
        }

        var legacyKeys = ProfileRecordIdentity.BuildUniqueStudentLegacyKeySet(snapshot);
        foreach (var student in snapshot)
        {
            var entry = ProfileRecordIdentity.PeekStudentHistory(history, student, legacyKeys.Contains);
            counts[student] = entry is null ? 0 : HistoryScope.CountIn(entry, HistoryScope.DefaultGroup);
        }

        return counts;
    }

    private Dictionary<Prize, int> BuildPrizeHistoryCounts(string listName, IEnumerable<Prize> prizes)
    {
        var snapshot = prizes as IReadOnlyCollection<Prize> ?? prizes.ToArray();
        var counts = new Dictionary<Prize, int>();
        var history = historyQueryService.LoadPrizeHistory(listName);
        if (history is null)
        {
            foreach (var prize in snapshot)
                counts[prize] = 0;
            return counts;
        }

        var legacyKeys = ProfileRecordIdentity.BuildUniquePrizeLegacyKeySet(snapshot);
        foreach (var prize in snapshot)
        {
            var entry = ProfileRecordIdentity.PeekPrizeHistory(history, prize, legacyKeys.Contains);
            counts[prize] = entry is null ? 0 : HistoryScope.CountIn(entry, HistoryScope.DefaultGroup);
        }

        return counts;
    }

    /// <summary>变更之后的启用池：以当前集合为底，再把这一个成员的启用状态按变更类型改写。</summary>
    private static List<EligibilityMember> BuildStudentPool(
        StudentList list,
        RosterChangeKind change,
        Student? target,
        IReadOnlyDictionary<Student, int> counts)
    {
        var pool = new List<EligibilityMember>();
        foreach (var student in list.Students)
        {
            if (!ResolveCandidateState(student, change, target, student.Exists))
                continue;

            pool.Add(new EligibilityMember(student, counts.GetValueOrDefault(student)));
        }

        // 新增的成员还没进集合：次数必然为 0，但仍要让它参与平均，否则体检会漏掉"平均被拉低"。
        if (change == RosterChangeKind.Add && target is not null && !list.Students.Contains(target)
            && ResolveCandidateState(target, change, target, target.Exists))
            pool.Add(new EligibilityMember(target, 0));

        return pool;
    }

    private static List<PrizeEligibilityMember> BuildPrizePool(
        PrizeList list,
        RosterChangeKind change,
        Prize? target,
        IReadOnlyDictionary<Prize, int> counts)
    {
        var pool = new List<PrizeEligibilityMember>();
        foreach (var prize in list.Prizes)
        {
            if (!ResolveCandidateState(prize, change, target, prize.Exists))
                continue;

            pool.Add(new PrizeEligibilityMember(prize, counts.GetValueOrDefault(prize)));
        }

        if (change == RosterChangeKind.Add && target is not null && !list.Prizes.Contains(target)
            && ResolveCandidateState(target, change, target, target.Exists))
            pool.Add(new PrizeEligibilityMember(target, 0));

        return pool;
    }

    /// <summary>变更后的启用状态；成员/奖品通用的那部分规则只在这里写一次。</summary>
    private static bool ResolveCandidateState<T>(T item, RosterChangeKind change, T? target, bool currentExists)
        where T : class
    {
        var exists = item == target
            ? change switch
            {
                RosterChangeKind.Enable or RosterChangeKind.Add => true,
                RosterChangeKind.Disable or RosterChangeKind.Remove => false,
                _ => currentExists
            }
            : currentExists;

        if (!exists)
            return false;

        var hasDisplayValue = item switch
        {
            Student student => !string.IsNullOrWhiteSpace(student.Id) || !string.IsNullOrWhiteSpace(student.Name),
            Prize prize => !string.IsNullOrWhiteSpace(prize.Id) || !string.IsNullOrWhiteSpace(prize.Name),
            _ => false
        };

        return hasDisplayValue;
    }

    private bool IsActiveStudentList(string listName) =>
        string.Equals(profileService.StudentListConfig?.Name, listName, StringComparison.Ordinal);

    private bool IsActivePrizeList(string listName) =>
        string.Equals(profileService.PrizeListConfig?.Name, listName, StringComparison.Ordinal);
}
