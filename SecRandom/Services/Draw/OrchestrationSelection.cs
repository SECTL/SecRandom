using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.SubConfigs.Picking;
using SecRandom.Core.Services.Profiles;
using SecRandom.Core.Models.Orchestration;
using SecRandom.Core.Services.Orchestration;

namespace SecRandom.Services.Draw;

// 预览和实际抽取共用同一个轮次判断，不消耗随机数，也不提前改写进度。
internal sealed record OrchestrationSelection(OrchestrationProfile Profile, int Round, bool StartsNewRound,
    HashSet<Guid> Eligible, Dictionary<Guid, int> Counts)
{
    internal static OrchestrationProfile? ForList(OverridableDrawSettings settings, IOrchestrationStore? store,
        DrawListKey key)
    {
        if (store is null) return null;
        if (settings.Schedule is { } schedule && settings.RosterMethod is { } method && DrawModeCatalog.IsScheduled(method))
            return schedule.ForDraw(method, key);
        // Older backups can be opened before their list rules have been upgraded.
        return store.FindActive(key.IsPrize ? OrchestrationTarget.Lottery : OrchestrationTarget.RollCall, key.Name)
            .FirstOrDefault();
    }

    internal static OrchestrationSelection Resolve(OrchestrationProfile profile, IOrchestrationStore store,
        IEnumerable<Guid> candidates, IReadOnlyDictionary<string, int> records, bool allowAdvance, bool inventory = false)
    {
        var counts = new Dictionary<Guid, int>();
        foreach (var (key, count) in records)
            if (count > 0 && Guid.TryParse(key, out var id)) counts[id] = count;
        var excluded = profile.Rules.Exclude
            ? profile.Members.Where(m => m.IsExcluded).Select(m => m.RecordId).ToHashSet() : [];
        var pool = candidates.Where(id => !excluded.Contains(id)).ToHashSet();
        var current = store.GetRuntime(profile).Round;
        // 最多回到当前轮一次，允许上一循环在筛选下抽完，但不能因全员排斥或每轮延后而死循环。
        var limit = allowAdvance && pool.Count > 0 ? profile.EffectiveRoundCount : 0;
        for (var offset = 0; offset <= limit; offset++)
        {
            var round = (current - 1 + offset) % profile.EffectiveRoundCount + 1;
            var skipped = profile.Rules.Defer ? profile.GetRound(round).Skipped.ToHashSet() : [];
            var eligible = pool.Where(id => !skipped.Contains(id) &&
                (inventory || offset > 0 || !counts.ContainsKey(id))).ToHashSet();
            if (eligible.Count == 0) continue;
            if (offset > 0 && !inventory) counts.Clear();
            return new(profile, round, offset > 0, eligible, counts);
        }
        return new(profile, current, false, [], counts);
    }

    internal void Complete(IOrchestrationStore store, bool exhausted)
    {
        if (!exhausted && !StartsNewRound) return;
        store.SaveRuntime(new OrchestrationRuntime
        {
            ProfileId = Profile.Id,
            Round = exhausted ? Round % Profile.EffectiveRoundCount + 1 : Round,
            UpdatedAt = DateTime.UtcNow
        });
    }
}
