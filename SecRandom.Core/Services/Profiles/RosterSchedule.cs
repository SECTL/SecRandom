using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Orchestration;
using SecRandom.Core.Services.Orchestration;

namespace SecRandom.Core.Services.Profiles;

// 名单只存条目 ID 和每轮的规则。显示文本始终来自当前行，抽取进度不随版本还原。
internal sealed record RosterSchedule(string Id, int RoundCount, List<Guid> Excluded, List<OrchestrationRound> Rounds,
    OrchestrationRules? LegacyRules = null)
{
    internal static RosterSchedule Empty() => new(OrchestrationStore.NewId(), 1, [], []);

    internal static RosterSchedule FromLegacy(OrchestrationProfile profile) => new(profile.Id,
        profile.EffectiveRoundCount, profile.Members.Where(m => m.IsExcluded).Select(m => m.RecordId).ToList(),
        profile.Rounds, profile.Rules);

    internal OrchestrationRules RulesFor(string method) => method == DrawModeCatalog.OrchestratedOptionId
        ? LegacyRules?.Clone() ?? new OrchestrationRules()
        : new OrchestrationRules
        {
            Order = method == DrawModeCatalog.OrderId,
            Guarantee = method == DrawModeCatalog.GuaranteeId,
            Defer = method == DrawModeCatalog.DeferId,
            Exclude = method == DrawModeCatalog.ExcludeId,
            Weight = false
        };

    internal OrchestrationRound Round(int index)
    {
        if (Rounds.FirstOrDefault(r => r.Index == index) is { } current) return current;
        var round = new OrchestrationRound { Index = index };
        Rounds.Add(round);
        return round;
    }

    // Never share mutable round lists with an editor or a pending draw.
    internal RosterSchedule Copy() => this with
    {
        Excluded = [.. Excluded],
        Rounds = Rounds.Select(r => new OrchestrationRound
        {
            Index = r.Index, Skipped = [.. r.Skipped], Guaranteed = [.. r.Guaranteed],
            Order = [.. r.Order], Weights = new(r.Weights)
        }).ToList()
    };

    internal OrchestrationProfile ForDraw(string method, DrawListKey key)
    {
        var rules = RulesFor(method);
        return new OrchestrationProfile
        {
            Id = Id, SourceListName = key.Name, IsActive = true,
            Target = key.IsPrize ? OrchestrationTarget.Lottery : OrchestrationTarget.RollCall,
            RoundCount = RoundCount, Rules = rules, Rounds = [.. Rounds],
            Members = rules.Exclude ? Excluded.Select(id => new OrchestrationMember { RecordId = id, IsExcluded = true }).ToList() : [],
            RosterMethod = method
        };
    }
}
