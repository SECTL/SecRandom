using SecRandom.Core.Models;

namespace SecRandom.Core.Services.Profiles;

/// <summary>
///     Well-known roster selection values shared by the main draw pages, their draw settings, and the
///     profile defaults. The visible label of <see cref="None" /> is always resolved from the page's own
///     localization resources; only this stable token is ever persisted.
/// </summary>
public static class RosterSelection
{
    /// <summary>
    ///     Stored in <c>RollCallSettings.DefaultClass</c> / <c>LotterySettings.DefaultPool</c> (and the quick
    ///     draw default) when the user picked the "no roster" mode. An empty or missing value keeps its old
    ///     meaning of "not configured yet".
    /// </summary>
    public const string None = "__no_list__";

    /// <summary>主页面和设置页共用同一默认值。旧版同名名单必须按完整键匹配，不能仅按显示名还原。</summary>
    public static DrawListKey ResolveDefault(MainConfigModel config, IEnumerable<DrawListKey> available)
    {
        var keys = available.Where(key => IsUsable(key.Name)).ToArray();
        var numbers = new DrawListKey(None, false);
        var configured = config.DefaultDrawList ?? new DrawListKey(config.RollCallSettings.DefaultClass, false);
        if (IsNone(configured.Name)) return numbers;
        if (keys.Contains(configured)) return configured;
        var first = keys.FirstOrDefault(key => !key.IsPrize);
        if (IsUsable(first.Name)) return first;
        var legacy = new DrawListKey(config.LotterySettings.DefaultPool, true);
        return keys.Contains(legacy) ? legacy : keys.FirstOrDefault(numbers);
    }

    internal static DrawListKey QuickDrawDefault(MainConfigModel config, IReadOnlyList<DrawListKey> ordered)
    {
        var settings = config.QuickDrawSettings;
        if (settings.DefaultList is { } saved) return saved;
        return ordered.Count > 0 ? ordered[0] : new(None, false);
    }

    /// <summary>Largest inclusive number-range span the number draw accepts, mirroring the settings UI.</summary>
    public const int MaxNumberRangeSpan = 200;

    public static bool IsNone(string? value) => string.Equals(value, None, StringComparison.Ordinal);

    /// <summary>True for a real roster name: non-blank and not the no-roster sentinel.</summary>
    public static bool IsUsable(string? value) => !string.IsNullOrWhiteSpace(value) && !IsNone(value);

    public static bool IsValidRange(int rangeStart, int rangeEnd) =>
        rangeStart >= 0 && rangeEnd >= rangeStart && rangeEnd - rangeStart < MaxNumberRangeSpan;

    /// <summary>Clamps a user-entered end value so the inclusive span never exceeds the supported limit.</summary>
    public static int ClampEnd(int rangeStart, int rangeEnd)
    {
        if (rangeStart < 0)
            rangeStart = 0;
        if (rangeEnd < rangeStart)
            return rangeStart;
        return (int)Math.Min(rangeEnd, (long)rangeStart + MaxNumberRangeSpan - 1);
    }
}
