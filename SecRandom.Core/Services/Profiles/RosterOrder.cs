using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Models;

namespace SecRandom.Core.Services.Profiles;

/// <summary>主页面和名单管理共用的显示顺序。只用完整目录校正配置，绝不从勾选项推断目录。</summary>
internal static class RosterOrder
{
    internal static DrawListKey[] Load(IProfileCatalogManager catalog, MainConfigModel config,
        IEnumerable<DrawListKey>? preferred = null, bool persist = true)
    {
        var available = ReadKeys(catalog, out var complete);
        var order = Resolve(available, preferred ?? config.DrawListOrder);
        // 某个库暂时打不开时，只显示可读部分，保留另一部分原有的位置。
        if (complete && persist && !config.DrawListOrder.SequenceEqual(order)) config.DrawListOrder = order;
        return order;
    }

    private static IEnumerable<DrawListKey> ReadKeys(IProfileCatalogManager catalog, out bool complete)
    {
        if (catalog is ProfileCatalogManager manager) return manager.GetRosterKeys(out complete);
        complete = true;
        return catalog.GetStudentListNames().Select(name => new DrawListKey(name, false))
            .Concat(catalog.GetPrizeListNames().Select(name => new DrawListKey(name, true)));
    }

    internal static DrawListKey[] Resolve(IEnumerable<DrawListKey> available, IEnumerable<DrawListKey> preferred)
    {
        var remaining = available.Where(key => RosterSelection.IsUsable(key.Name)).ToHashSet();
        var result = preferred.Where(remaining.Remove).ToList();
        result.AddRange(remaining.OrderBy(key => key.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(key => key.IsPrize));
        return result.ToArray();
    }

    internal static void Append(IProfileCatalogManager catalog, MainConfigModel config, DrawListKey key)
    {
        if (!RosterSelection.IsUsable(key.Name) || config.DrawListOrder.Contains(key)) return;
        // 首次升级可能在打开抽取页之前就导入新名单，先补齐旧目录。
        if (config.DrawListOrder.Length == 0)
        {
            var existing = ReadKeys(catalog, out var complete);
            if (complete) config.DrawListOrder = [.. Resolve(existing.Where(item => item != key), []), key];
        }
        else config.DrawListOrder = [.. config.DrawListOrder, key];
    }
}
