using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Attributes;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Icons;
using SecRandom.Core.Models.SubConfigs.Picking;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Profiles;
using SecRandom.ViewModels;
using SecRandom.Services.Music;
using SecRandom.Services.Notification;
using SecRandom.Views.SettingsPages.ListManagement;
using PickingResources = SecRandom.Langs.SettingsPages.Picking.Resources;

namespace SecRandom.Views.SettingsPages.Picking;

[PageInfo("settings.picking.default", FluentIcons.DocumentBulletListCubeFilled, "settings.picking")]
public partial class DefaultDrawSettingsPage : UserControl
{
    private bool _isSubscribed;
    private DrawListKey _groupList;
    private bool _refreshing = true;
    private bool IsReadOnly => _refreshing || !_isSubscribed || SettingsView.Current?.IsPreviewMode == true;

    public DefaultDrawSettingsPage()
    {
        Settings = ViewModel.Config.DefaultDrawSettings;
        Presentation = new(ViewModel.Config, SavePresentation);
        HistoryGroup = new DrawHistoryGroupSetting(PickingResources.O_HistoryGroupDefault, HistoryGroupKind.RollCall,
            IAppHost.GetService<IHistoryGroupCatalog>(), () => IsReadOnly,
            () => _groupList.IsPrize ? ViewModel.Config.LotterySettings.HistoryGroup : ViewModel.Config.RollCallSettings.HistoryGroup, value =>
            {
                ViewModel.Config.RollCallSettings.HistoryGroup = value;
                ViewModel.Config.LotterySettings.HistoryGroup = value;
                ConfigHandler.Save();
            });
        if (IsMusicEnabled) MusicLibrary.Refresh();
        DataContext = this;
        InitializeComponent();
        SubscribeSettings();
    }

    public ViewModelBase ViewModel { get; } = IAppHost.GetService<ViewModelBase>();
    public DefaultDrawSettingsConfig Settings { get; }
    public ResultContentSelection Presentation { get; }
    private int _imageCheckVersion;
    private readonly ObservableCollection<MusicSelection> _emptyMusicSelections = [];
    public bool IsMusicEnabled => DrawFeatureVisibility.Music;
    public bool IsVoiceEnabled => DrawFeatureVisibility.Voice;
    public DrawHistoryGroupSetting HistoryGroup { get; }
    public ObservableCollection<MusicSelection> MusicSelections => IsMusicEnabled ? MusicLibrary.Selections : _emptyMusicSelections;

    private MainConfigHandler ConfigHandler { get; } = IAppHost.GetService<MainConfigHandler>();
    private MusicLibraryService MusicLibrary => IAppHost.GetService<MusicLibraryService>();

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (IsMusicEnabled) MusicLibrary.Refresh();
        SubscribeSettings();
        Presentation.Refresh();
        RefreshDefaults();

        MusicSettingsExpander.IsExpanded = true;
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (!_isSubscribed)
            return;

        Settings.PropertyChanged -= SettingsOnPropertyChanged;
        Presentation.Detach();
        _imageCheckVersion++;
        _isSubscribed = false;
    }

    private void SettingsOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Presentation.IsWriting) return;
        if (e.PropertyName == nameof(Settings.StudentImagePosition)) CardPreview.RefreshPreview();
        ConfigHandler.Save();
    }

    private void SavePresentation()
    {
        CardPreview.RefreshPreview();
        ConfigHandler.Save();
        RefreshImageSummary();
    }

    private async void RefreshImageSummary()
    {
        var version = ++_imageCheckVersion;
        var key = _groupList;
        S_StudentImageGroup.Description = null;
        if (!Presentation.HasImage || !RosterSelection.IsUsable(key.Name)) return;
        var catalog = IAppHost.GetService<IProfileCatalogManager>();
        try
        {
            var missing = await Task.Run(() =>
            {
                var entries = key.IsPrize
                    ? FullscreenNotificationComposer.MapPrizes(catalog.LoadPrizeList(key.Name)?.Prizes.Where(x => x.IsCandidate) ?? [])
                    : FullscreenNotificationComposer.MapStudents(catalog.LoadStudentList(key.Name)?.Students.Where(x => x.IsCandidate) ?? []);
                return FullscreenNotificationComposer.CountMissingImages(entries);
            });
            if (version == _imageCheckVersion && missing > 0)
                S_StudentImageGroup.Description = string.Format(PickingResources.C_MissingImages, key.Name, missing);
        }
        catch (Exception)
        {
            // 只读提示不应阻塞名单切换或编辑，切页/换名单后也不覆盖新一轮提示。
            if (version == _imageCheckVersion) S_StudentImageGroup.Description = PickingResources.C_ImageCheckFailed;
        }
    }

    private void SubscribeSettings()
    {
        if (_isSubscribed)
            return;

        Settings.PropertyChanged += SettingsOnPropertyChanged;
        _isSubscribed = true;
    }

    private void BatchAvatarButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var drawer = new BatchAvatarDrawer();
        drawer.ImagesSaved += RefreshImageSummary;
        SettingsView.Current?.OpenDrawer(drawer);
    }

    private void OpenListSettings(object? sender, RoutedEventArgs e) =>
        SettingsView.Current?.SelectNavigationItemById("settings.listManagement.rollCallList");

    // Rebuilding a selector clears its selection first. Never turn that into a new default,
    // or migrate an old configuration just because its owner opened this page.
    private void RefreshDefaults()
    {
        _refreshing = true;
        try
        {
            var lists = RosterChoice.Load(IAppHost.GetService<IProfileCatalogManager>(), true);
            var key = RosterSelection.ResolveDefault(ViewModel.Config, lists.Select(item => item.Key));
            RosterChoice[] options = [new(new DrawListKey(RosterSelection.None, false), PickingResources.O_NoList),
                .. lists.Select(item => item.WithReservedLabel(PickingResources.O_NoList))];
            DefaultListSelector.ItemsSource = options;
            DefaultListSelector.SelectedItem = options.FirstOrDefault(item => item.Key == key) ?? options[0];
            S_DefaultClass.IsVisible = lists.Count > 0;
            RefreshHistoryGroup(key);
            GroupDisplayPicker.SelectedIndex = ViewModel.Config.RollCallSettings.GroupMemberDisplay ==
                GroupMemberDisplayMode.GroupAndMemberWithDash ? 1 : 0;

            var rules = IAppHost.GetService<RosterRuleService>().GetNewListDefaults();
            var methods = RosterRuleEditor.Methods(rules.UsePrizeOrchestration).ToList();
            var method = methods.FirstOrDefault(item => item.Matches(rules));
            if (method is null)
            {
                // A temporarily unavailable plugin must not be replaced by the first built-in method.
                method = new RosterRuleEditor.Method(rules.AlgorithmId, rules.AlgorithmId, false);
                methods.Add(method);
            }
            AlgorithmPicker.ItemsSource = methods;
            AlgorithmPicker.SelectedItem = method;
            FairPicker.SelectedIndex = (int)rules.FairMode;
            RepeatPicker.SelectedIndex = (int)rules.Repeat;
            ThresholdBox.Value = Math.Clamp(rules.HalfRepeat, 2, 100);
            ResetPicker.SelectedIndex = (int)rules.ClearRecord;
            UpdateRuleVisibility(method.Id);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void DefaultListChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (IsReadOnly || DefaultListSelector.SelectedItem is not RosterChoice choice || DefaultListSelector.ItemCount <= 1 ||
            ViewModel.Config.DefaultDrawList == choice.Key) return;
        ViewModel.Config.DefaultDrawList = choice.Key;
        _refreshing = true;
        try { RefreshHistoryGroup(choice.Key); }
        finally { _refreshing = false; }
        ConfigHandler.Save();
    }

    private void RefreshHistoryGroup(DrawListKey key)
    {
        _groupList = key;
        RefreshImageSummary();
        S_RollCallHistoryGroup.IsVisible = RosterSelection.IsUsable(key.Name);
        HistoryGroup.Refresh(key);
        HistoryGroupSelector.SelectedIndex = HistoryGroup.SelectedIndex;
    }

    private void HistoryGroupChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!IsReadOnly) HistoryGroup.SelectedIndex = HistoryGroupSelector.SelectedIndex;
    }

    private void GroupDisplayChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (IsReadOnly || GroupDisplayPicker.SelectedIndex < 0) return;
        ViewModel.Config.RollCallSettings.GroupMemberDisplay = GroupDisplayPicker.SelectedIndex == 1
            ? GroupMemberDisplayMode.GroupAndMemberWithDash : GroupMemberDisplayMode.GroupAndMemberOnSeparateLines;
        CardPreview.RefreshPreview();
        ConfigHandler.Save();
    }

    private void UpdateRuleVisibility(string id)
    {
        S_ListRules_Fair.IsVisible = id == "builtin.fair";
        S_ListRules_Repeat.IsVisible = id != "builtin.inventory" && !DrawModeCatalog.IsScheduled(id);
        S_ListRules_Limit.IsVisible = S_ListRules_Repeat.IsVisible && RepeatPicker.SelectedIndex == (int)DrawMode.HalfRepeat;
    }

    private void RuleSelectionChanged(object? sender, SelectionChangedEventArgs e) => SaveRuleDefaults();
    private void RuleLimitChanged(object? sender, NumericUpDownValueChangedEventArgs e) => SaveRuleDefaults();

    private void SaveRuleDefaults()
    {
        if (IsReadOnly || AlgorithmPicker.SelectedItem is not RosterRuleEditor.Method method) return;
        UpdateRuleVisibility(method.Id);
        if (FairPicker.SelectedIndex < 0 || RepeatPicker.SelectedIndex < 0 || ResetPicker.SelectedIndex < 0) return;
        var repeat = (DrawMode)RepeatPicker.SelectedIndex;
        var limit = repeat == DrawMode.HalfRepeat ? (int)Math.Clamp(Math.Round(ThresholdBox.Value ?? 2), 2, 100) : 1;
        var rules = new RosterRules(method.Id, repeat, limit, (FairDrawMode)FairPicker.SelectedIndex,
            (ClearRecordMode)ResetPicker.SelectedIndex)
        {
            UsePrizeOrchestration = DrawModeCatalog.IsScheduled(method.Id) && method.IsPrize
        };
        if (ViewModel.Config.NewListDefaults == rules) return;
        ViewModel.Config.NewListDefaults = rules;
        ConfigHandler.Save();
    }
}
