using Avalonia;
using Avalonia.Controls;

namespace SecRandom.Views.MainPages;

/// <summary>多名单按选择顺序逐行显示，同批卡片共用结果区的宽高预算。</summary>
public sealed class ResultColumnsPanel : Panel
{
    public static readonly StyledProperty<double> ViewportHeightProperty =
        AvaloniaProperty.Register<ResultColumnsPanel, double>(nameof(ViewportHeight));
    public static readonly StyledProperty<int> CardCountProperty =
        AvaloniaProperty.Register<ResultColumnsPanel, int>(nameof(CardCount), 1);

    static ResultColumnsPanel() => AffectsMeasure<ResultColumnsPanel>(ViewportHeightProperty, CardCountProperty);

    public double ViewportHeight { get => GetValue(ViewportHeightProperty); set => SetValue(ViewportHeightProperty, value); }
    public int CardCount { get => GetValue(CardCountProperty); set => SetValue(CardCountProperty, value); }

    // 外层每边有 8 的动画外边距和 7 的内边距。量测宽度已扣除一张卡的留白。
    private const double CardInsets = 2 * (8 + 7);
    private const double MinimumCellWidth = 120;
    private const double MaximumCellWidth = 218;
    private int _columns;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count == 0) return default;
        var layout = ChooseLayout(availableSize.Width);
        _columns = layout.Columns;
        var rows = Rows(Children.Count, _columns);
        var height = rows > 1 && _columns > 1 ? layout.CellSize : 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(layout.CellSize, double.PositiveInfinity));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(layout.CellSize * _columns, height * rows);
    }

    private (int Columns, double CellSize) ChooseLayout(double width)
    {
        // ScrollViewer 的纵向量测没有上限，用结果区实际高度比较横、竖两种紧凑网格。
        var height = ViewportHeight > 0 ? ViewportHeight : double.PositiveInfinity;
        var side = (int)Math.Ceiling(Math.Sqrt(Children.Count));
        var wide = (int)Math.Clamp(width / MinimumCellWidth, 1, side);
        var tall = Children.Count <= 2 ? wide : Math.Min(wide, Rows(Children.Count, side));
        var cards = Math.Max(1, CardCount);
        // 同时枚举每行的卡片数和卡内的列数，尽量让所有卡片放下后每格仍然足够大。
        var bestFit = double.NegativeInfinity;
        var bestColumns = 1;
        var cellSize = Math.Min(width, MaximumCellWidth);
        for (var columns = wide; columns >= tall; columns--)
        {
            var rows = Rows(Children.Count, columns);
            for (var across = 1; across <= cards; across++)
            {
                var cellWidth = ((width + CardInsets) / across - CardInsets) / columns;
                if (cellWidth < MinimumCellWidth) break;
                var cellHeight = (height / Rows(cards, across) - CardInsets) / rows;
                var fit = Math.Min(cellWidth, cellHeight);
                if (fit <= bestFit) continue;
                bestFit = fit;
                bestColumns = columns;
                // 成对结果只占一行。其余卡片尽量接近方形，空间不足时允许纵向滚动。
                cellSize = Math.Clamp(rows == 1 ? cellWidth : fit, MinimumCellWidth, MaximumCellWidth);
            }
        }
        return (bestColumns, Math.Floor(cellSize));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 0 || _columns == 0) return finalSize;
        var width = finalSize.Width / _columns;
        var height = finalSize.Height / Rows(Children.Count, _columns);
        for (var first = 0; first < Children.Count; first += _columns)
        {
            var count = Math.Min(_columns, Children.Count - first);
            var left = (finalSize.Width - count * width) / 2;
            for (var column = 0; column < count; column++)
                Children[first + column].Arrange(new Rect(left + column * width, first / _columns * height, width, height));
        }
        return finalSize;
    }

    private static int Rows(int count, int columns) => (count + columns - 1) / columns;
}
