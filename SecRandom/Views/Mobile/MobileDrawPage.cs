using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using SecRandom.Core.Abstraction;
using SecRandom.Services.ViewEngine;
using SecRandom.ViewModels.MainPages;
using RollCallResources = SecRandom.Langs.MainPages.RollCall.Resources;

namespace SecRandom.Views.Mobile;

/// <summary>Mobile shell over the same list selection and draw session as desktop.</summary>
public sealed partial class MobileDrawPage : UserControl
{
    public MobileDrawPage(RollCallPageViewModel rollCallViewModel)
    {
        RollCallViewModel = rollCallViewModel;
        DataContext = this;
        AvaloniaXamlLoader.Load(this);
    }

    public RollCallPageViewModel RollCallViewModel { get; }

    private void ShowRollCallRemaining_OnClick(object? sender, RoutedEventArgs e)
    {
        RollCallViewModel.RefreshRemainingList();
        _ = IAppHost.GetService<RemainingListViewService>().ShowAsync(
            RollCallResources.C_RemainingListTitle, RollCallViewModel.RemainingItems, RollCallResources.M_NoRemainingStudents);
    }

    private void OpenRollCallListSettings_OnClick(object? sender, RoutedEventArgs e) =>
        App.ShowSettingsWindow("settings.listManagement.rollCallList");
}
