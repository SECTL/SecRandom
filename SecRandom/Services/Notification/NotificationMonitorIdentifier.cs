using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;

namespace SecRandom.Services.Notification;

public static class NotificationMonitorIdentifier
{
    private const string BoundsPrefix = "bounds:";

    public static string Get(string? displayName, PixelRect bounds)
    {
        return string.IsNullOrWhiteSpace(displayName)
            ? $"{BoundsPrefix}{bounds.X}:{bounds.Y}:{bounds.Width}:{bounds.Height}"
            : displayName;
    }

    public static bool Matches(string? displayName, PixelRect bounds, string identifier)
    {
        return string.Equals(Get(displayName, bounds), identifier, StringComparison.OrdinalIgnoreCase)
            || string.Equals(displayName, identifier, StringComparison.OrdinalIgnoreCase)
            || string.Equals(
                $"{BoundsPrefix}{bounds.X}:{bounds.Y}:{bounds.Width}:{bounds.Height}",
                identifier,
                StringComparison.OrdinalIgnoreCase);
    }

    public static string GetLabel(
        string? displayName,
        PixelRect bounds,
        bool isPrimary,
        int index,
        string format,
        string primarySuffix)
    {
        var name = string.IsNullOrWhiteSpace(displayName) ? $"Display {index + 1}" : displayName;
        return string.Format(
            format,
            name,
            bounds.Width,
            bounds.Height,
            bounds.X,
            bounds.Y,
            isPrimary ? primarySuffix : string.Empty);
    }
}

/// <summary>一条通知按同一份屏幕布局选屏、定位与采样，避免不同窗口各自回退到主屏。</summary>
internal sealed record NotificationMonitor(string? Name, PixelRect Bounds, PixelRect WorkingArea,
    double Scaling, bool IsPrimary)
{
    internal static NotificationMonitor[] Read(Screens? screens)
    {
        if (screens?.All is not { Count: > 0 } all) return [];
        var nativeNames = WindowsMonitorNameProvider.GetNames();
        return all.Select(screen =>
        {
            nativeNames.TryGetValue(screen.Bounds.Position, out var nativeName);
            var name = string.IsNullOrWhiteSpace(screen.DisplayName) ? nativeName : screen.DisplayName;
            return new NotificationMonitor(name, screen.Bounds, screen.WorkingArea, screen.Scaling, screen.IsPrimary);
        }).ToArray();
    }

    // 同型号屏幕可能同名，使用现有的 bounds 标识分别保存。旧名称仍按原规则命中第一块屏。
    internal string Identifier(IReadOnlyList<NotificationMonitor> all) =>
        NotificationMonitorIdentifier.Get(all.Count(m => string.Equals(m.Name, Name,
            StringComparison.OrdinalIgnoreCase)) > 1 ? null : Name, Bounds);

    internal static NotificationMonitor? Find(IReadOnlyList<NotificationMonitor> all, string id) =>
        all.FirstOrDefault(m => NotificationMonitorIdentifier.Matches(m.Name, m.Bounds, id));

    internal static NotificationMonitor?[] Resolve(IReadOnlyList<NotificationMonitor> all,
        IReadOnlyList<string> selected, bool canPosition)
    {
        if (canPosition && selected.Count > 0)
        {
            var targets = selected.Select(id => Find(all, id)).OfType<NotificationMonitor>()
                .DistinctBy(m => m.Bounds).ToArray();
            if (targets.Length > 0) return targets;
        }

        // 屏幕信息暂不可用时也保留一个由窗口系统定位的通知。
        return [all.FirstOrDefault(m => m.IsPrimary) ?? all.FirstOrDefault()];
    }

    internal double Scale(TopLevel top) => double.IsFinite(Scaling) && Scaling > 0 ? Scaling : top.RenderScaling;
}
