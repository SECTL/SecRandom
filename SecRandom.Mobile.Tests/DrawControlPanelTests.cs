using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Views.MainPages;

namespace SecRandom.Mobile.Tests;

public sealed class DrawControlPanelTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(99)]
    public void LegacyPanelConfigUsesActionsFirstAndKeepsUserPreferences(int layout)
    {
        var options = ConfigServiceBase.JsonOptions;
        var settings = JsonSerializer.Deserialize<MoreSettingsConfig>($$"""
            { "draw_panel_layout": {{layout}}, "custom_draw_panel_order": [0, 5, 7],
              "roll_call_quantity_control": false, "roll_call_control_panel_position": 1 }
            """, options)!;
        Assert.Equal(DrawPanelLayout.ActionsFirst, settings.DrawPanelLayout);
        Assert.False(settings.RollCallQuantityControl);
        Assert.Equal(SecRandom.Core.Enums.Configs.RollCallControlPanelPosition.Left, settings.RollCallControlPanelPosition);
        Assert.Equal(new[] { DrawPanelItem.List, DrawPanelItem.Start, DrawPanelItem.Reset }, settings.CustomDrawPanelOrder);
        settings.DrawPanelLayout = DrawPanelLayout.Custom;
        var saved = JsonSerializer.Serialize(settings, options);
        using var document = JsonDocument.Parse(saved);
        Assert.Equal(2, document.RootElement.GetProperty("draw_panel_layout").GetInt32());
        var loaded = JsonSerializer.Deserialize<MoreSettingsConfig>(saved, options)!;
        Assert.Equal(DrawPanelLayout.Custom, loaded.DrawPanelLayout);
        Assert.Equal(settings.CustomDrawPanelOrder, loaded.CustomDrawPanelOrder);
    }

    [AvaloniaFact]
    public void SwitchingLayoutKeepsSelectionAndRestoresCustomOrder()
    {
        var reset = new Button();
        var start = new Button();
        var roster = new ComboBox { ItemsSource = new[] { "A", "B" }, SelectedIndex = 1 };
        var filter = new ComboBox();
        var numberRange = new StackPanel { IsVisible = false };
        var remaining = new Button();
        var summary = new TextBlock();
        DrawControlPanel.SetSlot(reset, DrawPanelItem.Reset);
        DrawControlPanel.SetSlot(start, DrawPanelItem.Start);
        DrawControlPanel.SetSlot(roster, DrawPanelItem.List);
        DrawControlPanel.SetSlot(filter, DrawPanelItem.Range);
        DrawControlPanel.SetSlot(numberRange, DrawPanelItem.Range);
        DrawControlPanel.SetSlot(remaining, DrawPanelItem.Remaining);
        DrawControlPanel.SetSlot(summary, DrawPanelItem.Summary);
        Control[] original = [roster, filter, numberRange, start, remaining, reset, summary];
        var panel = new DrawControlPanel();
        foreach (var control in original) panel.Children.Add(control);
        var window = new Window { Content = panel };
        try
        {
            window.Show();
            Control[] defaults = [reset, start, roster, filter, numberRange, remaining, summary];
            Control[] custom = [remaining, roster, reset, start, filter, numberRange, summary];
            Assert.Equal(defaults, panel.Children.ToArray());
            panel.PanelLayout = DrawPanelLayout.Custom;
            Assert.Equal(defaults, panel.Children.ToArray());
            panel.CustomOrder = [DrawPanelItem.Remaining, DrawPanelItem.List, DrawPanelItem.Remaining, (DrawPanelItem)99];
            Assert.Equal(custom, panel.Children.ToArray());
            panel.PanelLayout = DrawPanelLayout.ActionsFirst;
            Assert.Equal(defaults, panel.Children.ToArray());
            panel.PanelLayout = DrawPanelLayout.Custom;
            Assert.Equal(custom, panel.Children.ToArray());
            Assert.Equal(1, roster.SelectedIndex);
        }
        finally
        {
            window.Close();
        }
    }
}
