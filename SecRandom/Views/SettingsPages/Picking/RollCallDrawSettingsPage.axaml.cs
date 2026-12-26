using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Attributes;
using SecRandom.Core.Enums;
using SecRandom.Core.Icons;
using SecRandom.Core.Models.SubConfigs.Picking;
using SecRandom.Core.Services.Config;
using SecRandom.ViewModels;
using SecRandom.Services.Music;
using PickingResources = SecRandom.Langs.SettingsPages.Picking.Resources;

namespace SecRandom.Views.SettingsPages.Picking;

[PageInfo("settings.picking.rollCall", FluentIcons.PersonFilled, "settings.picking", isHide: true)]
public partial class RollCallDrawSettingsPage : UserControl
{
    private bool _isSubscribed;
    private bool _syncingHistoryGroupSelection;

    public RollCallDrawSettingsPage()
    {
        Settings = ViewModel.Config.RollCallSettings;
        DefaultClassSource = new DefaultRosterSettingSource(
            "roll_call_list",
            ProfileCatalogManager,
            PickingResources.O_NoList,
            () => Settings.DefaultClass,
            value => Settings.DefaultClass = value,
            () => SettingsView.Current?.IsPreviewMode == true);
        HistoryGroup = new DrawHistoryGroupSetting(
            PickingResources.O_HistoryGroupDefault,
            HistoryGroupKind.RollCall,
            HistoryGroupCatalog,
            () => SettingsView.Current?.IsPreviewMode == true,
            () => Settings.HistoryGroup,
            value => Settings.HistoryGroup = value);
        HistoryGroup.Refresh();
        if (IsMusicEnabled) MusicLibrary.Refresh();
        DataContext = this;
        InitializeComponent();
        SubscribeSettings();
        RefreshStudentLists();
    }

    public ViewModelBase ViewModel { get; } = IAppHost.GetService<ViewModelBase>();
    public RollCallSettingsConfig Settings { get; }
    public DefaultRosterSettingSource DefaultClassSource { get; }
    public ObservableCollection<string> DefaultClassOptions => DefaultClassSource.Options;
    /// <summary>
    ///     点名页的默认记录组：页面打开时选择器先落到这里，用户当场换组仍然只改界面状态、不写配置。
    /// </summary>
    public DrawHistoryGroupSetting HistoryGroup { get; }

    private readonly ObservableCollection<MusicSelection> _emptyMusicSelections = [];
    public bool IsMusicEnabled => DrawFeatureVisibility.Music;
    public bool IsVoiceEnabled => DrawFeatureVisibility.Voice;
    public ObservableCollection<MusicSelection> MusicSelections => IsMusicEnabled ? MusicLibrary.Selections : _emptyMusicSelections;

    private MainConfigHandler ConfigHandler { get; } = IAppHost.GetService<MainConfigHandler>();
    private IProfileCatalogManager ProfileCatalogManager { get; } = IAppHost.GetService<IProfileCatalogManager>();
    private IHistoryGroupCatalog HistoryGroupCatalog { get; } = IAppHost.GetService<IHistoryGroupCatalog>();
    private MusicLibraryService MusicLibrary => IAppHost.GetService<MusicLibraryService>();
    /// <summary>
    ///     用户在这一行里换了组：写回配置。重建候选值期间下拉框会先清空选中项，那不是用户选择。
    /// </summary>
    private void HistoryGroupSelectorOnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingHistoryGroupSelection || HistoryGroupSelector is null)
            return;

        if (HistoryGroupSelector.SelectedItem is string selectedGroup)
            HistoryGroup.Selected = selectedGroup;
    }

    /// <summary>重建候选值并把选中项重新落回下拉框。</summary>
    private void RefreshHistoryGroupSelection()
    {
        _syncingHistoryGroupSelection = true;
        try
        {
            HistoryGroup.Refresh();
            ApplyHistoryGroupSelection();
        }
        finally
        {
            _syncingHistoryGroupSelection = false;
        }
    }

    /// <summary>配置里的组名变了（导入、另一页改、组被删），把选中项同步到下拉框。</summary>
    private void SyncHistoryGroupSelection()
    {
        _syncingHistoryGroupSelection = true;
        try
        {
            ApplyHistoryGroupSelection();
        }
        finally
        {
            _syncingHistoryGroupSelection = false;
        }
    }

    private void ApplyHistoryGroupSelection()
    {
        if (HistoryGroupSelector is null)
            return;

        HistoryGroupSelector.SelectedIndex = HistoryGroup.SelectedIndex;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (IsMusicEnabled) MusicLibrary.Refresh();
        RefreshHistoryGroupSelection();
        ApplyDefaultClassCardVisibility();
        SubscribeSettings();
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (!_isSubscribed)
            return;

        Settings.PropertyChanged -= SettingsOnPropertyChanged;
        _isSubscribed = false;
    }

    private void SettingsOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RollCallSettingsConfig.HistoryGroup))
        {
            HistoryGroup.NotifySelectionChanged();
            SyncHistoryGroupSelection();
        }

        if (e.PropertyName == nameof(RollCallSettingsConfig.DefaultClass))
            DefaultClassSource.Sync(DefaultClassSelector);

        ConfigHandler.Save();
    }

    private void SubscribeSettings()
    {
        if (_isSubscribed)
            return;

        Settings.PropertyChanged += SettingsOnPropertyChanged;
        _isSubscribed = true;
    }

    /// <summary>重建默认名单候选值，并把选中项落回配置（未配置过时落到第一份并写回）。</summary>
    private void RefreshStudentLists()
    {
        DefaultClassSource.Refresh(DefaultClassSelector);
        ApplyDefaultClassCardVisibility();
    }

    private void DefaultClassSelectorOnSelectionChanged(object? sender, SelectionChangedEventArgs e)
        => DefaultClassSource.OnSelectionChanged(sender, e);

    /// <summary>名单可以全部删除：没有名单时这张默认名单卡没有可选项，整卡隐藏。</summary>
    private void ApplyDefaultClassCardVisibility()
    {
        if (this.FindControl<FluentAvalonia.UI.Controls.FASettingsExpander>("S_DefaultClass") is { } card)
            card.IsVisible = DefaultClassSource.HasRosters;
    }

}
