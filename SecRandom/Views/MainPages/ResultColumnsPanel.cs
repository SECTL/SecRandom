using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;

namespace SecRandom.Views.MainPages;

/// <summary>One card per set. Narrow windows stack whole cells rather than clipping the last list.</summary>
public sealed class ResultColumnsPanel : Panel
{
    private bool _stack;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count == 0) return default;
        _stack = availableSize.Width < Children.Count * 128;
        var width = Math.Min(218, availableSize.Width / (_stack ? 1 : Children.Count));
        double height = 0;
        foreach (var child in Children)
        {
            if (child is ContentPresenter cell)
                cell.BorderThickness = child == Children[0] ? default
                    : _stack ? new Thickness(0, 1, 0, 0) : new Thickness(1, 0, 0, 0);
            child.Measure(new Size(width, double.PositiveInfinity));
            height = _stack ? height + child.DesiredSize.Height : Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(_stack ? width : width * Children.Count, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double position = 0;
        foreach (var child in Children)
        {
            var width = _stack ? finalSize.Width : finalSize.Width / Children.Count;
            var height = _stack ? child.DesiredSize.Height : finalSize.Height;
            child.Arrange(new Rect(_stack ? 0 : position, _stack ? position : 0, width, height));
            position += _stack ? height : width;
        }
        return finalSize;
    }
}
