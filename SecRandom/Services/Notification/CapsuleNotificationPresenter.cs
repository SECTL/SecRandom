using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using SecRandom.Core.Enums;
using SecRandom.Core.Models;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Services.Ipc;
using SecRandom.Views;
using ToolbarWindow = SecRandom.Views.FloatingWindow;

namespace SecRandom.Services.Notification;

/// <summary>捕获触发瞬间的桌面像素坐标，避免授权、动画或浮窗收起后再查找焦点。</summary>
public readonly record struct CapsuleAnchor(PixelRect Bounds, bool Beside)
{
    internal static CapsuleAnchor? FromButton(object? source)
    {
        if (source is not Button button || TopLevel.GetTopLevel(button) is not Window ||
            !App.SupportsProgrammaticWindowPositioning) return null;
        var a = button.PointToScreen(default);
        var b = button.PointToScreen(new Point(button.Bounds.Width, button.Bounds.Height));
        return b.X > a.X && b.Y > a.Y ? new CapsuleAnchor(new PixelRect(a.X, a.Y, b.X - a.X, b.Y - a.Y), false) : null;
    }

    internal static CapsuleAnchor? FromFloatingWindow(ToolbarWindow? window)
    {
        if (window is null || !App.SupportsProgrammaticWindowPositioning) return null;
        var size = PixelSize.FromSize(window.Bounds.Size, window.RenderScaling);
        return new CapsuleAnchor(new PixelRect(window.Position, size), true);
    }
}

/// <summary>复制数据与展示使用同一份已提交内容。制表符分列，换行分行。</summary>
internal sealed record CapsuleResult(string Text, string ClipboardText, IReadOnlyList<string?>? Pictures = null)
{
    internal static CapsuleResult Create(IEnumerable<string> items, int columns)
    {
        var rows = items.Select(item => item.ReplaceLineEndings(" ").Replace('\t', ' ').Trim())
            .Chunk(Math.Max(1, columns)).ToArray();
        return new CapsuleResult(string.Join(" | ", rows.SelectMany(row => row)),
            string.Join(Environment.NewLine, rows.Select(row => string.Join("\t", row))));
    }

    internal static CapsuleResult FromDraw(MainConfigModel config, NotificationSettingsType kind,
        IReadOnlyList<FullscreenResultItem>? items, IReadOnlyCollection<string> fallback)
    {
        if (items is not { Count: > 0 }) return Create(fallback, 1);
        var content = items[0].IsNumber ? ResultContent.Number : ResultPresentation.Resolve(config, kind);
        // 仅图片模式保留匿名展示，不通过剪贴板泄露姓名或编号。
        if (content == ResultContent.Image)
            return new CapsuleResult(string.Empty, string.Empty, items.Select(x => x.ImagePath).ToArray());
        var projected = FullscreenNotificationComposer.Project(items, content, false, appendTags: true);
        return Create(projected.Select(item => item.DisplayText), items[0].ColumnCount);
    }
}

internal static class CapsulePlacement
{
    internal static NotificationMonitor?[] Screens(IReadOnlyList<NotificationMonitor> screens,
        CapsuleNotificationSettings settings, bool canPosition, ref CapsuleAnchor? origin)
    {
        if (canPosition && settings.FollowSource && origin is { } anchor &&
            screens.FirstOrDefault(s => s.Bounds.Contains(anchor.Bounds.Center)) is { } screen)
            return [screen];
        origin = null;
        return NotificationMonitor.Resolve(screens, settings.EnabledMonitors, canPosition);
    }

    internal static PixelPoint Position(PixelRect area, PixelSize size, CapsuleAnchor? origin,
        CapsuleNotificationSettings settings, double scale)
    {
        int x, y;
        if (origin is { } anchor)
        {
            var bounds = anchor.Bounds;
            x = bounds.Center.X - size.Width / 2;
            y = bounds.Center.Y - size.Height / 2;
            if (anchor.Beside)
            {
                var gap = (int)Math.Round(8 * scale);
                var left = bounds.X - gap - size.Width;
                var right = bounds.Right + gap;
                var fitsLeft = left >= area.X;
                var fitsRight = right + size.Width <= area.Right;
                if (fitsLeft || fitsRight)
                    x = fitsRight && (!fitsLeft || bounds.Center.X <= area.Center.X) ? right : left;
                else
                    y = bounds.Center.Y <= area.Center.Y ? bounds.Bottom + gap : bounds.Y - size.Height - gap;
            }
        }
        else
        {
            var (h, v) = NotificationWindowAnchorLayout.Resolve(settings.WindowPosition);
            x = (h switch
            {
                NotificationWindowHorizontalAnchor.Left => area.X,
                NotificationWindowHorizontalAnchor.Right => area.Right - size.Width,
                _ => area.Center.X - size.Width / 2
            }) + settings.HorizontalOffset;
            y = (v switch
            {
                NotificationWindowVerticalAnchor.Top => area.Y,
                NotificationWindowVerticalAnchor.Bottom => area.Bottom - size.Height,
                _ => area.Center.Y - size.Height / 2
            }) + settings.VerticalOffset;
        }
        return new PixelPoint(Math.Clamp(x, area.X, Math.Max(area.X, area.Right - size.Width)),
            Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - size.Height)));
    }
}

/// <summary>每次交付先确定一次表情和动作，多屏镜像共用。连续触发时复用窗口并替换旧内容。</summary>
internal sealed class CapsuleNotificationPresenter
{
    private readonly List<CapsuleNotificationWindow> _windows = [];
    private string? _previous;

    internal void Show(CapsuleNotificationSettings settings, CapsuleResult result, CapsuleAnchor? origin,
        int seconds, bool animate)
    {
        var face = CapsuleFaces.Choose(settings, _previous);
        _previous = face;
        var motion = (CapsuleMotion)settings.Motion;
        if (motion == CapsuleMotion.Shuffle) motion = (CapsuleMotion)Random.Shared.Next(4);
        if (!animate || Helpers.UiRenderQuality.IsLowSpecMode) motion = CapsuleMotion.Still;
        var first = _windows.FirstOrDefault() ?? Create();
        var targets = CapsulePlacement.Screens(NotificationMonitor.Read(first.Screens), settings,
            App.SupportsProgrammaticWindowPositioning, ref origin);
        foreach (var extra in _windows.Skip(targets.Length).ToArray()) extra.Close();
        for (var i = 0; i < targets.Length; i++)
        {
            var window = i < _windows.Count ? _windows[i] : Create();
            window.Present(settings, result, face, motion, seconds, targets[i], origin);
        }
    }

    private CapsuleNotificationWindow Create()
    {
        var window = new CapsuleNotificationWindow();
        _windows.Add(window);
        NotificationVisibility.Track(window);
        window.Closed += (_, _) => _windows.Remove(window);
        return window;
    }

    internal void Close()
    {
        foreach (var window in _windows.ToArray()) window.Close();
    }
}
