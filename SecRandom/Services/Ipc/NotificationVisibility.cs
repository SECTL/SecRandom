using Avalonia.Controls;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums;
using SecRandom.Core.Models;
using SecRandom.Core.Models.SubConfigs;

namespace SecRandom.Services.Ipc;

// Observe only the three built-in notification surfaces, including previews and mirrors.
// The toolbar and the main window are independent of notification visibility.
internal static class NotificationVisibility
{
    internal const string EventName = "notification.visibility";

    internal static void Track(Window window)
    {
        if (IAppHost.TryGetService<AutomationEventBus>() is not { } bus) return;
        window.PropertyChanged += (_, change) =>
        {
            if (change.Property == Window.IsVisibleProperty)
                bus.SetNotificationVisible(window, window.IsVisible);
        };
        window.Closed += (_, _) => bus.SetNotificationVisible(window, false);
    }

    internal static bool UsesTopCapsule(MainConfigModel config)
    {
        var capsule = config.NotificationSettings.Capsule;
        if (config.SimpleModeEnabled || capsule.FollowSource ||
            NotificationWindowAnchorLayout.Resolve(capsule.WindowPosition).Item2 != NotificationWindowVerticalAnchor.Top)
            return false;

        bool Enabled(NotificationSettingsType type) =>
            config.GetOverrideNotificationSettings(type, OverridableNotificationSettingsType.Basic).Enabled &&
            config.GetOverrideNotificationSettings(type, OverridableNotificationSettingsType.Service).UsesCapsuleNotificationService;

        return Enabled(NotificationSettingsType.RollCall) || Enabled(NotificationSettingsType.QuickDraw);
    }
}
