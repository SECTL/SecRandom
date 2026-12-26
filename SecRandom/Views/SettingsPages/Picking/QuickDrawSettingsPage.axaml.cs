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

[PageInfo("settings.picking.quickDraw", FluentIcons.FlashFilled, "settings.picking")]
public partial class QuickDrawSettingsPage : UserControl
{
    private bool _normalizingSettings;
    private bool _isSubscribed;
    private bool _syncingHistoryGroupSelection;

    public QuickDrawSettingsPage()
    {
        Settings = ViewModel.Config.QuickDrawSettings;
        Presentation = new(ViewModel.Config, () => ConfigHandler.Save(), NotificationSettingsType.QuickDraw);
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
        NormalizeDrawSettings();
    }

    public ViewModelBase ViewModel { get; } = IAppHost.GetService<ViewModelBase>();
    public QuickDrawSettingsConfig Settings { get; }
    public ResultContentSelection Presentation { get; }
    public DefaultRosterSettingSource DefaultClassSource { get; }
    public ObservableCollection<string> DefaultClassOptions => DefaultClassSource.Options;
    private readonly ObservableCollection<MusicSelection> _emptyMusicSelections = [];
    public bool IsMusicEnabled => DrawFeatureVisibility.Music;
    public bool IsVoiceEnabled => DrawFeatureVisibility.Voice;
    public ObservableCollection<MusicSelection> MusicSelections => IsMusicEnabled ? MusicLibrary.Selections : _emptyMusicSelections;

    /// <summary>
    ///     闪抽默认记录组。闪抽没有自己的选择器，所以这一行就是它的默认值：锁定后权重只读该组历史，
    ///     写出的记录也只进该组；选「默认记录组」表示只算未分组的记录。
    /// </summary>
    public DrawHistoryGroupSetting HistoryGroup { get; }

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
        Presentation.Refresh();
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (!_isSubscribed)
            return;

        Settings.PropertyChanged -= SettingsOnPropertyChanged;
        Presentation.Detach();
        _isSubscribed = false;
    }

    private void SettingsOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Presentation.IsWriting) return;
        if (e.PropertyName == nameof(QuickDrawSettingsConfig.HistoryGroup))
        {
            HistoryGroup.NotifySelectionChanged();
            SyncHistoryGroupSelection();
        }

        if (e.PropertyName == nameof(QuickDrawSettingsConfig.DefaultClass))
            DefaultClassSource.Sync(DefaultClassSelector);

        NormalizeDrawSettings();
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

    private void NormalizeDrawSettings()
    {
        if (SettingsView.Current?.IsPreviewMode == true || _normalizingSettings)
            return;

        _normalizingSettings = true;
        try
        {
            Settings.DisableAfterClick = System.Math.Clamp(Settings.DisableAfterClick, 0, 60);
        }
        finally
        {
            _normalizingSettings = false;
        }
    }

    /// <summary>名单可以全部删除：没有名单时这张默认名单卡没有可选项，整卡隐藏。</summary>
    private void ApplyDefaultClassCardVisibility()
    {
        if (this.FindControl<FluentAvalonia.UI.Controls.FASettingsExpander>("S_DefaultClass") is { } card)
            card.IsVisible = DefaultClassSource.HasRosters;
    }

}
