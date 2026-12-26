using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Attributes;
using SecRandom.Core.Enums;
using SecRandom.Core.Icons;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Services.Updates;
using SecRandom.Shared.Updates;
using SecRandom.ViewModels;

namespace SecRandom.Views.SettingsPages.Update;

[PageInfo("settings.update", FluentIcons.ArrowSyncFilled, location: PageLocation.Bottom)]
public partial class UpdateSettingsPage : UserControl
{
    public UpdateSettingsPage()
    {
        Settings = ViewModel.Config.UpdateSettings;
        DataContext = this;
        InitializeComponent();
        Settings.PropertyChanged += SettingsOnPropertyChanged;
#if DEBUG
        // 检查更新前用仓库里的日志预览，检查后保留发布清单返回的内容。
        if (UpdateCenter.Phase == UpdateOperationPhase.Idle && !UpdateCenter.HasReleaseNotes &&
            typeof(UpdateSettingsPage).Assembly.GetManifestResourceStream("SecRandom.DebugReleaseNotes.md") is { } notes)
        {
            using var reader = new System.IO.StreamReader(notes);
            UpdateCenter.DebugSetReleaseNotes(reader.ReadToEnd());
        }
#endif
    }

    public ViewModelBase ViewModel { get; } = IAppHost.GetService<ViewModelBase>();
    public UpdateSettingsConfig Settings { get; }
    public bool IsAutomaticUpdateAvailable => IAppHost.TryGetService<FeatureRuntimeSnapshot>()
        ?.IsEnabled(StartupFeatureCatalog.AutomaticUpdates) != false;
    public UpdateCenterService UpdateCenter { get; } = IAppHost.GetService<UpdateCenterService>();

    public int SelectedChannelIndex
    {
        get => (int)Settings.UpdateChannel;
        set => Settings.UpdateChannel = Enum.IsDefined((UpdateChannel)value) ? (UpdateChannel)value : UpdateChannel.Release;
    }

    public int SelectedSourceIndex
    {
        get => (int)Settings.UpdateSource;
        set => Settings.UpdateSource = Enum.IsDefined((UpdateSource)value) ? (UpdateSource)value : UpdateSource.Auto;
    }

    private MainConfigHandler ConfigHandler { get; } = IAppHost.GetService<MainConfigHandler>();

    private async void CheckForUpdates(object? sender, RoutedEventArgs e)
    {
        if (UpdateCenter.CanDownloadAndInstall)
            await UpdateCenter.DownloadAndInstallAsync();
        else
            await UpdateCenter.CheckAsync();
    }

    private async void InstallUpdate(object? sender, RoutedEventArgs e)
    {
        await UpdateCenter.ApplyDownloadedUpdateAsync();
    }

    private async void ForceCheckForUpdates(object? sender, RoutedEventArgs e)
    {
        await UpdateCenter.CheckAsync(force: true);
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        Settings.PropertyChanged -= SettingsOnPropertyChanged;
    }

    private void SettingsOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        ConfigHandler.Save();
    }
}
