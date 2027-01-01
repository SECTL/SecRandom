using Avalonia;
using SecRandom.Services.Notification;

namespace SecRandom.Core.Tests;

public class NotificationMonitorIdentifierTests
{
    private static readonly NotificationMonitor Primary = new("Laptop", new PixelRect(0, 0, 1920, 1080),
        new PixelRect(0, 0, 1920, 1040), 1, true);
    private static readonly NotificationMonitor Left = new("Projector", new PixelRect(-2560, 0, 2560, 1440),
        new PixelRect(-2560, 0, 2560, 1400), 1.5, false);

    [Fact]
    public void TargetsFollowSelectionOrderAndIgnoreOfflineScreensAndAliases()
    {
        var all = new[] { Primary, Left };
        var alias = NotificationMonitorIdentifier.Get(null, Left.Bounds);
        Assert.Collection(NotificationMonitor.Resolve(all, ["projector", "Laptop", alias], true),
            m => Assert.Same(Left, m), m => Assert.Same(Primary, m));
        Assert.Same(Left, Assert.Single(NotificationMonitor.Resolve(all, ["missing", alias], true)));
        Assert.Same(Primary, Assert.Single(NotificationMonitor.Resolve(all, [], true)));
        Assert.Same(Primary, Assert.Single(NotificationMonitor.Resolve(all, ["missing"], true)));
        Assert.Same(Primary, Assert.Single(NotificationMonitor.Resolve(all, ["projector", "Laptop"], false)));
        Assert.Null(Assert.Single(NotificationMonitor.Resolve([], [], true)));
    }

    [Fact]
    public void SameNameMonitorsAreIndividuallySelectableAndLegacyNameStillOpensOneWindow()
    {
        var right = Primary with { Name = "PROJECTOR" };
        var all = new[] { right, Left };
        Assert.NotEqual(right.Identifier(all), Left.Identifier(all));
        Assert.Collection(NotificationMonitor.Resolve(all, [Left.Identifier(all), right.Identifier(all)], true),
            m => Assert.Same(Left, m), m => Assert.Same(right, m));
        Assert.Same(right, Assert.Single(NotificationMonitor.Resolve(all, ["Projector"], true)));
    }

    [Fact]
    public void UsesDisplayNameWhenThePlatformProvidesOne()
    {
        var bounds = new PixelRect(1920, 0, 2560, 1440);

        Assert.Equal("Display 2", NotificationMonitorIdentifier.Get("Display 2", bounds));
        Assert.True(NotificationMonitorIdentifier.Matches("Display 2", bounds, "display 2"));
    }

    [Fact]
    public void UsesBoundsWhenThePlatformDoesNotProvideADisplayName()
    {
        var bounds = new PixelRect(-1920, 0, 1920, 1080);

        Assert.Equal("bounds:-1920:0:1920:1080", NotificationMonitorIdentifier.Get(null, bounds));
        Assert.True(NotificationMonitorIdentifier.Matches(null, bounds, "bounds:-1920:0:1920:1080"));
    }

    [Fact]
    public void FormatsMonitorLabelsLikeObs()
    {
        var label = NotificationMonitorIdentifier.GetLabel(
            "MNG007DA5-3",
            new PixelRect(0, 0, 2560, 1600),
            true,
            0,
            "{0}: {1}x{2} @ {3},{4}{5}",
            "（主显示器）");

        Assert.EndsWith(": 2560x1600 @ 0,0（主显示器）", label, StringComparison.Ordinal);
        Assert.DoesNotContain("Display 1", label, StringComparison.Ordinal);
    }

    [Fact]
    public void RetainsCompatibilityWithSavedBoundsIdentifier()
    {
        var bounds = new PixelRect(-1920, 0, 1920, 1080);

        Assert.True(NotificationMonitorIdentifier.Matches(
            "MNG007DA5-3",
            bounds,
            "bounds:-1920:0:1920:1080"));
    }
}
