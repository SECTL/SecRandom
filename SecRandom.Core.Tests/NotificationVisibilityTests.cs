using System.Text.Json;
using SecRandom.Core.Models;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Services.Ipc;

namespace SecRandom.Core.Tests;

public class NotificationVisibilityTests
{
    [Fact]
    public void SubscribersReceiveOnlyAggregateVisibilityIncludingInitialState()
    {
        var bus = new AutomationEventBus();
        object first = new(), mirror = new();
        List<AutomationEvent> received = [];
        bus.SetNotificationVisible(first, true);
        bus.Subscribe(received.Add, true);
        bus.SetNotificationVisible(first, true);
        bus.SetNotificationVisible(mirror, true);
        bus.SetNotificationVisible(first, false);
        Assert.True(bus.NotificationVisible);
        bus.SetNotificationVisible(mirror, false);
        bus.SetNotificationVisible(mirror, false);
        Assert.False(bus.NotificationVisible);
        Assert.Equal(new[] { "{\"visible\":true}", "{\"visible\":false}" }, received.Select(e => JsonSerializer.Serialize(e.Data)));
        Assert.All(received, e => Assert.Equal("notification.visibility", e.Name));
        Assert.True(received[0].Seq < received[1].Seq);
    }

    [Fact]
    public void TopCapsuleUsesEffectiveEnabledChannelsAndFixedTopPositions()
    {
        var config = new MainConfigModel();
        var settings = config.NotificationSettings;
        settings.Default.NotificationServiceTargets = [NotificationChannelSettings.CapsuleTarget];
        settings.RollCall.OverrideServiceSettings = false;
        settings.QuickDraw.Enabled = false;
        settings.RollCall.Enabled = true;
        settings.Capsule.FollowSource = true;
        Assert.False(NotificationVisibility.UsesTopCapsule(config));
        settings.Capsule.FollowSource = false;
        Assert.True(NotificationVisibility.UsesTopCapsule(config));
        settings.RollCall.Enabled = false;
        Assert.False(NotificationVisibility.UsesTopCapsule(config));
        settings.QuickDraw.OverrideServiceSettings = true;
        settings.QuickDraw.Enabled = true;
        settings.QuickDraw.NotificationServiceTargets = [NotificationChannelSettings.CapsuleTarget];
        settings.Capsule.WindowPosition = (int)NotificationWindowPosition.TopLeft;
        Assert.True(NotificationVisibility.UsesTopCapsule(config));
        settings.Capsule.WindowPosition = (int)NotificationWindowPosition.Bottom;
        Assert.False(NotificationVisibility.UsesTopCapsule(config));
    }
}
