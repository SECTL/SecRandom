using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace SecRandom.Helpers;

/// <summary>
///     把一个下拉框的选项集合按目标列表就地同步：只增删差异，绝不清空重填。
/// </summary>
/// <remarks>
///     <para>
///         <b>为什么不能 <c>Clear()</c> 再逐项 Add。</b> Avalonia 的 <c>ComboBox</c> 在 <c>ItemsSource</c>
///         被清空时会把 <c>SelectedItem</c> 顶成 <c>null</c> 并沿双向绑定写回 ViewModel。一次「刷新」于是变成
///         两次加载：第一次是「什么都没选中」，第二次才是原来的选择；中间那一次会把依赖选中项才有的选项
///         （记录组、目标组）重建成空表，用户看到的就是「刷新后下拉被清空」。
///     </para>
///     <para>
///         就地同步保留了原来的实例，<c>SelectedItem</c> 因此始终指向列表里的同一个对象，选中项不会跳。
///     </para>
/// </remarks>
public static class ObservableCollectionSync
{
    /// <summary>把 <paramref name="target" /> 同步成 <paramref name="desired" /> 的内容与顺序。</summary>
    public static void Sync<T>(ObservableCollection<T> target, IEnumerable<T> desired,
        IEqualityComparer<T>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(target);

        var wanted = desired.ToList();
        comparer ??= EqualityComparer<T>.Default;

        for (var index = target.Count - 1; index >= 0; index--)
            if (!wanted.Contains(target[index], comparer))
                target.RemoveAt(index);

        for (var index = 0; index < wanted.Count; index++)
        {
            if (index < target.Count && comparer.Equals(target[index], wanted[index]))
                continue;

            var existing = IndexOf(target, wanted[index], comparer);
            if (existing >= 0)
                target.Move(existing, index);
            else
                target.Insert(index, wanted[index]);
        }

        while (target.Count > wanted.Count)
            target.RemoveAt(target.Count - 1);
    }

    /// <summary>把 <paramref name="target" /> 里排在 <paramref name="fixedCount" /> 之后的具名项同步成 <paramref name="names" />。</summary>
    /// <remarks>
    ///     记录组下拉的前几项是固定项（全部/默认），它们不参与增删；具名组按名字比较，
    ///     这样「刷新」不会把已经存在的组换成新实例。
    /// </remarks>
    public static void SyncTail<T>(ObservableCollection<T> target, IReadOnlyList<string> names, int fixedCount,
        Func<T, string> valueOf, Func<string, T> factory)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(valueOf);
        ArgumentNullException.ThrowIfNull(factory);

        for (var index = target.Count - 1; index >= fixedCount; index--)
            if (!names.Contains(valueOf(target[index]), StringComparer.Ordinal))
                target.RemoveAt(index);

        for (var index = 0; index < names.Count; index++)
        {
            var position = fixedCount + index;
            if (position < target.Count && string.Equals(valueOf(target[position]), names[index], StringComparison.Ordinal))
                continue;

            var existing = IndexOfValue(target, names[index], fixedCount, valueOf);
            if (existing >= 0)
                target.Move(existing, position);
            else
                target.Insert(position, factory(names[index]));
        }

        while (target.Count > fixedCount + names.Count)
            target.RemoveAt(target.Count - 1);
    }

    private static int IndexOf<T>(IReadOnlyList<T> items, T value, IEqualityComparer<T> comparer)
    {
        for (var index = 0; index < items.Count; index++)
            if (comparer.Equals(items[index], value))
                return index;

        return -1;
    }

    private static int IndexOfValue<T>(IReadOnlyList<T> items, string value, int start, Func<T, string> valueOf)
    {
        for (var index = start; index < items.Count; index++)
            if (string.Equals(valueOf(items[index]), value, StringComparison.Ordinal))
                return index;

        return -1;
    }
}
