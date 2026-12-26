using System;
using System.Collections.Generic;
using SecRandom.Core.Services.Stats;
using SecRandom.Views.SettingsPages.ListManagement;
using Resources = SecRandom.Langs.SettingsPages.More.Resources;

namespace SecRandom.Views.SettingsPages.More;

/// <summary>确认预览与实际清空共用同一范围；同名名单的显示标签不能用作存储键。</summary>
internal sealed class OverviewClearTarget
{
    private enum Scope { All, Lists, RandomNumbers }

    public static OverviewClearTarget All { get; } = new(Scope.All);
    public static OverviewClearTarget Lists { get; } = new(Scope.Lists);
    public static OverviewClearTarget RandomNumbers { get; } = new(Scope.RandomNumbers);

    public static OverviewClearTarget ForList(RosterChoice list)
    {
        // 旧接口将空名称解释为清空整个存储。
        ArgumentException.ThrowIfNullOrWhiteSpace(list.Key.Name);
        return new OverviewClearTarget(Scope.Lists, list);
    }

    private OverviewClearTarget(Scope scope, RosterChoice? list = null)
    {
        _scope = scope;
        List = list;
    }

    private readonly Scope _scope;
    public bool IncludesLists => _scope is Scope.All or Scope.Lists;
    public bool IncludesRandomNumbers => _scope is Scope.All or Scope.RandomNumbers;
    private RosterChoice? List { get; }

    public string Subject => _scope switch
    {
        Scope.All => Resources.C_ClearOverview_All,
        Scope.RandomNumbers => Resources.C_ClearOverview_RandomNumbers,
        _ => List?.Label ?? Resources.C_ClearOverview_Lists
    };

    public string Description => _scope switch
    {
        Scope.All => Resources.M_ClearOverview_Content,
        Scope.RandomNumbers => Resources.M_ClearOverview_RandomNumbersContent,
        _ when List is null => Resources.M_ClearOverview_ListsContent,
        _ => string.Format(Resources.M_ClearOverview_ProfileContent, List.Label)
    };

    public IReadOnlyList<OverviewProfileStatisticsSnapshot> SelectProfiles(OverviewStatisticsSnapshot overview)
    {
        if (!IncludesLists)
            return [];
        if (List is null)
            return [.. overview.RollCall.Values, .. overview.Lottery.Values];

        var store = List.Key.IsPrize ? overview.Lottery : overview.RollCall;
        return store.TryGetValue(List.Key.Name, out var profile) ? [profile] : [];
    }

    public void Clear(IOverviewStatisticsService overview)
    {
        if (_scope == Scope.All)
            overview.Clear();
        else if (_scope == Scope.RandomNumbers)
            overview.ClearRandomNumberStatistics();
        else if (List is null)
            overview.ClearListStatistics();
        else if (List.Key.IsPrize)
            overview.ClearPrizeStatistics(List.Key.Name);
        else
            overview.ClearStudentStatistics(List.Key.Name);
    }
}
