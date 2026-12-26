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
    public void LegacyPanelConfigUsesListsFirstAndKeepsUserPreferences(int layout)
    {
        var options = ConfigServiceBase.JsonOptions;
        var settings = JsonSerializer.Deserialize<MoreSettingsConfig>($$"""
            { "draw_panel_layout": {{layout}}, "roll_call_quantity_control": false, "roll_call_control_panel_position": 1 }
            """, options)!;
        Assert.Equal(DrawPanelLayout.RosterFirst, settings.DrawPanelLayout);
        Assert.False(settings.RollCallQuantityControl);
        Assert.Equal(SecRandom.Core.Enums.Configs.RollCallControlPanelPosition.Left, settings.RollCallControlPanelPosition);
        settings.CustomDrawPanelOrder = [DrawPanelItem.Reset, DrawPanelItem.Gender];
        settings.DrawPanelLayout = DrawPanelLayout.Custom;
        var loaded = JsonSerializer.Deserialize<MoreSettingsConfig>(JsonSerializer.Serialize(settings, options), options)!;
        Assert.Equal(DrawPanelLayout.Custom, loaded.DrawPanelLayout);
        Assert.Equal(settings.CustomDrawPanelOrder, loaded.CustomDrawPanelOrder);
    }

    [AvaloniaFact]
    public void SwitchingLayoutKeepsSelectionAndRestoresOriginalOrder()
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
        Control[] original = [reset, start, roster, filter, numberRange, remaining, summary];
        var panel = new DrawControlPanel();
        foreach (var control in original) panel.Children.Add(control);
        var window = new Window { Content = panel };
        try
        {
            window.Show();
            Control[] defaults = [roster, filter, numberRange, start, remaining, reset, summary];
            Assert.Equal(defaults, panel.Children.ToArray());
            panel.CustomOrder = [DrawPanelItem.Reset, DrawPanelItem.Start, DrawPanelItem.Reset, (DrawPanelItem)99];
            panel.PanelLayout = DrawPanelLayout.Custom;
            Assert.Equal(original, panel.Children.ToArray());
            panel.PanelLayout = DrawPanelLayout.RosterFirst;
            Assert.Equal(defaults, panel.Children.ToArray());
            panel.PanelLayout = DrawPanelLayout.Custom;
            Assert.Equal(original, panel.Children.ToArray());
            Assert.Equal(1, roster.SelectedIndex);
        }
        finally
        {
            window.Close();
        }
    }
}
