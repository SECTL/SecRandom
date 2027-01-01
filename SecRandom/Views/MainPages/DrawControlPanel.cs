using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using SecRandom.Core.Models.SubConfigs;

namespace SecRandom.Views.MainPages;

/// <summary>移动原有控件，保留选择、引导锚点和从上到下的键盘导航顺序。</summary>
public sealed class DrawControlPanel : StackPanel
{
    private static readonly DrawPanelItem[] ActionsFirstOrder =
    [
        DrawPanelItem.Reset, DrawPanelItem.Quantity, DrawPanelItem.Start,
        DrawPanelItem.List, DrawPanelItem.Range, DrawPanelItem.Gender, DrawPanelItem.Tag, DrawPanelItem.HistoryGroup,
        DrawPanelItem.Remaining, DrawPanelItem.Summary
    ];

    public static readonly AttachedProperty<DrawPanelItem> SlotProperty =
        AvaloniaProperty.RegisterAttached<DrawControlPanel, Control, DrawPanelItem>("Slot");

    public static DrawPanelItem GetSlot(Control control) => control.GetValue(SlotProperty);
    public static void SetSlot(Control control, DrawPanelItem value) => control.SetValue(SlotProperty, value);

    public static readonly StyledProperty<DrawPanelLayout> PanelLayoutProperty =
        AvaloniaProperty.Register<DrawControlPanel, DrawPanelLayout>(nameof(PanelLayout), DrawPanelLayout.ActionsFirst);

    public static readonly StyledProperty<DrawPanelItem[]?> CustomOrderProperty =
        AvaloniaProperty.Register<DrawControlPanel, DrawPanelItem[]?>(nameof(CustomOrder));

    public DrawPanelItem[]? CustomOrder
    {
        get => GetValue(CustomOrderProperty);
        set => SetValue(CustomOrderProperty, value);
    }

    public DrawPanelLayout PanelLayout
    {
        get => GetValue(PanelLayoutProperty);
        set => SetValue(PanelLayoutProperty, value);
    }

    protected override void OnInitialized()
    {
        base.OnInitialized();
        ApplyOrder(this, PanelLayout, CustomOrder);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (IsInitialized && (change.Property == PanelLayoutProperty || change.Property == CustomOrderProperty))
            ApplyOrder(this, PanelLayout, CustomOrder);
    }

    internal static void ApplyOrder(Panel panel, DrawPanelLayout layout, DrawPanelItem[]? customOrder)
    {
        // 未保存或后来新增的项目按默认顺序补在末尾；同一位置的数字范围和筛选框保持相对顺序。
        var order = layout == DrawPanelLayout.Custom && customOrder is { Length: > 0 }
            ? customOrder.Union(ActionsFirstOrder).ToArray()
            : ActionsFirstOrder;
        var children = panel.Children;
        var ordered = children.OrderBy(child => Array.IndexOf(order, GetSlot(child))).ToArray();
        for (var index = 0; index < ordered.Length; index++)
            if (children[index] != ordered[index])
                children.Move(children.IndexOf(ordered[index]), index);
    }
}
