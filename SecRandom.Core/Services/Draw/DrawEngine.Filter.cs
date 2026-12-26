using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Services.Draw.Exceptions;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Services.Draw;

public partial class DrawEngine
{
    internal const int AverageGapProtectionThreshold = StudentEligibilityGate.AverageGapThreshold;

    private List<Student> FilterStudents(
        Func<Student, bool> filter,
        int drawCount,
        IReadOnlyDictionary<Student, History>? historyCacheOverride = null,
        bool applyAverageGapProtection = false)
    {
        var filteredList = StudentList.Students.Where(filter).DistinctBy(EnsureRecordId).ToList();
        var historyCache = historyCacheOverride ?? BuildStudentHistoryCache(filteredList);

        return ApplyAverageGapProtection(filteredList, drawCount, historyCache, applyAverageGapProtection);
    }

    private List<Student> FilterStudents(
        Func<Student, bool> filter,
        int drawCount,
        IReadOnlyDictionary<Student, History>? historyCacheOverride,
        StudentDrawExecutionPolicy executionPolicy)
    {
        var filteredList = StudentList.Students.Where(filter).DistinctBy(EnsureRecordId).ToList();
        var historyCache = historyCacheOverride ?? BuildStudentHistoryCache(filteredList);

        return ApplyAverageGapProtection(filteredList, drawCount, historyCache, executionPolicy);
    }

    private List<Student> FilterPreparedStudents(
        IReadOnlyCollection<Student> candidates,
        int drawCount,
        IReadOnlyDictionary<Student, History>? historyCacheOverride = null,
        bool applyAverageGapProtection = false)
    {
        var filteredList = candidates.Where(student => student.IsCandidate).DistinctBy(EnsureRecordId).ToList();
        var historyCache = historyCacheOverride ?? BuildStudentHistoryCache(filteredList);

        return ApplyAverageGapProtection(filteredList, drawCount, historyCache, applyAverageGapProtection);
    }

    private List<Student> FilterPreparedStudents(
        IReadOnlyCollection<Student> candidates,
        int drawCount,
        IReadOnlyDictionary<Student, History>? historyCacheOverride,
        StudentDrawExecutionPolicy executionPolicy)
    {
        var filteredList = candidates.Where(student => student.IsCandidate).DistinctBy(EnsureRecordId).ToList();
        var historyCache = historyCacheOverride ?? BuildStudentHistoryCache(filteredList);

        return ApplyAverageGapProtection(filteredList, drawCount, historyCache, executionPolicy);
    }

    private List<Student> ApplyAverageGapProtection(
        List<Student> filteredList,
        int drawCount,
        IReadOnlyDictionary<Student, History> historyCache,
        bool applyAverageGapProtection)
    {
        return ApplyAverageGapProtection(
            filteredList,
            drawCount,
            historyCache,
            new StudentDrawExecutionPolicy(
                "LegacyImplicit",
                0,
                applyAverageGapProtection ? DrawType.Fair : DrawType.Random,
                FairDrawPolicySnapshot.FromConfig(ConfigData.FairDrawSettings)));
    }

    private static List<Student> ApplyAverageGapProtection(
        List<Student> filteredList,
        int drawCount,
        IReadOnlyDictionary<Student, History> historyCache,
        StudentDrawExecutionPolicy executionPolicy)
    {
        if (filteredList.Count == 0)
            throw new CandidateNotFoundException();

        if (drawCount > filteredList.Count)
            throw new RepeatLimitExhaustedException();

        // Average-gap protection is the hard candidate gate of the UniformFirst fair mode; the fair algorithm
        // only ranks that pool later. RandomFirst keeps the whole roster and moves the exclusion into the
        // weight layer as an exact zero, so its pool must not be narrowed here.
        if (executionPolicy.DrawType != DrawType.Fair)
            return filteredList;

        if (executionPolicy.FairDrawSettings.Mode == FairDrawMode.RandomFirst)
            return filteredList;

        // 保护期内的人仍可出现在审计里，但不能占用抽取名额或压低其他人的门槛。
        var drawable = filteredList.Where(student => !historyCache.TryGetValue(student, out var history)
            || !IsStudentShielded(history.LastDrawnTime, executionPolicy.FairDrawSettings)).ToList();
        if (drawable.Count <= drawCount)
            return filteredList;

        var countByStudent = drawable.ToDictionary(
            s => s,
            s => Math.Max(0, historyCache.GetValueOrDefault(s)?.TotalCount ?? 0)
        );

        // 与名单管理页的资格体检共用同一份门槛公式，提示与抽取不允许出现第二套算法。
        var (_, maxEligibleDrawCount) =
            StudentEligibilityGate.ComputeAverageGate(countByStudent.Values.ToArray());

        var pool = drawable
            .Where(s => countByStudent[s] <= maxEligibleDrawCount)
            .ToList();

        if (pool.Count < drawCount)
        {
            foreach (var level in drawable
                         .Where(student => countByStudent[student] > maxEligibleDrawCount)
                         .GroupBy(student => countByStudent[student])
                         .OrderBy(group => group.Key))
            {
                pool.AddRange(level);
                if (pool.Count >= drawCount)
                    break;
            }
        }

        if (drawable.Count < filteredList.Count)
            pool.AddRange(filteredList.Where(student => !countByStudent.ContainsKey(student)));
        return pool;
    }

    private int GetStudentDrawCount(Student student)
    {
        return BuildStudentHistoryCache([student]).GetValueOrDefault(student)?.TotalCount ?? 0;
    }

    private List<Prize> FilterPrizes(
        Func<Prize, bool> filter,
        int count,
        IReadOnlyDictionary<Prize, History> historyCache)
    {
        var currentPool = PrizeList.Prizes
            .Where(p => p.IsCandidate)
            .Where(filter)
            .DistinctBy(EnsureRecordId)
            .ToList();

        if (currentPool.Count == 0)
            throw new CandidateNotFoundException();

        if (ConfigData.LotterySettings.DrawType == LotteryDrawType.Count)
        {
            currentPool = currentPool
                .Where(p => p.Count - (historyCache.GetValueOrDefault(p)?.TotalCount ?? 0) > 0)
                .ToList();

            if (currentPool.Count == 0)
                throw new RepeatLimitExhaustedException();

            return currentPool;
        }

        if (DrawCandidateFilter.UsesPrizeWeights(ConfigData.LotterySettings))
            currentPool = currentPool.Where(DrawCandidateFilter.HasPositiveWeight).ToList();
        var repeatThreshold = GetLotteryRepeatThreshold();
        if (repeatThreshold > 0)
            currentPool = currentPool
                .Where(p => (historyCache.GetValueOrDefault(p)?.TotalCount ?? 0) < repeatThreshold)
                .ToList();

        if (currentPool.Count == 0 || count > currentPool.Count)
            throw new RepeatLimitExhaustedException();

        return currentPool;
    }

    private int GetPrizeDrawCount(Prize prize)
    {
        return BuildPrizeHistoryCache([prize]).GetValueOrDefault(prize)?.TotalCount ?? 0;
    }

    private Dictionary<Student, History> BuildStudentHistoryCache(
        IEnumerable<Student> candidates,
        string courseName = "",
        string? historyGroup = null)
    {
        var unfiltered = historyGroup is null;
        var legacyKeySet = BuildUniqueStudentLegacyKeySet();
        Dictionary<Student, History> cache = new();
        foreach (var candidate in candidates)
        {
            var history = ProfileRecordIdentity.GetStudentHistory(
                StudentHistory,
                candidate,
                legacyKeySet.Contains);
            if (history is not null)
                cache[candidate] = unfiltered
                    ? history
                    : FilterHistoryForScope(history, historyGroup);
        }

        return cache;
    }

    /// <summary>
    ///     Narrows one candidate's history to the requested record-group scope. The course name is recording
    ///     metadata only and never narrows the history used for weights; a <see langword="null" /> group leaves the
    ///     group axis unfiltered, so a caller that passes neither gets the untouched history back.
    /// </summary>
    /// <param name="historyGroup">
    ///     The record group to read. <see langword="null" /> means the group axis is off (the feature is disabled or
    ///     no group is selected, so weights see the whole history); the empty string is the default group and
    ///     therefore matches only the records that carry no group marker. Those two must stay distinct: an empty
    ///     value must never fall back to the unfiltered history.
    /// </param>
    private static History FilterHistoryForScope(History history, string? historyGroup) =>
        HistoryScope.Filter(history, historyGroup);

    private Dictionary<Prize, History> BuildPrizeHistoryCache(
        IEnumerable<Prize> candidates,
        string courseName = "",
        string? historyGroup = null)
    {
        var unfiltered = historyGroup is null;
        var legacyKeySet = BuildUniquePrizeLegacyKeySet();
        Dictionary<Prize, History> cache = new();
        foreach (var candidate in candidates)
        {
            var history = ProfileRecordIdentity.GetPrizeHistory(
                PrizeHistory,
                candidate,
                legacyKeySet.Contains);
            if (history is not null)
                cache[candidate] = unfiltered
                    ? history
                    : FilterHistoryForScope(history, historyGroup);
        }

        return cache;
    }

    private HashSet<string> BuildUniqueStudentLegacyKeySet()
    {
        return ProfileRecordIdentity.BuildUniqueStudentLegacyKeySet(StudentList.Students);
    }

    private HashSet<string> BuildUniquePrizeLegacyKeySet()
    {
        return ProfileRecordIdentity.BuildUniquePrizeLegacyKeySet(PrizeList.Prizes);
    }
}
