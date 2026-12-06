using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace SecRandom.Controls.Guide;

/// <summary>
///     教学聚光压暗控件。作为 Adorner 附加到窗口内容根上：整窗压暗，
///     只在目标控件位置留出圆角"洞"并描一圈强调色边框。
/// </summary>
public class GuideSpotlight : Control
{
    public static readonly StyledProperty<double> FullscreenDimOpacityProperty =
        AvaloniaProperty.Register<GuideSpotlight, double>(nameof(FullscreenDimOpacity), 0.55);

    /// <summary>没有目标控件时整窗的压暗程度（0~1）</summary>
    public double FullscreenDimOpacity
    {
        get => GetValue(FullscreenDimOpacityProperty);
        set => SetValue(FullscreenDimOpacityProperty, value);
    }

    private Control? _target;
    private Rect? _holeRect;

    /// <summary>聚光目标；null 时整窗均匀压暗</summary>
    public Control? Target
    {
        get => _target;
        set
        {
            if (_target is not null)
                _target.LayoutUpdated -= TargetOnLayoutUpdated;
            _target = value;
            if (_target is not null)
                _target.LayoutUpdated += TargetOnLayoutUpdated;
            UpdateHoleRect();
            InvalidateVisual();
        }
    }

    /// <summary>进入动画已跳过的上一句（避免每次切句都闪一下）</summary>
    public bool DisableIntro { get; init; }

    private void TargetOnLayoutUpdated(object? sender, EventArgs e) => UpdateHoleRect();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateHoleRect();
        InvalidateVisual();
    }

    private void UpdateHoleRect()
    {
        if (_target is null)
        {
            _holeRect = null;
            return;
        }

        var topLeft = _target.TranslatePoint(new Point(0, 0), this);
        if (topLeft is null)
        {
            _holeRect = null;
            return;
        }

        var bounds = _target.Bounds;
        // 洞比目标大一圈，视觉上留出呼吸空间
        _holeRect = new Rect(topLeft.Value.X - 6, topLeft.Value.Y - 6, bounds.Width + 12, bounds.Height + 12);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var dim = new SolidColorBrush(Color.FromArgb((byte)(FullscreenDimOpacity * 255), 0, 0, 0));
        var bounds = new Rect(Bounds.Size);

        if (_holeRect is not { } holeRectValue)
        {
            context.FillRectangle(dim, bounds);
            return;
        }

        // 用"四块暗板"挖出圆角洞：上下左右各一块，实现方式简单且不受几何裁剪 API 差异影响
        var hole = holeRectValue.Intersect(bounds);
        if (hole.Width <= 0 || hole.Height <= 0)
        {
            context.FillRectangle(dim, bounds);
            return;
        }

        if (hole.Y > 0)
            context.FillRectangle(dim, new Rect(0, 0, bounds.Width, hole.Y));
        if (hole.Bottom < bounds.Height)
            context.FillRectangle(dim, new Rect(0, hole.Bottom, bounds.Width, bounds.Height - hole.Bottom));
        if (hole.X > 0)
            context.FillRectangle(dim, new Rect(0, hole.Y, hole.X, hole.Height));
        if (hole.Right < bounds.Width)
            context.FillRectangle(dim, new Rect(hole.Right, hole.Y, bounds.Width - hole.Right, hole.Height));

        // 洞的边缘描一圈强调色，帮助视线聚焦
        var accent = TryGetAccentBrush();
        var pen = new Pen(accent, 2);
        context.DrawRectangle(null, pen, hole.Deflate(1), 8, 8);
    }

    private static IBrush? TryGetAccentBrush()
    {
        if (Application.Current is not null &&
            Application.Current.TryGetResource("SystemAccentColor", null, out var value) &&
            value is Color color)
            return new SolidColorBrush(color);
        return new SolidColorBrush(Color.FromRgb(0x53, 0x4A, 0xB7));
    }
}
