using Avalonia.Controls;
using Avalonia.Interactivity;
using SecRandom.Core.Controls;

namespace SecRandom.Views.SettingsPages.Notification;

public partial class NotificationChannelSettingsContent : UserControl
{
    public NotificationChannelSettingsContent()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (DataContext is NotificationChannelSettingsPageBase page)
            page.AttachNotificationServiceSelector(NotificationServiceTargets);
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (DataContext is NotificationChannelSettingsPageBase page)
            page.DetachNotificationServiceSelector(NotificationServiceTargets);
    }

    private void TestNotification_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is NotificationChannelSettingsPageBase page)
            page.HandleTestNotificationAsync(sender, e);
    }
}
