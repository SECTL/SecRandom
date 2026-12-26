using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Draw;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Services.Draw;

public partial class DrawEngine
{
    internal List<WeightedCandidate<Student>> CalculateOrchestrationWeights(
        List<Student> pool, string courseName, string? historyGroup)
    {
        // Uniform-first ordering ranks a whole round. A single-pick gate would send previously drawn
        // members to the deterministic zero-weight tail and ignore their manual multipliers.
        var settings = FairDrawPolicySnapshot.FromConfig(ConfigData.FairDrawSettings);
        if (settings.Mode == FairDrawMode.UniformFirst)
            settings = settings with { RequiredCount = pool.Count };
        return CalculateStudentWeight(pool, settings, courseName: courseName, historyGroup: historyGroup);
    }

    /// <summary>
    ///     Per-student history figures for the scheduler: how often each candidate was drawn and when it was last
    ///     drawn, read through exactly the same course/history-group scope as the fairness weights.
    /// </summary>
    /// <remarks>
    ///     The orchestration scheduler needs the raw counts (not only the resulting weights) because a candidate
    ///     whose weight is zero is not excluded there: the round still has to seat it, and the counts are what order
    ///     that deferred tail (most-drawn first, then longest-unseen).
    /// </remarks>
    public IReadOnlyDictionary<Guid, (int Count, DateTime LastDrawn)> GetStudentHistoryFigures(
        IReadOnlyList<Student> candidates,
        string courseName = "",
        string? historyGroup = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var pool = candidates.Where(candidate => candidate.IsCandidate).ToList();
        if (pool.Count == 0)
            return new Dictionary<Guid, (int Count, DateTime LastDrawn)>();

        var cache = BuildStudentHistoryCache(pool, courseName, historyGroup);
        var figures = new Dictionary<Guid, (int Count, DateTime LastDrawn)>(cache.Count);
        foreach (var pair in cache)
        {
            if (pair.Key.RecordId == Guid.Empty)
                ProfileRecordIdentity.EnsureRecordId(pair.Key);
            figures[pair.Key.RecordId] = (pair.Value.TotalCount, pair.Value.LastDrawnTime);
        }
        return figures;
    }
}
