using System.Text.Json;
using Avalonia;
using Avalonia.Media;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Services.Notification;

namespace SecRandom.Core.Tests;

public class CapsuleNotificationTests
{
    [Fact]
    public void OldChannelsAreUnchangedAndCapsuleSurvivesRoundTrip()
    {
        var settings = new NotificationSettingsConfig();
        Assert.False(settings.Default.UsesCapsuleNotificationService);
        Assert.True(settings.Default.UsesBuiltInNotificationService);
        settings.QuickDraw.NotificationServiceTargets = [NotificationChannelSettings.CapsuleTarget, NotificationChannelSettings.FullscreenTarget];
        settings.Capsule.Faces = ["👋🏽", "(✧∀✧)"];
        Assert.True(settings.Capsule.DoNotStealFocus);
        Assert.True(JsonSerializer.Deserialize<CapsuleNotificationSettings>("{}", ConfigServiceBase.JsonOptions)!.DoNotStealFocus);
        settings.Capsule.DoNotStealFocus = false;
        settings.Capsule.CountdownStyle = (int)NotificationCountdownStyle.Text;
        settings.Capsule.ShowCopy = false;
        settings.Capsule.EnabledMonitors = ["display"];
        var json = JsonSerializer.Serialize(settings, ConfigServiceBase.JsonOptions);
        var copy = JsonSerializer.Deserialize<NotificationSettingsConfig>(json, ConfigServiceBase.JsonOptions)!;
        Assert.True(copy.QuickDraw.UsesCapsuleNotificationService);
        Assert.True(copy.QuickDraw.UsesFullscreenNotificationService);
        Assert.False(copy.QuickDraw.UsesBuiltInNotificationService);
        Assert.True(copy.Capsule.FollowSource);
        Assert.False(copy.Capsule.DoNotStealFocus);
        Assert.Equal((int)NotificationCountdownStyle.Text, copy.Capsule.CountdownStyle);
        Assert.Equal((int)NotificationCountdownStyle.Edge, copy.Default.CountdownStyle);
        Assert.False(copy.Capsule.ShowCopy);
        Assert.Equal(settings.Capsule.Faces, copy.Capsule.Faces);
        Assert.Equal(settings.Capsule.EnabledMonitors, copy.Capsule.EnabledMonitors);
        Assert.Empty(copy.Default.EnabledMonitors);
    }

    [Fact]
    public void CapsuleOutlineColorsAreIndependentAndSurviveRoundTrip()
    {
        var settings = JsonSerializer.Deserialize<NotificationSettingsConfig>(
            """{"capsule":{"countdown_color_mode":99}}""", ConfigServiceBase.JsonOptions)!;
        var capsule = settings.Capsule;
        Assert.Equal((int)NotificationCountdownColorMode.Gradient, capsule.CountdownColorMode);
        Assert.Equal(NotificationCountdownPalette.DefaultStart, capsule.CountdownGradientStart);
        Assert.Equal(NotificationCountdownPalette.DefaultEnd, capsule.CountdownGradientEnd);
        capsule.CountdownColorMode = (int)NotificationCountdownColorMode.Solid;
        capsule.CountdownSolidColor = Color.FromArgb(10, 1, 2, 3);
        capsule.CountdownGradientStart = Colors.Gold;
        capsule.CountdownGradientEnd = Colors.Purple;
        var saved = JsonSerializer.Serialize(settings, ConfigServiceBase.JsonOptions);
        var copy = JsonSerializer.Deserialize<NotificationSettingsConfig>(saved, ConfigServiceBase.JsonOptions)!;
        Assert.Equal((int)NotificationCountdownColorMode.Solid, copy.Capsule.CountdownColorMode);
        Assert.Equal(Color.FromRgb(1, 2, 3), copy.Capsule.CountdownSolidColor);
        Assert.Equal(Colors.Gold, copy.Capsule.CountdownGradientStart);
        Assert.Equal(Colors.Purple, copy.Capsule.CountdownGradientEnd);
        Assert.Equal(NotificationCountdownPalette.DefaultStart, copy.Default.CountdownGradientStart);
        Assert.Equal((int)NotificationCountdownColorMode.Gradient, copy.Default.CountdownColorMode);
    }

    [Theory]
    [InlineData("{}", NotificationCountdownStyle.Edge)]
    [InlineData("""{"countdown_style":99}""", NotificationCountdownStyle.Edge)]
    [InlineData("""{"countdown_style":0}""", NotificationCountdownStyle.Text)]
    [InlineData("""{"countdown_style":1}""", NotificationCountdownStyle.Edge)]
    [InlineData("""{"countdown_style":2}""", NotificationCountdownStyle.Hidden)]
    public void CountdownDefaultsToOutlineAndRespectsSavedStyle(string json, NotificationCountdownStyle expected)
    {
        var settings = JsonSerializer.Deserialize<CapsuleNotificationSettings>(json, ConfigServiceBase.JsonOptions)!;
        Assert.Equal((int)expected, settings.CountdownStyle);
        var saved = JsonSerializer.Serialize(settings, ConfigServiceBase.JsonOptions);
        Assert.Equal(settings.CountdownStyle, JsonSerializer.Deserialize<CapsuleNotificationSettings>(saved, ConfigServiceBase.JsonOptions)!.CountdownStyle);
    }

    [Fact]
    public void MotionDefaultsToShuffleAndPreservesSavedNumbers()
    {
        static CapsuleNotificationSettings Read(string json) =>
            JsonSerializer.Deserialize<CapsuleNotificationSettings>(json, ConfigServiceBase.JsonOptions)!;

        Assert.Equal((int)CapsuleMotion.Shuffle, new NotificationSettingsConfig().Capsule.Motion);
        Assert.Equal((int)CapsuleMotion.Shuffle, Read("{}").Motion);
        Assert.Equal((int)CapsuleMotion.Shuffle, Read("""{"motion":99}""").Motion);
        CapsuleMotion[] saved = [CapsuleMotion.Jump, CapsuleMotion.Cheer, CapsuleMotion.Sway,
            CapsuleMotion.Wave, CapsuleMotion.Shuffle, CapsuleMotion.Still];
        for (var id = 0; id < saved.Length; id++)
        {
            var settings = Read($$"""{"motion":{{id}},"follow_source":false,"window_position":7}""");
            Assert.Equal(saved[id], (CapsuleMotion)settings.Motion);
            Assert.False(settings.FollowSource);
            Assert.Equal((int)NotificationWindowPosition.BottomLeft, settings.WindowPosition);
        }
    }

    [Fact]
    public void InvalidSettingsNeverLeaveAnEmptyPoolOrUnusablePosition()
    {
        var restored = JsonSerializer.Deserialize<CapsuleNotificationSettings>(
            """{"faces":["","\t"],"speed":0,"opacity":200,"enabled_monitors":null,"window_position":88}""",
            ConfigServiceBase.JsonOptions)!;
        Assert.Null(restored.Faces);
        Assert.NotEmpty(CapsuleFaces.Choose(restored, null));
        Assert.Equal(60, restored.Speed);
        Assert.Equal(100, restored.Opacity);
        Assert.Empty(restored.EnabledMonitors);
        Assert.True(NotificationWindowAnchorLayout.IsDefined(restored.WindowPosition));
    }

    [Fact]
    public void PresetsAreDistinctAndEachGroupAvoidsImmediateRepeats()
    {
        var settings = new CapsuleNotificationSettings { FaceMode = (int)CapsuleFaceMode.Group };
        Assert.Equal(96, CapsuleFaces.Defaults.Distinct().Count());
        Assert.All(CapsuleFaces.Defaults, f => Assert.True(CapsuleNotificationSettings.ValidFace(f), f));
        for (var group = 0; group < 8; group++)
        {
            settings.FaceGroup = group;
            var pool = CapsuleFaces.InGroup(settings, group);
            Assert.Equal(12, pool.Length);
            foreach (var last in pool)
            {
                var next = CapsuleFaces.Choose(settings, last);
                Assert.Contains(next, pool);
                Assert.NotEqual(last, next);
            }
        }
        settings.Faces = ["hello", "world"];
        settings.FaceGroup = 8;
        Assert.Equal("hello", CapsuleFaces.Choose(settings, "world"));
        settings.FaceMode = (int)CapsuleFaceMode.Fixed;
        settings.SelectedFace = "world";
        Assert.Equal("world", CapsuleFaces.Choose(settings, "world"));
        settings.FaceMode = (int)CapsuleFaceMode.Hidden;
        Assert.Empty(CapsuleFaces.Choose(settings, null));
    }

    [Fact]
    public void ClipboardPreservesPairsAndNeverIncludesDecoration()
    {
        var result = CapsuleResult.Create(["小张", "铅笔", "A\nB", "书签"], 2);
        Assert.Equal("小张 | 铅笔 | A B | 书签", result.Text);
        Assert.Equal("小林 | 小夏 | 小雨", CapsuleResult.Create(["小林", "小夏", "小雨"], 1).Text);
        Assert.Equal("小张\t铅笔" + Environment.NewLine + "A B\t书签", result.ClipboardText);
        Assert.Equal("1" + Environment.NewLine + "2", CapsuleResult.Create(["1", "2"], 1).ClipboardText);
        Assert.Equal(500, CapsuleResult.Create(Enumerable.Repeat("abc", 500), 1).ClipboardText.Split(Environment.NewLine).Length);
    }

    [Fact]
    public void ToolbarAnchorsFlipOnSecondScreenAndButtonCentersExactly()
    {
        var area = new PixelRect(-1920, -120, 1920, 1040);
        var size = new PixelSize(300, 80);
        var settings = new CapsuleNotificationSettings { HorizontalOffset = 90 };
        Assert.Equal(new PixelPoint(-1848, 170), CapsulePlacement.Position(area, size,
            new CapsuleAnchor(new PixelRect(-1920, 180, 60, 60), true), settings, 1.5));
        Assert.Equal(new PixelPoint(-372, 170), CapsulePlacement.Position(area, size,
            new CapsuleAnchor(new PixelRect(-60, 180, 60, 60), true), settings, 1.5));
        Assert.Equal(new PixelPoint(-1100, 160), CapsulePlacement.Position(area, size,
            new CapsuleAnchor(new PixelRect(-1000, 180, 100, 40), false), settings, 1.5));
        Assert.Equal(new PixelPoint(-300, 840), CapsulePlacement.Position(area, size,
            new CapsuleAnchor(new PixelRect(-10, 898, 10, 10), false), settings, 1.5));
    }

    [Fact]
    public void FixedAndMissingOriginsUseConfiguredMirrorsAndGrid()
    {
        var bounds = new PixelRect(0, 0, 1920, 1080);
        var primary = new NotificationMonitor("main", bounds, bounds, 1, true);
        var other = new PixelRect(-1000, 0, 1000, 800);
        var secondary = new NotificationMonitor("second", other, other, 1.5, false);
        var settings = new CapsuleNotificationSettings { EnabledMonitors = ["main", "second"] };
        CapsuleAnchor? origin = new CapsuleAnchor(new PixelRect(-500, 100, 100, 36), false);
        Assert.Same(secondary, Assert.Single(CapsulePlacement.Screens([primary, secondary], settings, true, ref origin)));
        settings.FollowSource = false;
        Assert.Equal(2, CapsulePlacement.Screens([primary, secondary], settings, true, ref origin).Length);
        Assert.Null(origin);
        Assert.Single(CapsulePlacement.Screens([primary, secondary], settings, false, ref origin));
        var positions = new HashSet<PixelPoint>();
        foreach (var position in NotificationWindowAnchorLayout.GridOrder)
        {
            settings.WindowPosition = (int)position;
            positions.Add(CapsulePlacement.Position(bounds, new PixelSize(240, 70), null, settings, 1));
        }
        Assert.Equal(9, positions.Count);
    }
}
