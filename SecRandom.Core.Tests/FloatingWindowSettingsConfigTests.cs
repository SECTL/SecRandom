using System.Text.Json;
using Avalonia;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Models;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Views;

namespace SecRandom.Core.Tests;

public class FloatingWindowSettingsConfigTests
{
    [Theory]
    [InlineData("{}", false)]
    [InlineData("""{"float_position":{"x":100,"y":100}}""", false)]
    [InlineData("""{"float_position":{"x":0,"y":0}}""", true)]
    [InlineData("""{"float_position":{"x":-1920,"y":100}}""", true)]
    [InlineData("""{"float_position":{"x":100,"y":350}}""", true)]
    public void StartupRecognizesMissingAndLegacyDefaultPositions(string json, bool saved)
    {
        var config = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions)!;
        Assert.Equal(saved, config.FloatPosition.HasSavedPosition());
    }

    [Theory]
    [InlineData(0, 0, 1920, 1040, 68, 128, 1852, 456)]
    [InlineData(-2560, -200, 2560, 1440, 102, 192, -102, 424)]
    [InlineData(48, 40, 1232, 760, 75, 131, 1205, 355)]
    [InlineData(10, 30, 320, 240, 400, 300, 10, 30)]
    public void DefaultPositionCentersOnRightOfPrimaryWorkingArea(
        int x, int y, int width, int height, int windowWidth, int windowHeight, int expectedX, int expectedY)
    {
        var area = new PixelRect(x, y, width, height);
        Assert.Equal(new PixelPoint(expectedX, expectedY),
            FloatingWindow.DefaultStartupPosition(area, windowWidth, windowHeight));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(-1, 0)]
    [InlineData(99, 0)]
    public void FloatingWindowThemeDefaultsToAppAndRoundTrips(int theme, int expected)
    {
        var config = JsonSerializer.Deserialize<MainConfigModel>("{}", ConfigServiceBase.JsonOptions)!;
        Assert.Equal(0, config.FloatingWindowSettings.FloatingWindowTheme);
        config.FloatingWindowSettings.FloatingWindowTheme = theme;

        var json = JsonSerializer.Serialize(config, ConfigServiceBase.JsonOptions);
        var restored = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions)!;
        Assert.Equal(expected, restored.FloatingWindowSettings.FloatingWindowTheme);
    }

    [Fact]
    public void FloatingWindowThemeCatalogUsesTheLocalizedSelectorAndItsRange()
    {
        var field = ControlSettingsCatalog.Describe(new MainConfigModel(), "en-US")
            .SelectMany(category => category.Fields)
            .Single(item => item.Path == "floating_window.floating_window_theme");
        Assert.Equal("Floating window theme", field.Label);
        Assert.False(string.IsNullOrWhiteSpace(field.Description));
        Assert.Equal(0d, field.Min);
        Assert.Equal(2d, field.Max);
    }

    [Fact]
    public void MainConfig_FloatingWindowButtonSelectionsRoundTripThroughJson()
    {
        MainConfigModel config = new();
        config.FloatingWindowSettings.ShowRollCallButton = false;
        config.FloatingWindowSettings.ShowQuickDrawButton = false;

        string json = JsonSerializer.Serialize(config, ConfigServiceBase.JsonOptions);
        MainConfigModel? restored = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(restored);
        Assert.False(restored.FloatingWindowSettings.ShowRollCallButton);
        Assert.False(restored.FloatingWindowSettings.ShowQuickDrawButton);
    }

    [Fact]
    public void MainConfig_PluginButtonSelectionsRoundTripThroughJson()
    {
        MainConfigModel config = new();
        config.FloatingWindowSettings.VisiblePluginButtonIds.Add("plugin.a.button");
        config.FloatingWindowSettings.VisiblePluginButtonIds.Add("plugin.b.button");

        string json = JsonSerializer.Serialize(config, ConfigServiceBase.JsonOptions);
        MainConfigModel? restored = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(restored);
        Assert.Equal(2, restored.FloatingWindowSettings.VisiblePluginButtonIds.Count);
        Assert.Contains("plugin.a.button", restored.FloatingWindowSettings.VisiblePluginButtonIds);
        Assert.Contains("plugin.b.button", restored.FloatingWindowSettings.VisiblePluginButtonIds);
    }

    [Fact]
    public void MainConfig_DoNotStealFocusDefaultsOnAndRoundTrips()
    {
        MainConfigModel config = new();
        Assert.True(config.FloatingWindowSettings.DoNotStealFocus);

        config.FloatingWindowSettings.DoNotStealFocus = false;

        string json = JsonSerializer.Serialize(config, ConfigServiceBase.JsonOptions);
        MainConfigModel? restored = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(restored);
        Assert.False(restored.FloatingWindowSettings.DoNotStealFocus);
    }

    [Fact]
    public void MainConfig_ShowOnBothSidesDefaultsOffAndSecondaryAnchorRoundTrips()
    {
        MainConfigModel config = new();
        Assert.False(config.FloatingWindowSettings.ShowOnBothSides);
        Assert.Null(config.FloatingWindowSettings.SecondaryAnchorCenterY);

        config.FloatingWindowSettings.ShowOnBothSides = true;
        config.FloatingWindowSettings.SecondaryAnchorCenterY = 420;

        string json = JsonSerializer.Serialize(config, ConfigServiceBase.JsonOptions);
        MainConfigModel? restored = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(restored);
        Assert.True(restored.FloatingWindowSettings.ShowOnBothSides);
        Assert.Equal(420, restored.FloatingWindowSettings.SecondaryAnchorCenterY);
    }

    [Fact]
    public void MainConfig_SyncBothSidesAnchorDefaultsOnAndRoundTrips()
    {
        MainConfigModel config = new();
        Assert.True(config.FloatingWindowSettings.SyncBothSidesAnchor);

        config.FloatingWindowSettings.SyncBothSidesAnchor = false;

        string json = JsonSerializer.Serialize(config, ConfigServiceBase.JsonOptions);
        MainConfigModel? restored = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(restored);
        Assert.False(restored.FloatingWindowSettings.SyncBothSidesAnchor);
    }

    [Fact]
    public void MainConfig_QuickDrawLongPressDefaultsOnAndRoundTrips()
    {
        MainConfigModel config = new();
        Assert.True(config.FloatingWindowSettings.EnableQuickDrawLongPress);
        Assert.Equal(800, config.FloatingWindowSettings.LongPressDuration);

        config.FloatingWindowSettings.EnableQuickDrawLongPress = false;
        config.FloatingWindowSettings.LongPressDuration = 800;

        string json = JsonSerializer.Serialize(config, ConfigServiceBase.JsonOptions);
        MainConfigModel? restored = JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions);

        Assert.NotNull(restored);
        Assert.False(restored.FloatingWindowSettings.EnableQuickDrawLongPress);
        Assert.Equal(800, restored.FloatingWindowSettings.LongPressDuration);
    }
}
