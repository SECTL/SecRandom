using System;
using Avalonia;
using Avalonia.Controls;
using SecRandom.Controls;
using LR = SecRandom.Langs.SettingsPages.More.Resources;

namespace SecRandom.Views.SettingsPages.More;

public partial class DrawControlRow : Grid
{
    public static readonly StyledProperty<bool> IsCheckedProperty =
        AvaloniaProperty.Register<DrawControlRow, bool>(nameof(IsChecked));

    public bool IsChecked
    {
        get => GetValue(IsCheckedProperty);
        set => SetValue(IsCheckedProperty, value);
    }

    public string? Title { get => Label.Text; set => Label.Text = value; }
    public string? Glyph { get => Icon.Glyph; set => Icon.Glyph = value; }
    internal event Action<int, int>? Moved;
    private int _position;

    public DrawControlRow()
    {
        InitializeComponent();
        var handle = new ReorderDragHandle(LR.C_DragControl);
        handle.Moved += (from, to) => Moved?.Invoke(from, to);
        Children.Add(handle);
        MoveUp.Click += (_, _) => Moved?.Invoke(_position, _position - 1);
        MoveDown.Click += (_, _) => Moved?.Invoke(_position, _position + 1);
    }

    internal void UpdatePosition(int position, int count)
    {
        _position = position;
        MoveUp.IsEnabled = position > 0;
        MoveDown.IsEnabled = position < count - 1;
    }
}
