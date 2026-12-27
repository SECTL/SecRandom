using System;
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

    private void DrawLayout_OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        // Leave room for the result even when the keyboard or landscape navigation reduces the height.
        var grid = (Grid)sender!;
        var controls = this.FindControl<ScrollViewer>("DrawControls")!;
        bool beside = e.NewSize.Width >= 520 && e.NewSize.Height < 420;
        controls.MaxHeight = beside ? 320 : Math.Clamp(e.NewSize.Height - 120, 80, 320);
        if (beside == (Grid.GetColumn(controls) == 1)) return;

        grid.RowDefinitions = new RowDefinitions(beside ? "*" : "*,Auto");
        grid.ColumnDefinitions = new ColumnDefinitions(beside ? "*,300" : "*");
        Grid.SetRow(controls, beside ? 0 : 1);
        Grid.SetColumn(controls, beside ? 1 : 0);
    }

    private void ShowRollCallRemaining_OnClick(object? sender, RoutedEventArgs e)
    {
        RollCallViewModel.RefreshRemainingList();
        _ = IAppHost.GetService<RemainingListViewService>().ShowAsync(
            RollCallResources.C_RemainingListTitle, RollCallViewModel.RemainingItems, RollCallResources.M_NoRemainingStudents);
    }

    private void OpenRollCallListSettings_OnClick(object? sender, RoutedEventArgs e) =>
        App.ShowSettingsWindow("settings.listManagement.rollCallList");
}
