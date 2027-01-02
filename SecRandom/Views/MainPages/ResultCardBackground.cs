using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace SecRandom.Views.MainPages;

/// <summary>只模糊图片层，透出原有卡片底色，让文字沿用当前窗口的配色。</summary>
internal sealed class ResultCardBackground : Border
{
    public static readonly StyledProperty<IImageBrushSource?> SourceProperty =
        AvaloniaProperty.Register<ResultCardBackground, IImageBrushSource?>(nameof(Source));

    public IImageBrushSource? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }

    public ResultCardBackground()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        CornerRadius = new CornerRadius(7);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != SourceProperty) return;

        // 画刷不参与卡片测量，向外多画一圈，防止模糊后边缘变淡。
        const double radius = 5;
        Child = Source is { } image ? new Border
        {
            Margin = new Thickness(-radius * 2),
            Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill },
            Effect = new BlurEffect { Radius = radius },
            Opacity = 0.32
        } : null;
    }
}
