using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace SecRandom.Core.Controls;

/// <summary>
///     正圆进度环：用一段圆弧表示比例（0–1），环本身不画任何文字。
/// </summary>
/// <remarks>
///     输入框这类「已用掉多少额度」的提示需要一条又细又可控的环：FluentAvalonia 的
///     <c>ProgressRing</c> 没有描边粗细属性，做不出「加粗一点」的效果，所以这里自绘。
///     轨道（<see cref="TrackBrush" />）始终画整圈，缺口处因此不会看起来像断线；
///     圆弧用足够密的折线近似，满圈时首尾自然重合，不依赖 ArcSegment 在 360° 上的退化行为。
/// </remarks>
public sealed class CircularProgressRing : Control
{
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<CircularProgressRing, double>(nameof(Value));

    public static readonly StyledProperty<double> ThicknessProperty =
        AvaloniaProperty.Register<CircularProgressRing, double>(nameof(Thickness), 3.5);

    public static readonly StyledProperty<IBrush?> RingBrushProperty =
        AvaloniaProperty.Register<CircularProgressRing, IBrush?>(nameof(RingBrush));

    public static readonly StyledProperty<IBrush?> TrackBrushProperty =
        AvaloniaProperty.Register<CircularProgressRing, IBrush?>(nameof(TrackBrush));

    static CircularProgressRing()
    {
        AffectsRender<CircularProgressRing>(ValueProperty, ThicknessProperty, RingBrushProperty,
            TrackBrushProperty);
    }

    /// <summary>进度比例，0 = 空环，1 = 整圈；超出范围按 0–1 截断。</summary>
    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>描边粗细，默认略粗于系统小号进度环。</summary>
    public double Thickness
    {
        get => GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    /// <summary>圆弧颜色。</summary>
    public IBrush? RingBrush
    {
        get => GetValue(RingBrushProperty);
        set => SetValue(RingBrushProperty, value);
    }

    /// <summary>底槽颜色，通常用同一强调色的低透明度版本。</summary>
    public IBrush? TrackBrush
    {
        get => GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0)
            return;

        var thickness = Math.Clamp(Thickness, 1, size / 3);
        var radius = (size - thickness) / 2;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);

        if (TrackBrush is { } track)
            context.DrawEllipse(null, new Pen(track, thickness), center, radius, radius);

        var progress = Math.Clamp(Value, 0, 1);
        if (progress <= 0 || RingBrush is not { } ring)
            return;

        var pen = new Pen(ring, thickness, null, PenLineCap.Round);
        var sweep = progress * Math.PI * 2;
        var steps = Math.Max(2, (int)Math.Ceiling(sweep * radius / 2));
        var start = -Math.PI / 2;
        var previous = PointOnCircle(center, radius, start);

        for (var i = 1; i <= steps; i++)
        {
            var current = PointOnCircle(center, radius, start + sweep * i / steps);
            context.DrawLine(pen, previous, current);
            previous = current;
        }
    }

    private static Point PointOnCircle(Point center, double radius, double angle)
    {
        return new Point(
            center.X + radius * Math.Cos(angle),
            center.Y + radius * Math.Sin(angle));
    }
}
