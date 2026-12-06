using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace SecRandom.Controls.Guide;

/// <summary>
///     引导锚点高亮控件。作为 Adorner 附加到目标控件上：虚线圆角框加四角圆点，
///     颜色跟随主题强调色，与聚光压暗效果区分开。
/// </summary>
public class GuideHighlight : Control
{
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var accent = GetAccentBrush();
        if (accent is null)
            return;

        var bounds = new Rect(Bounds.Size).Deflate(4);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        // 虚线圆角框
        var dashPen = new Pen(accent, 1.5, new DashStyle([3, 3], 0), PenLineCap.Round);
        context.DrawRectangle(null, dashPen, bounds, 10, 10);

        // 四角圆点
        const double dotRadius = 2.5;
        foreach (var corner in new[]
                 {
                     new Point(bounds.Left, bounds.Top),
                     new Point(bounds.Right, bounds.Top),
                     new Point(bounds.Left, bounds.Bottom),
                     new Point(bounds.Right, bounds.Bottom)
                 })
        {
            context.DrawEllipse(accent, null, corner, dotRadius, dotRadius);
        }
    }

    private static IBrush? GetAccentBrush()
    {
        if (Application.Current is not null &&
            Application.Current.TryGetResource("SystemAccentColor", null, out var value) &&
            value is Color color)
            return new SolidColorBrush(color);
        return null;
    }
}
