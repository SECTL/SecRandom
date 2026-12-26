namespace SecRandom.Shared.Models.Profile;

/// <summary>
///     把一个成员/奖品的完整历史收窄到某个记录组。
/// </summary>
/// <remarks>
///     抽取端和名单管理端必须用同一份投影，否则"提示说的次数"和"权重用的次数"会分叉。
///     两种"空"在这里是刻意区分的：<see langword="null" /> 表示不做组过滤（功能关闭），
///     空串表示默认记录组，只统计没有组标记的记录。
/// </remarks>
public static class HistoryScope
{
    /// <summary>默认记录组：没有组标记的记录都落在这里，它永远不会出现在组目录里。</summary>
    public const string DefaultGroup = "";

    public static History Filter(History history, string? historyGroup)
    {
        ArgumentNullException.ThrowIfNull(history);

        var matches = history.Histories
            .Where(item => historyGroup is null
                           || string.Equals(item.HistoryGroup, historyGroup, StringComparison.Ordinal))
            .OrderBy(item => item.DrawTime)
            .ToArray();

        History result = new()
        {
            TotalCount = matches.Length,
            LastDrawnTime = matches.LastOrDefault()?.DrawTime ?? DateTime.MinValue
        };
        foreach (var item in matches)
            result.Histories.Add(item);

        return result;
    }

    /// <summary>某个记录组里的抽取次数；组名传 <see cref="DefaultGroup" /> 即默认组。</summary>
    public static int CountIn(History history, string historyGroup) => Filter(history, historyGroup).TotalCount;
}
