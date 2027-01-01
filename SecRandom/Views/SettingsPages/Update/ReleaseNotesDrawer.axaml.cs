using Avalonia.Controls;
using Avalonia.Interactivity;
using SecRandom.Services.Updates;

namespace SecRandom.Views.SettingsPages.Update;

public partial class ReleaseNotesDrawer : UserControl
{
    internal ReleaseNotesDrawer(UpdateCenterService updateCenter)
    {
        DataContext = updateCenter;
        InitializeComponent();
    }

    private void CloseReleaseNotes(object? sender, RoutedEventArgs e) => SettingsView.Current?.CloseDrawer();
}
