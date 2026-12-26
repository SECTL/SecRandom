using System.Collections.Generic;
using System.Linq;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Profiles;
using SecRandom.Views.SettingsPages.ListManagement;

namespace SecRandom.Views.SettingsPages.History;

internal static class HistoryRosterChoices
{
    internal static IReadOnlyList<RosterChoice> Load(out HashSet<DrawListKey> histories)
    {
        var catalog = IAppHost.GetService<IProfileCatalogManager>();
        var config = IAppHost.GetService<MainConfigHandler>().Data;
        var query = IAppHost.GetService<IHistoryQueryService>();
        var rosters = RosterOrder.Load(catalog, config, persist: false);
        histories = query.GetStudentHistoryNames().Select(name => new DrawListKey(name, false))
            .Concat(query.GetPrizeHistoryNames().Select(name => new DrawListKey(name, true)))
            .Where(key => RosterSelection.IsUsable(key.Name)).ToHashSet();

        // 已删名单保留的历史排在现有名单之后，不写回名单顺序。同名的两种名单按完整键区分。
        var retained = RosterOrder.Resolve(histories.Except(rosters), []);
        return RosterChoice.InOrder([.. rosters, .. retained]);
    }
}
