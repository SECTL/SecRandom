using Avalonia;
using Avalonia.Controls;
using SecRandom.Core.Services.FloatingWindow;

namespace SecRandom.Views.MainPages;

/// <summary>纯图按结果区而非头像边长排版。保留滚动容器，结果很多时不把图压成细条。</summary>
public sealed class RollCallImageTile : Decorator
{
    public static readonly StyledProperty<Rect> ViewportProperty =
        AvaloniaProperty.Register<RollCallImageTile, Rect>(nameof(Viewport));
    public static readonly StyledProperty<int> ResultCountProperty =
        AvaloniaProperty.Register<RollCallImageTile, int>(nameof(ResultCount), 1);

    static RollCallImageTile() => AffectsMeasure<RollCallImageTile>(ViewportProperty, ResultCountProperty);

    public Rect Viewport { get => GetValue(ViewportProperty); set => SetValue(ViewportProperty, value); }
    public int ResultCount { get => GetValue(ResultCountProperty); set => SetValue(ResultCountProperty, value); }

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = Math.Max(1, ResultCount);
        var width = Math.Max(1, Viewport.Width - 16);
        var height = Math.Max(1, Viewport.Height);
        var columns = QuickDrawResultGridLayout.ResolveColumns(count, width, height, 120, 96);
        var rows = Math.Ceiling((double)count / columns);
        // 每个动画宿主自带 8 DIP 外边距；最小高度只用于多行场景。
        var cell = new Size(Math.Min(availableSize.Width, Math.Max(1, Math.Floor(width / columns) - 16)),
            Math.Min(availableSize.Height, Math.Max(rows > 1 ? 80 : 1, Math.Floor(height / rows) - 16)));
        Child?.Measure(cell);
        return cell;
    }
}
