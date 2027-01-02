using System;
using System.Collections.Generic;
using System.Linq;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Profiles;
using SecRandom.Langs.SettingsPages.ListManagement.RosterTransfer;

namespace SecRandom.Views.SettingsPages.ListManagement;

public sealed record RosterChoice(DrawListKey Key, string Label)
{
    public override string ToString() => Label;

    public RosterChoice WithReservedLabel(string reserved) => Label == reserved
        ? this with { Label = FieldLabel(Key) } : this;

    private static string FieldLabel(DrawListKey key) =>
        $"{key.Name} {RosterTransferText.Get(key.IsPrize ? "C_RuleStockFields" : "C_RuleGroupFields")}";

    internal static RosterChoice[] WithNumbers(IReadOnlyList<DrawListKey> keys, string label) =>
        [new(new DrawListKey(RosterSelection.None, false), label), .. InOrder(keys).Select(item => item.WithReservedLabel(label))];

    public static IReadOnlyList<RosterChoice> Load(IProfileCatalogManager catalog, bool allowInventory)
    {
        var keys = catalog.GetStudentListNames().Select(name => new DrawListKey(name, false));
        if (allowInventory)
            keys = keys.Concat(catalog.GetPrizeListNames().Select(name => new DrawListKey(name, true)));
        return InOrder(LocalOrder(keys));
    }

    // 设置页可能只显示一种名单。按完整键读取已存顺序，不把局部结果写回配置。
    internal static DrawListKey[] LocalOrder(IEnumerable<DrawListKey> keys) =>
        RosterOrder.Resolve(keys, IAppHost.TryGetService<MainConfigHandler>()?.Data.DrawListOrder ?? []);

    internal static IReadOnlyList<RosterChoice> Merge(IEnumerable<DrawListKey> keys) =>
        InOrder(keys.OrderBy(key => key.Name, StringComparer.CurrentCultureIgnoreCase).ToArray());

    internal static IReadOnlyList<RosterChoice> InOrder(IReadOnlyList<DrawListKey> keys)
    {
        // 旧版允许两种存储重名。只给冲突行补充字段提示，选择和写入始终使用完整 key。
        var counts = keys.CountBy(key => key.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        return keys.Select(key => new RosterChoice(key, counts[key.Name] == 1 ? key.Name : FieldLabel(key))).ToArray();
    }
}
