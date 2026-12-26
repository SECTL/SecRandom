using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Draw;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Services.Draw;

public partial class DrawEngine
{
    // Kept for the anonymous audit payload shape only: the unified deficit weight no longer uses
    // share debt, dimension horizons, or the uniform random floor.
    internal const double ShareDebtPersonalHorizonRounds = 2.0;
    internal const double ShareDebtDimensionHorizonPerPick = 0.8;
    internal const double ShareDebtRandomFloor = 0.10;

    /// <summary>
    ///     The largest lead a candidate may hold over the least-drawn member, in whole draws. Weight falls by one
    ///     for every draw a candidate is ahead of the minimum, so the least-drawn members always dominate while
    ///     the tier one draw ahead still keeps a real chance. Reaching this lead makes the weight exactly zero,
    ///     which is what keeps a 3-vs-0 history from ever appearing: a member two draws ahead can be drawn (to
    ///     three) only after the minimum has moved to one.
    /// </summary>
    internal const int MaxLeadTiers = StudentEligibilityGate.MaxLeadTiers;

    /// <summary>
    ///     Keeps every positive weight drawable after the fixed-point freeze, so a mathematically tiny weight is
    ///     never rounded into an unusable zero. It never lifts a real zero: exclusion stays exact.
    /// </summary>
    internal const double MinimumPositiveProbability = 1e-6;

    public List<WeightedCandidate<Student>> CalculateStudentWeight(
        List<Student> candidates,
        IReadOnlyDictionary<Student, History>? historyCacheOverride = null,
        string courseName = "",
        string? historyGroup = null)
    {
        return CalculateStudentWeight(candidates, FairDrawPolicySnapshot.FromConfig(ConfigData.FairDrawSettings), historyCacheOverride, courseName, historyGroup);
    }

    internal List<WeightedCandidate<Student>> CalculateStudentWeightWithMobileDesktopDefaults(
        List<Student> candidates,
        IReadOnlyDictionary<Student, History>? historyCacheOverride = null,
        string courseName = "",
        string? historyGroup = null)
    {
        return CalculateStudentWeight(candidates, FairDrawPolicySnapshot.MobileDesktopDefaultsV1, historyCacheOverride, courseName, historyGroup);
    }

    internal List<WeightedCandidate<Student>> CalculateStudentWeight(
        List<Student> candidates,
        FairDrawPolicySnapshot fairSettings,
        IReadOnlyDictionary<Student, History>? historyCacheOverride = null,
        string courseName = "",
        string? historyGroup = null)
    {
        if (candidates.Count == 0)
            return [];

        var baseWeight = SanitizeFinite(fairSettings.BaseWeight, 1.0);
        var historyCache = historyCacheOverride is null
            ? BuildStudentHistoryCache(candidates, courseName, historyGroup)
            : candidates
                .Where(historyCacheOverride.ContainsKey)
                .ToDictionary(candidate => candidate, candidate => historyCacheOverride[candidate]);
        var shielded = candidates
            .Select(candidate => historyCache.TryGetValue(candidate, out var history)
                && IsStudentShielded(history.LastDrawnTime, fairSettings))
            .ToArray();
        if (!fairSettings.FairDraw)
            return candidates.Select((s, i) => new WeightedCandidate<Student>
                { Candidate = s, Weight = shielded[i] ? 0 : baseWeight }).ToList();

        var counts = candidates
            .Select(candidate => Math.Max(0, historyCache.GetValueOrDefault(candidate)?.TotalCount ?? 0))
            .ToArray();

        return CalculateDeficitWeights(candidates, counts, shielded, fairSettings);
    }

    /// <summary>
    ///     Both modes give undrawn members the first pass. After that, uniform-first keeps its gated pool
    ///     drawable and random-first gives zero weight to counts at or above the deficit ceiling.
    /// </summary>
    private static List<WeightedCandidate<Student>> CalculateDeficitWeights(
        List<Student> candidates,
        int[] counts,
        bool[] shielded,
        FairDrawPolicySnapshot fairSettings)
    {
        var drawable = counts.Where((_, index) => !shielded[index]).ToArray();
        if (drawable.Length == 0)
            return candidates.Select(s => new WeightedCandidate<Student> { Candidate = s, Weight = 0 }).ToList();
        var undrawn = drawable.Count(count => count == 0);
        var required = fairSettings.Mode == FairDrawMode.UniformFirst && undrawn == 0
            ? drawable.Length
            : Math.Clamp(fairSettings.RequiredCount, 1, drawable.Length);
        // 权重台阶与名单管理页的资格体检共用一份实现，门槛才会和提示一致。
        var ceiling = StudentEligibilityGate.ComputeDeficitCeiling(drawable, required);

        var weights = counts
            .Select(count => Math.Max(ceiling - count, 0.0))
            .ToArray();
        var activeWeightSum = weights
            .Select((weight, index) => shielded[index] ? 0.0 : weight)
            .Sum();

        return candidates.Select((candidate, index) =>
        {
            if (shielded[index] || weights[index] <= 0.0)
                return new WeightedCandidate<Student> { Candidate = candidate, Weight = 0.0 };

            var probability = activeWeightSum > 0.0 ? weights[index] / activeWeightSum : 0.0;
            if (probability > 0.0)
                probability = Math.Max(probability, MinimumPositiveProbability);
            return new WeightedCandidate<Student>
            {
                Candidate = candidate,
                Weight = probability,
                // 放宽门槛只是为了补足人数，不能让已抽过的人挤掉剩下的零次成员。
                IsGuaranteed = counts[index] == 0 && undrawn < required
            };
        }).ToList();
    }

    private bool IsStudentShielded(DateTime lastDrawnTime)
    {
        return IsStudentShielded(lastDrawnTime, FairDrawPolicySnapshot.FromConfig(ConfigData.FairDrawSettings));
    }

    private static bool IsStudentShielded(DateTime lastDrawnTime, FairDrawPolicySnapshot fairSettings)
    {
        if (!fairSettings.ShieldEnabled || fairSettings.ShieldTime <= 0 || lastDrawnTime == DateTime.MinValue)
            return false;

        var shieldDuration = fairSettings.ShieldTimeUnit switch
        {
            ShieldTimeUnit.Seconds => TimeSpan.FromSeconds(fairSettings.ShieldTime),
            ShieldTimeUnit.Minutes => TimeSpan.FromMinutes(fairSettings.ShieldTime),
            ShieldTimeUnit.Hours => TimeSpan.FromHours(fairSettings.ShieldTime),
            _ => TimeSpan.FromMinutes(fairSettings.ShieldTime)
        };

        return DateTime.Now - lastDrawnTime < shieldDuration;
    }

    private static double SanitizeFinite(double value, double fallback)
    {
        return double.IsNaN(value) || double.IsInfinity(value) ? fallback : value;
    }
}
