using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SecRandom.Core.Models.SubConfigs;

namespace SecRandom.Core.Controls;

/// <summary>
///     位置下拉框提供九宫格固定位置和可选的跟随模式。
///     跟随时保留 <see cref="SelectedValue" />，供没有触发位置的通知使用。
/// </summary>
/// <remarks>
///     <para>
///         收起的部分看起来就是一个下拉框：左边是 <see cref="Labels" /> 里与当前值同序的文本，
///         右边是下拉箭头，点击（或键盘回车/空格）由 <see cref="Button" /> 自己的 Flyout 展开。
///         展开后点中一格即写回 <see cref="SelectedValue" /> 并收起弹层；用方向键浏览九宫格时弹层保持展开，
///         所以“看位置”和“选位置”两步不会被键盘打断。
///     </para>
///     <para>
///         控件只负责把值、文案、九宫格串起来，格子外观与位置语义分别在
///         <c>Controls/AnchorGridPicker.axaml</c> 和 <see cref="NotificationWindowAnchorLayout" /> 里，
///         下拉框自身的外观在 <c>Controls/AnchorGridDropDown.axaml</c> 里。
///     </para>
/// </remarks>
public sealed class AnchorGridDropDown : Button
{
    /// <summary>当前选中的持久化位置值（九宫格外的值会被收敛成中心）。</summary>
    public static readonly StyledProperty<int> SelectedValueProperty =
        AvaloniaProperty.Register<AnchorGridDropDown, int>(
            nameof(SelectedValue),
            (int)NotificationWindowPosition.Center,
            defaultBindingMode: BindingMode.TwoWay);

    /// <summary>
    ///     九格各自的文本，顺序与 <see cref="NotificationWindowAnchorLayout.GridOrder" /> 一致：
    ///     收起状态显示当前值对应的那一条，九宫格里的每一格拿它当提示与无障碍名称。
    /// </summary>
    public static readonly StyledProperty<IReadOnlyList<string>?> LabelsProperty =
        AvaloniaProperty.Register<AnchorGridDropDown, IReadOnlyList<string>?>(nameof(Labels));

    /// <summary>提供文案时，在九宫格上方增加跟随选项。其他位置选择器仍然只有九格。</summary>
    public static readonly StyledProperty<string?> FollowLabelProperty =
        AvaloniaProperty.Register<AnchorGridDropDown, string?>(nameof(FollowLabel));

    public static readonly StyledProperty<bool> FollowSourceProperty =
        AvaloniaProperty.Register<AnchorGridDropDown, bool>(nameof(FollowSource), defaultBindingMode: BindingMode.TwoWay);

    private readonly Button _follow = new()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Center
    };

    private readonly TextBlock _valueText = new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private readonly AnchorGridPicker _picker = new();
    private readonly Flyout _flyout;

    static AnchorGridDropDown()
    {
        SelectedValueProperty.Changed.AddClassHandler<AnchorGridDropDown>(
            static (dropdown, _) => dropdown.SyncSelection());
        LabelsProperty.Changed.AddClassHandler<AnchorGridDropDown>(
            static (dropdown, _) => dropdown.SyncSelection());
        FollowLabelProperty.Changed.AddClassHandler<AnchorGridDropDown>(
            static (dropdown, _) => dropdown.SyncSelection());
        FollowSourceProperty.Changed.AddClassHandler<AnchorGridDropDown>(
            static (dropdown, _) => dropdown.SyncSelection());
    }

    public AnchorGridDropDown()
    {
        Content = _valueText;
        _picker.SelectionCommitted += OnPickerSelectionCommitted;

        _flyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Content = new Border
            {
                Padding = new Thickness(12),
                Child = new StackPanel { Spacing = 8, Children = { _follow, _picker } }
            }
        };
        _follow.Click += (_, _) =>
        {
            // 没有触发控件时，还需要上次选定的固定位置。
            SetCurrentValue(FollowSourceProperty, true);
            _flyout.Hide();
        };
        _follow.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Down) return;
            _picker.FocusSelectedCell();
            e.Handled = true;
        };
        _picker.AddHandler(KeyDownEvent, OnGridKeyDown, RoutingStrategies.Tunnel);
        _flyout.Opened += (_, _) =>
        {
            // 放弃方向键浏览后再次打开时，从实际保存的位置开始。
            SyncSelection();
            Dispatcher.UIThread.Post(() =>
            {
                if (!_flyout.IsOpen) return;
                if (_follow.IsVisible && FollowSource) _follow.Focus();
                else _picker.FocusSelectedCell();
            }, DispatcherPriority.Input);
        };
        Flyout = _flyout;

        SyncSelection();
    }

    public int SelectedValue
    {
        get => GetValue(SelectedValueProperty);
        set => SetValue(SelectedValueProperty, value);
    }

    public IReadOnlyList<string>? Labels
    {
        get => GetValue(LabelsProperty);
        set => SetValue(LabelsProperty, value);
    }

    public string? FollowLabel
    {
        get => GetValue(FollowLabelProperty);
        set => SetValue(FollowLabelProperty, value);
    }

    public bool FollowSource
    {
        get => GetValue(FollowSourceProperty);
        set => SetValue(FollowSourceProperty, value);
    }

    private void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_follow.IsVisible || e.Key != Key.Up || e.Source is not Button cell) return;
        var index = _picker.Children.IndexOf(cell);
        if (index < 0 || index >= _picker.Columns) return;
        _follow.Focus();
        e.Handled = true;
    }

    private string LabelFor(NotificationWindowPosition value)
    {
        var labels = Labels;
        var index = NotificationWindowAnchorLayout.ToCellIndex((int)value);
        return labels is not null && index < labels.Count ? labels[index] : string.Empty;
    }

    /// <summary>把值归一化后同时落到收起文案、无障碍名称和九宫格的选中格上。</summary>
    private void SyncSelection()
    {
        var value = NotificationWindowAnchorLayout.Normalize(SelectedValue);
        _follow.IsVisible = !string.IsNullOrWhiteSpace(FollowLabel);
        _follow.Content = FollowLabel;
        var following = _follow.IsVisible && FollowSource;
        _follow.Classes.Set("accent", following);
        _picker.ShowSelection = !following;
        _picker.Labels = Labels;
        var label = following ? FollowLabel! : LabelFor(value);
        if (_valueText.Text != label)
            _valueText.Text = label;
        AutomationProperties.SetName(this, label);
        if (_picker.SelectedValue != (int)value)
            _picker.SelectedValue = (int)value;
    }

    private void OnPickerSelectionCommitted(object? sender, EventArgs e)
    {
        SetCurrentValue(SelectedValueProperty, _picker.SelectedValue);
        if (_follow.IsVisible) SetCurrentValue(FollowSourceProperty, false);
        _flyout.Hide();
    }
}