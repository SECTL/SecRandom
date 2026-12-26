using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.Logging;
using SecRandom.Core;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Helpers;
using SecRandom.Core.Models.AttachedSettings;
using SecRandom.Core.Models.Draw;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Models.SubConfigs.Picking;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Linkage;
using SecRandom.Core.Services.Profiles;
using SecRandom.Helpers;
using SecRandom.Services.Draw;
using SecRandom.Services.Linkage;
using SecRandom.Services.ControlNode;
using SecRandom.Services.Notification;
using SecRandom.Services.Security;
using SecRandom.Services.Verification;
using SecRandom.Services;
using SecRandom.ViewModels;
using SecRandom.Views;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;
using SecRandom.Shared.Extensions;
using SecRandom.Shared.Models.Profile;
using SR = SecRandom.Langs.MainPages.Lottery.Resources;

namespace SecRandom.ViewModels.MainPages;

public sealed partial class LotteryPageViewModel : ViewModelBase, IDisposable
{
    private static string NoStudentOption => SR.O_NoStudentAssignment;
    private static string AllGroupsOption => SR.O_AllGroups;
    private static string DrawGroupsOption => SR.O_DrawGroups;
    private static string AllGendersOption => SR.O_AllGenders;
    private static string DefaultHistoryGroupOption => SR.O_HistoryGroupDefault;
    private static string NoListOption => SR.O_NoList;

    private readonly DrawEngine _drawEngine;
    private readonly IProfileService _profileService;
    private readonly MainConfigHandler _configHandler;
    private readonly DrawAudioService _drawAudioService;
    private readonly IVoiceAnnouncementService? _voiceAnnouncementService;
    private readonly ILogger<LotteryPageViewModel> _logger;
    private readonly ISecurityService _securityService;
    private readonly LinkageDrawCoordinator _linkageDrawCoordinator;
    private readonly CourseRosterMappingService? _courseRosterMapping;
    private readonly LotteryDrawService _lotteryDrawService;
    private readonly IProfileCatalogManager _profileCatalogManager;
    private readonly IHistoryGroupCatalog _historyGroupCatalog;
    private readonly NotificationService? _notificationService;
    private readonly IFeatureAvailabilityService _featureAvailability;
    private readonly FileSystemWatcher? _prizeListWatcher;
    private readonly FileSystemWatcher? _studentListWatcher;
    private readonly FileWatcherDebouncer? _prizeListDebouncer;
    private readonly FileWatcherDebouncer? _studentListDebouncer;
    private bool _isDrawCommandRunning;
    private bool _isAuthorizing;
    private int _selectionRevision;
    private bool _isRefreshingLists;
    private bool _isApplyingSelectionRefresh;
    private bool _isRefreshingFilters;
    private bool _isPrizeListRefreshQueued;
    private bool _isStudentListRefreshQueued;
    private bool _historyGroupDefaultApplied;
    private bool _isApplyingCourseBinding;
    private bool _isApplyingProofPlaybackState;

    [ObservableProperty] private string _selectedPrizeListName = string.Empty;
    [ObservableProperty] private string _selectedStudentListName = NoStudentOption;
    [ObservableProperty] private string _selectedGroup = AllGroupsOption;
    [ObservableProperty] private string _selectedGender = AllGendersOption;
    [ObservableProperty] private string _selectedHistoryGroup = DefaultHistoryGroupOption;
    [ObservableProperty] private int _drawCount = 1;
    [ObservableProperty] private int _numberRangeStart = 1;
    [ObservableProperty] private int _numberRangeEnd = 50;
    [ObservableProperty] private string _statusText = SR.M_Ready;
    [ObservableProperty] private bool _isResultVisible;
    [ObservableProperty] private int _previewAnimationRevision;
    [ObservableProperty] private int _resultAnimationRevision;
    [ObservableProperty] private bool _isDrawing;
    private List<LotteryDisplayPrize> _lastResultPrizes = [];
    private CancellationTokenSource? _previewCts;

    private readonly RosterRuleService? _rules;
    public LotteryPageViewModel(
        MainConfigHandler configHandler,
        DrawEngine drawEngine,
        IProfileService profileService,
        DrawAudioService drawAudioService,
        ILogger<LotteryPageViewModel> logger,
        ISecurityService securityService,
        LinkageDrawCoordinator linkageDrawCoordinator,
        IFeatureAvailabilityService featureAvailability,
        LotteryDrawService lotteryDrawService,
        IProfileCatalogManager profileCatalogManager,
        IHistoryGroupCatalog historyGroupCatalog,
        IVoiceAnnouncementService? voiceAnnouncementService = null,
        NotificationService? notificationService = null,
        CourseRosterMappingService? courseRosterMapping = null,
        RosterRuleService? rules = null)
        : base(configHandler)
    {
        _configHandler = configHandler;
        _rules = rules;
        _drawEngine = drawEngine;
        _profileService = profileService;
        _drawAudioService = drawAudioService;
        _voiceAnnouncementService = voiceAnnouncementService;
        _logger = logger;
        _securityService = securityService;
        _linkageDrawCoordinator = linkageDrawCoordinator;
        _courseRosterMapping = courseRosterMapping;
        _lotteryDrawService = lotteryDrawService;
        _profileCatalogManager = profileCatalogManager;
        _historyGroupCatalog = historyGroupCatalog;
        _featureAvailability = featureAvailability;
        _notificationService = notificationService;
        if (App.IsDesktop && !OperatingSystem.IsIOS())
        {
            _prizeListWatcher = CreatePrizeListWatcher();
            _studentListWatcher = CreateStudentListWatcher();
            var debounceDelay = TimeSpan.FromMilliseconds(400);
            _prizeListDebouncer = new FileWatcherDebouncer(debounceDelay, RefreshAfterPrizeListFileChange);
            _studentListDebouncer = new FileWatcherDebouncer(debounceDelay, RefreshAfterStudentListFileChange);
        }
        PrizeListNames.CollectionChanged += PrizeListNamesOnCollectionChanged;
        StudentListNames.CollectionChanged += StudentListNamesOnCollectionChanged;
        Config.EffectiveLotterySettings.PropertyChanged += SettingsOnPropertyChanged;
        Config.EffectiveDefaultDrawSettings.PropertyChanged += SettingsOnPropertyChanged;
        Config.EffectiveMoreSettings.PropertyChanged += SettingsOnPropertyChanged;
        Config.RandomNumberSettings.PropertyChanged += RandomNumberSettingsOnPropertyChanged;
        Config.Appearance.PropertyChanged += SettingsOnPropertyChanged;
        if (_courseRosterMapping is not null)
            _courseRosterMapping.SelectionChanged += CourseRosterSelectionChanged;
        RefreshPrizeLists();
        RefreshStudentLists();
        ApplyCourseBinding();
        RefreshCounts();
        ApplyRandomNumberDefaults();
    }

    private void RandomNumberSettingsOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RandomNumberSettingsConfig.RollCallRangeStart)
            or nameof(RandomNumberSettingsConfig.RollCallRangeEnd))
            ApplyRandomNumberDefaults();
    }

    private void ApplyRandomNumberDefaults()
    {
        var settings = Config.EffectiveRandomNumberSettings;
        var start = Math.Max(0, settings.RollCallRangeStart);
        NumberRangeStart = start;
        NumberRangeEnd = RosterSelection.ClampEnd(start, settings.RollCallRangeEnd);
    }

    public ObservableCollection<string> PrizeListNames { get; } = [];
    public ObservableCollection<string> StudentListNames { get; } = [NoStudentOption];
    public ObservableCollection<string> GroupOptions { get; } = [AllGroupsOption];
    public ObservableCollection<string> GenderOptions { get; } = [AllGendersOption];
    public ObservableCollection<string> HistoryGroupOptions { get; } = [DefaultHistoryGroupOption];
    public ObservableCollection<LotteryResultItem> ResultItems { get; } = [];
    public ObservableCollection<LotteryRemainingItem> RemainingItems { get; } = [];

    /// <summary>Prizes of the most recent draw, exposed so plugins can present the result themselves.</summary>
    public IReadOnlyList<Prize> LastResultPrizes =>
        _lastResultPrizes.Select(static prize => prize.Prize).ToArray();

    /// <summary>
    ///     上一次结果的展示文本（按抽奖显示模板拼好，含分配到的成员），暴露给插件，
    ///     让插件牌面上的字和主程序内置结果卡完全一致。
    /// </summary>
    public IReadOnlyList<string> LastResultDisplayTitles =>
        _lastResultPrizes.Select(static prize => prize.DisplayText).ToArray();
    public MoreSettingsConfig MoreSettings => Config.EffectiveMoreSettings;
    public bool IsControlPanelOnLeft => MoreSettings.RollCallControlPanelPosition == RollCallControlPanelPosition.Left;
    public bool IsControlPanelOnRight => !IsControlPanelOnLeft;

    /// <summary>
    ///     面板内容列（固定 144）朝哪一侧对齐：靠左的面板左对齐、靠右的面板右对齐，
    ///     使上方的按钮/下拉框与数字范围输入框共用同一条外边，起止标签落在旁边 36px 的留白里。
    /// </summary>
    public HorizontalAlignment ControlPanelContentAlignment =>
        IsControlPanelOnLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    public bool IsStudentAssignmentEnabled => !string.IsNullOrWhiteSpace(SelectedStudentListName) && SelectedStudentListName != NoStudentOption;
    private string AssignmentListName => IsStudentAssignmentEnabled ? SelectedStudentListName : string.Empty;

    /// <summary>奖池下拉框选中「不使用名单」时，本次抽奖抽的是数字范围而不是奖池里的奖品。</summary>
    public bool IsNumberPrizeMode => SelectedPrizeListName == NoListOption;
    public bool IsGroupSelectorVisible => MoreSettings.RollCallRangeSelector && IsStudentAssignmentEnabled && !IsNumberPrizeMode;
    public bool IsGenderSelectorVisible => MoreSettings.RollCallGenderSelector && IsStudentAssignmentEnabled && !IsNumberPrizeMode;

    /// <summary>
    ///     记录组选择器是否出现：本页显隐开关 + 真实奖池（数字奖池不写任何历史，标记无意义）。
    ///     未指派学生名单时照样显示：此时没有「人的历史」可隔离，组名仍会作为本次奖品记录的标记写入。
    /// </summary>
    public bool IsHistoryGroupSelectorVisible =>
        MoreSettings.RollCallHistoryGroupSelector
        && !IsNumberPrizeMode;

    /// <summary>剩余名单只对真实奖池有意义：数字奖池的剩余情况由计数摘要承担。</summary>
    public bool IsRemainingListVisible => MoreSettings.RollCallRemainingButton && !IsNumberPrizeMode;

    private bool UsesPhysicalStock
    {
        get
        {
            if (IsNumberPrizeMode) return false;
            using var scope = _rules?.Use(new(SelectedPrizeListName, true));
            return Config.EffectiveLotterySettings.DrawType == LotteryDrawType.Count;
        }
    }
    public bool CanEditDrawSettings => !_isAuthorizing && !_isDrawCommandRunning && !IsDrawing;
    public bool CanStartDraw => IsDrawing || (CanEditDrawSettings && TotalCount > 0 && (!UsesPhysicalStock || RemainingCount > 0));
    public string DrawUnavailableMessage => !CanEditDrawSettings ? string.Empty
        : TotalCount == 0 ? SR.M_NoPrizes
        : UsesPhysicalStock && RemainingCount == 0 ? SR.M_NoRemainingPrizes : string.Empty;
    public bool IsDrawUnavailableNoticeVisible => !string.IsNullOrEmpty(DrawUnavailableMessage);
    public string DrawButtonText => IsDrawing ? SR.C_Stop : SR.C_Start;
    public bool CanDecreaseCount => CanEditDrawSettings && DrawCount > 1;
    public bool CanIncreaseCount => CanEditDrawSettings && DrawCount < MaximumDrawCount;
    public int TotalCount { get; private set; }
    public int RemainingCount { get; private set; }
    public int MaximumDrawCount => Math.Max(1, RemainingCount > 0 ? RemainingCount : TotalCount);
    public string CountSummary => IsNumberPrizeMode
        ? string.Format(SR.M_NumberCountSummary, RemainingCount, TotalCount)
        : string.Format(SR.M_CountSummaryFormat, TotalCount, RemainingCount);
    public string ReminderText => DisplaySettings.ReminderText;
    public double ReminderFontSize => DisplaySettings.ReminderFontSize;
    public IBrush ReminderBrush => BuildReminderBrush();
    public double ResultFontSize => DisplaySettings.FontSize;
    public FontFamily ResultFontFamily => BuildResultFontFamily();
    public bool AnimationEnabled => AnimationSettings.Animation != AnimationMode.NoAnimation;
    public DrawAnimationStyleMode AnimationStyle => AnimationSettings.AnimationStyle;
    
public string PluginAnimationId => AnimationSettings.PluginAnimationId;
    public int AnimationDuration => 250;
    public int PreviewAnimationDuration => AnimationSettings.Animation == AnimationMode.AutoPlay
        ? Math.Clamp(AnimationSettings.AnimationInterval, 1, 10000)
        : 80;

    private DrawSettingsConfigBase DisplaySettings =>
        Config.GetOverrideDrawSettings(DrawSettingsType.Lottery, OverridableDrawSettingsType.Display);
    private DrawSettingsConfigBase AnimationSettings =>
        Config.GetOverrideDrawSettings(DrawSettingsType.Lottery, OverridableDrawSettingsType.Animation);
    private DrawSettingsConfigBase ColorSettings =>
        Config.GetOverrideDrawSettings(DrawSettingsType.Lottery, OverridableDrawSettingsType.Color);
    private DrawSettingsConfigBase MusicSettings =>
        Config.GetOverrideDrawSettings(DrawSettingsType.Lottery, OverridableDrawSettingsType.Music);
    private DrawSettingsConfigBase VoiceAnnouncementSettings =>
        Config.GetOverrideDrawSettings(DrawSettingsType.Lottery, OverridableDrawSettingsType.VoiceAnnouncement);
    private StudentImagePositionMode LotteryImagePosition => Config.EffectiveLotterySettings.OverrideStudentImageSettings
        ? Config.EffectiveLotterySettings.LotteryImagePosition
        : Config.EffectiveDefaultDrawSettings.StudentImagePosition;
    private int LotteryImageSize => Config.EffectiveLotterySettings.OverrideStudentImageSettings
        ? Config.EffectiveLotterySettings.LotteryImageSize
        : Config.EffectiveDefaultDrawSettings.StudentImageSize;
    private bool IsGroupDraw => IsGroupSelectorVisible && SelectedGroup == DrawGroupsOption;
    private string CurrentGroupScope => SelectedGroup == AllGroupsOption || SelectedGroup == DrawGroupsOption ? string.Empty : SelectedGroup ?? string.Empty;
    private string CurrentGenderScope => SelectedGender == AllGendersOption ? string.Empty : SelectedGender ?? string.Empty;

    /// <summary>
    ///     本次抽奖要读写的记录组；<see langword="null" /> 表示不做组隔离（看全部历史）。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         三态语义（与点名页一致）：<see langword="null" /> = 不按组过滤；空串 = 「默认记录组」，
    ///         即未分组的记录；其余 = 该组。空串与 <see langword="null" /> 必须分开，否则「默认记录组」
    ///         会把已分组记录也算进来。
    ///     </para>
    ///     <para>
    ///         抽奖页这一项隔离的是「人」的历史而不是奖品的历史：<c>Issue #294</c> 的动机是
    ///         「上课被抽过回答问题的人在抽奖品时概率被压低」，所以按组隔离的必须是学生历史。
    ///         未指派学生名单时没有学生历史可隔离，选择器仍显示，组名只作为本次奖品记录的标记。
    ///         组名因此按 <see cref="HistoryGroupKind.RollCall" /> 登记与统计，与点名页共用同一批组。
    ///     </para>
    ///     <para>
    ///         同一个组名会被写进本次抽奖产生的奖品记录（作为标记，便于历史页/导出按组查看），
    ///         但奖品历史的读侧在生产路径上不参与权重（奖池权重来自会话临时计数），所以它只是标记。
    ///     </para>
    ///     <para>
    ///         选择器不可见时一律按 <see langword="null" /> 处理：功能被关掉、显隐开关被关掉、或切到
    ///         不写历史的数字奖池之后，隐藏起来的选择器不可能再被用户看见，若继续沿用内存里的旧选择，
    ///         抽奖就会静默落进一个用户以为已失效的组。
    ///     </para>
    /// </remarks>
    private string? CurrentHistoryGroup =>
        IsHistoryGroupSelectorVisible
            ? SelectedHistoryGroup == DefaultHistoryGroupOption ? string.Empty : SelectedHistoryGroup
            : null;

    partial void OnSelectedPrizeListNameChanged(string value)
    {
        if (_isApplyingProofPlaybackState)
            return;

        if (string.IsNullOrWhiteSpace(value) || _isApplyingSelectionRefresh)
            return;

        ClearResults();
        // 自动刷新解析出的选择（奖池被删、奖品暂时抽空等）不算用户决策：
        // 依然按该选择加载档案/计数，但不得覆盖用户配置的默认奖池。
        var persistSelection = !_isRefreshingLists && !_isApplyingCourseBinding;
        if (value == NoListOption)
        {
            // 数字奖池没有可加载的奖池档案：只把「不使用名单」记成默认奖池。
            if (persistSelection)
            {
                Config.LotterySettings.DefaultPool = RosterSelection.None;
                _configHandler.Save();
            }
        }
        else
        {
            _lotteryDrawService.SwitchPrizePool(value, persistAsDefault: false);
            if (persistSelection && Config.LotterySettings.DefaultPool != value)
            {
                Config.LotterySettings.DefaultPool = value;
                _configHandler.Save();
            }
        }

        NotifyNumberPrizeModeChanged();
        RefreshCounts();
    }

    partial void OnSelectedStudentListNameChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || _isApplyingSelectionRefresh)
            return;

        ClearResults();
        if (value != NoStudentOption)
            _lotteryDrawService.SwitchStudentList(value, persistAsDefault: false);

        RefreshFilterOptions();
        OnPropertyChanged(nameof(IsStudentAssignmentEnabled));
        OnPropertyChanged(nameof(IsGroupSelectorVisible));
        OnPropertyChanged(nameof(IsGenderSelectorVisible));
        OnPropertyChanged(nameof(IsHistoryGroupSelectorVisible));
        RefreshCounts();
    }

    partial void OnSelectedGroupChanged(string value)
    {
        if (_isRefreshingFilters || string.IsNullOrWhiteSpace(value))
            return;
        ClearResults();
        RefreshCounts();
    }

    partial void OnSelectedGenderChanged(string value)
    {
        if (_isRefreshingFilters || string.IsNullOrWhiteSpace(value))
            return;
        ClearResults();
        RefreshCounts();
    }

    partial void OnSelectedHistoryGroupChanged(string value)
    {
        if (_isRefreshingFilters || string.IsNullOrWhiteSpace(value))
            return;
        ClearResults();
        // 组选择是纯界面状态：不写配置、不触发验证、只刷新计数与剩余名单。
        RefreshCounts();
    }

    partial void OnDrawCountChanged(int value)
    {
        if (_isApplyingProofPlaybackState)
            return;

        var normalized = Math.Clamp(value, 1, MaximumDrawCount);
        if (normalized != value)
        {
            DrawCount = normalized;
            return;
        }

        OnPropertyChanged(nameof(CanDecreaseCount));
        OnPropertyChanged(nameof(CanIncreaseCount));
    }

    partial void OnNumberRangeStartChanged(int value)
    {
        var normalized = Math.Max(0, value);
        if (normalized != value)
        {
            NumberRangeStart = normalized;
            return;
        }

        var clampedEnd = RosterSelection.ClampEnd(normalized, NumberRangeEnd);
        if (clampedEnd != NumberRangeEnd)
        {
            NumberRangeEnd = clampedEnd;
            return;
        }

        if (IsNumberPrizeMode)
            ClearResults();
        RefreshCounts();
    }

    partial void OnNumberRangeEndChanged(int value)
    {
        var clampedEnd = RosterSelection.ClampEnd(NumberRangeStart, value);
        if (clampedEnd != value)
        {
            NumberRangeEnd = clampedEnd;
            return;
        }

        if (IsNumberPrizeMode)
            ClearResults();
        RefreshCounts();
    }

    /// <summary>
    ///     奖池模式变化会同时改变数字范围控件、三个名单筛选器与剩余名单按钮的可见性，
    ///     这些都不是可观察属性，必须在这里一起通知。
    /// </summary>
    private void NotifyNumberPrizeModeChanged()
    {
        OnPropertyChanged(nameof(IsNumberPrizeMode));
        OnPropertyChanged(nameof(IsGroupSelectorVisible));
        OnPropertyChanged(nameof(IsGenderSelectorVisible));
        OnPropertyChanged(nameof(IsHistoryGroupSelectorVisible));
        // 切回真实奖池时选择器重新出现，必须同时补上组选项（数字模式期间是空转的）。
        RefreshHistoryGroupOptions();
        OnPropertyChanged(nameof(IsRemainingListVisible));
        OnPropertyChanged(nameof(CountSummary));
    }

    partial void OnIsDrawingChanged(bool value)
    {
        NotifyDrawAvailability();
        OnPropertyChanged(nameof(DrawButtonText));
    }

    [RelayCommand]
    private void IncreaseCount()
    {
        if (CanIncreaseCount)
            DrawCount++;
    }

    public void IncreaseCountFromShortcut()
    {
        IncreaseCount();
    }

    [RelayCommand]
    private void DecreaseCount()
    {
        if (CanDecreaseCount)
            DrawCount--;
    }

    public void DecreaseCountFromShortcut()
    {
        DecreaseCount();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task StartDrawAsync() => await StartDrawFromSourceAsync(pushTutorialEvent: true);

    private async Task StartDrawFromSourceAsync(bool pushTutorialEvent)
    {
        if (!_featureAvailability.IsLotteryEnabled)
        {
            ShowDrawUnavailableToast(SR.M_LotteryDisabled);
            return;
        }

        if (IsDrawing)
        {
            StopPreview();
            return;
        }

        using var drawTrace = DrawExecutionTrace.Begin(_logger, IsNumberPrizeMode ? "lottery-number" : "lottery");
        if (!await AuthorizePageOperationAsync(
                [SecurityOperation.LotteryStart],
                () => Task.CompletedTask,
                onBlocked: ShowDrawAuthorizationNotice))
            return;
        if (!_featureAvailability.IsLotteryEnabled)
        {
            ShowDrawUnavailableToast(SR.M_LotteryDisabled);
            return;
        }
        await StartDrawCoreAsync(pushTutorialEvent);
    }

    private async Task StartDrawCoreAsync(bool pushTutorialEvent = false, bool allowManualStop = true)
    {
        if (IsDrawing)
            return;

        using var drawTrace = DrawExecutionTrace.BeginIfMissing(_logger, IsNumberPrizeMode ? "lottery-number" : "lottery");
        using (DrawExecutionTrace.Measure("lottery.course-binding"))
            ApplyCourseBinding();

        using var prizeRules = IsNumberPrizeMode ? null : _rules?.Use(new(SelectedPrizeListName, true));
        using var studentRules = IsStudentAssignmentEnabled ? _rules?.Use(new(AssignmentListName, false)) : null;

        if (IsNumberPrizeMode)
        {
            await StartNumberDrawCoreAsync(pushTutorialEvent, allowManualStop);
            return;
        }

        using (DrawExecutionTrace.Measure("lottery.profile-selection"))
            EnsureActiveProfilesMatchSelection();

        using (DrawExecutionTrace.Measure("lottery.page-count-refresh"))
            RefreshCounts();
        ResetExhaustedTemporaryRecords();
        if (TotalCount <= 0 || RemainingCount <= 0)
        {
            StatusText = TotalCount == 0 ? SR.M_NoPrizes : SR.M_NoRemainingPrizes;
            ShowDrawUnavailableToast(StatusText);
            return;
        }

        List<Prize> prizes;
        using (DrawExecutionTrace.Measure("lottery.page-candidate-pool"))
            prizes = _lotteryDrawService.GetPoolPrizes(SelectedPrizeListName).ToList();
        if (prizes.Count == 0)
        {
            StatusText = SR.M_NoPrizes;
            ShowDrawUnavailableToast(StatusText);
            return;
        }

        var count = Math.Clamp(DrawCount, 1, RemainingCount);
        // 记录组与候选池同一刻冻结：可分配学生按这一刻的组权重挑，记录也落进同一个组。
        var historyGroup = CurrentHistoryGroup;
        var selectionRevision = _selectionRevision;
        SetDrawCommandRunning(true);
        var textLibraryId = SecRandom.Core.Services.Notification.TextLibraryBinding.Get(_profileService.CurrentPrizeList);
        IReadOnlyList<FullscreenResultItem> fullscreenPool = [];
        try
        {
            var fullscreen = _notificationService?.UsesFullscreenNotificationService(NotificationSettingsType.Lottery) == true;
            var checkImages = pushTutorialEvent && ResultDisplayHints.NeedsImages(Config, _notificationService, NotificationSettingsType.Lottery);
            if (fullscreen || checkImages)
                fullscreenPool = FullscreenNotificationComposer.MapPrizes(prizes, sourceKey: SelectedPrizeListName);
            if (checkImages)
                ResultDisplayHints.WarnIfMissing(fullscreenPool);
            if (fullscreen)
            {
                _notificationService!.BeginFullscreenPresentation(
                    NotificationSettingsType.Lottery,
                    FullscreenNotificationComposer.CreateSeed(
                        NotificationSettingsType.Lottery,
                        fullscreenPool,
                        TotalCount,
                        RemainingCount,
                        SelectedPrizeListName));
            }

            if (_notificationService is not null)
            {
                DrawTaskObserver.ObserveSideEffect(
                    () => _notificationService.BeginClassIslandLotteryAnimationAsync(
                        SelectedPrizeListName,
                        prizes,
                        count),
                    _logger,
                    "lottery",
                    "ClassIsland 奖品抽取预览");
            }

            var courseName = _linkageDrawCoordinator.GetCourseName();
            // 必须在 DrawAsync 启动之前冻结可分配学生：抽取提交（RecordStudents）会实时更新临时记录，
            // 若在提交后才取候选，最后一轮（剩余人数=抽取数）提交后池子为 0，动画帧会丢失学生信息。
            var previewStudents = IsStudentAssignmentEnabled ? GetStudentCandidates().ToList() : [];
            var drawTask = _lotteryDrawService.TryDrawAsync(new LotteryDrawRequest(
                SelectedPrizeListName,
                AssignmentListName,
                CurrentGroupScope,
                CurrentGenderScope,
                count,
                courseName,
                historyGroup, IsGroupDraw));
            var previewTask = DrawTaskObserver.ObservePreviewAsync(
                ShowPreviewAsync(prizes, count, previewStudents, MusicSettings.AnimationMusic, allowManualStop), _logger, "lottery");
            List<Prize> drawn;
            var suppressResultPresentation = false;
            List<Student> assignedStudents;
            try
            {
                LotteryDrawAttempt<LotteryDrawResult> attempt;
                using (DrawExecutionTrace.Measure("lottery.result-wait"))
                    attempt = await drawTask.ConfigureAwait(true);
                if (selectionRevision != _selectionRevision)
                    return;
                if (attempt.Result is not { } drawResult)
                {
                    ShowDrawFailure(attempt.InsufficientStudents ? SR.M_NoRemainingStudents : SR.M_RepeatLimitExhausted);
                    return;
                }

                drawn = drawResult.Prizes.ToList();
                suppressResultPresentation = drawResult.SuppressPresentation;
                assignedStudents = drawResult.AssignedStudents.ToList();
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "可验证奖品抽取失败。");
                ShowDrawFailure(SR.M_DrawFailed, FAInfoBarSeverity.Error);
                return;
            }

            if (suppressResultPresentation)
                StopPreview();
            else
                await previewTask.ConfigureAwait(true);
            if (selectionRevision != _selectionRevision)
                return;
            using (DrawExecutionTrace.Measure("lottery.result-build"))
            {
                _lastResultPrizes = BuildDisplayPrizes(drawn, assignedStudents);
                ReplaceResults(_lastResultPrizes);
            }
            IsResultVisible = true;
            DrawExecutionTrace.MarkMilestone("result-ready");
            if (!suppressResultPresentation)
                TriggerResultAnimation();
            // 只有主界面上的本地抽奖会推进教学。结果先准备好，再切到结果提示。
            if (pushTutorialEvent)
                IAppHost.TryGetService<IGuideService>()?.PushEvent("tut.lottery.start");
            StatusText = string.Format(SR.M_DrawnCountFormat, ResultItems.Count);
            RefreshCounts();
            ResetExhaustedTemporaryRecords();
            using (DrawExecutionTrace.Measure("lottery.result-music"))
                await _drawAudioService.TransitionToResultMusicAsync(
                    DrawMusicAttachedSettingsResolver.GetResultMusic(drawn.FirstOrDefault(), MusicSettings.ResultMusic),
                    MusicSettings.ResultMusicVolume, MusicSettings.ResultMusicFadeIn, MusicSettings.ResultMusicFadeOut,
                    MusicSettings.AnimationMusicFadeOut).ConfigureAwait(true);
            if (selectionRevision != _selectionRevision)
                return;
            var fullscreenVoiceActive = false;
            if (_notificationService is not null)
            {
                var notificationStudents = IsGroupDraw
                    ? assignedStudents.Select(student => new Student
                    {
                        Name = Config.EffectiveLotterySettings.ShowGroupMember && !string.IsNullOrWhiteSpace(student.Name)
                            ? $"{student.Group} - {student.Name}" : student.Group,
                        Group = student.Group
                    }).ToArray()
                    : assignedStudents.ToArray();
                var presentation = _lastResultPrizes.Select(p => p.Presentation!).ToArray();
                _notificationService.QueueLottery(SelectedPrizeListName, drawn, notificationStudents,
                    IsGroupDraw ? _lastResultPrizes.Select(item => item.DisplayText).ToArray() : null,
                    suppressPresentation: suppressResultPresentation, presentation: presentation);

                if (_notificationService.UsesFullscreenNotificationService(NotificationSettingsType.Lottery))
                {
                    var snapshot = FullscreenNotificationComposer.CreateSnapshot(NotificationSettingsType.Lottery,
                        presentation, fullscreenPool, TotalCount, RemainingCount, courseName, historyGroup,
                        SelectedPrizeListName, textLibraryId);
                    _notificationService.CompleteFullscreenPresentation(NotificationSettingsType.Lottery,
                        snapshot, animate: !suppressResultPresentation);
                    fullscreenVoiceActive = snapshot.VoiceText is not null;
                }
                else if (fullscreen) _notificationService.CancelFullscreenPresentation(NotificationSettingsType.Lottery);
            }

            // 全屏渠道自己会播报时，跳过全局语音，避免同一句结果被读两遍。
            if (!fullscreenVoiceActive && _voiceAnnouncementService is not null && VoiceAnnouncementSettings.VoiceAnnouncementEnabled)
            {
                using (DrawExecutionTrace.Measure("lottery.voice-announcement"))
                    await _voiceAnnouncementService.SpeakPrizesAsync(drawn).ConfigureAwait(true);
            }
        }
        finally
        {
            SetDrawCommandRunning(false);
        }
    }

    /// <summary>
    ///     数字范围抽取：奖池由 <see cref="NumberTickets" /> 现场生成，不读取任何奖池档案；
    ///     指派了成员名单时，获奖成员仍由抽奖服务用同一套公平抽取挑出，并写入证明。
    /// </summary>
    private async Task StartNumberDrawCoreAsync(bool pushTutorialEvent, bool allowManualStop)
    {
        EnsureActiveProfilesMatchSelection();

        RefreshCounts();
        ResetExhaustedTemporaryRecords();
        if (TotalCount <= 0 || RemainingCount <= 0)
        {
            StatusText = SR.M_RepeatLimitExhausted;
            ShowDrawUnavailableToast(StatusText);
            return;
        }

        // 号段在抽取启动前冻结：预览动画与真正抽取必须使用同一个范围，抽的过程中不再读可观察属性。
        var rangeStart = NumberRangeStart;
        var rangeEnd = NumberRangeEnd;
        var previewPrizes = NumberTickets.CreatePrizes(rangeStart, rangeEnd);
        var count = Math.Clamp(DrawCount, 1, Math.Max(1, RemainingCount));
        var historyGroup = CurrentHistoryGroup;
        var selectionRevision = _selectionRevision;
        SetDrawCommandRunning(true);
        IReadOnlyList<FullscreenResultItem> fullscreenPool = [];
        try
        {
            if (_notificationService is not null
                && _notificationService.UsesFullscreenNotificationService(NotificationSettingsType.Lottery))
            {
                fullscreenPool = FullscreenNotificationComposer.MapPrizes(previewPrizes,
                    sourceKey: SelectedPrizeListName, isNumber: true);
                _notificationService.BeginFullscreenPresentation(
                    NotificationSettingsType.Lottery,
                    FullscreenNotificationComposer.CreateSeed(
                        NotificationSettingsType.Lottery,
                        fullscreenPool,
                        TotalCount,
                        RemainingCount,
                        SelectedPrizeListName));
            }

            if (_notificationService is not null)
                DrawTaskObserver.ObserveSideEffect(
                    () => _notificationService.BeginClassIslandLotteryAnimationAsync(
                        string.Empty,
                        previewPrizes,
                        count),
                    _logger,
                    "lottery",
                    "ClassIsland 数字抽奖预览");

            var courseName = _linkageDrawCoordinator.GetCourseName();
            // 与奖池路径一致：在提交前冻结可分配学生，否则最后一轮提交后动画帧会丢失成员信息。
            var previewStudents = IsStudentAssignmentEnabled ? GetStudentCandidates().ToList() : [];
            var drawTask = _lotteryDrawService.TryDrawNumbersAsync(new LotteryNumberDrawRequest(
                rangeStart,
                rangeEnd,
                count,
                courseName,
                AssignmentListName,
                CurrentGroupScope,
                CurrentGenderScope,
                historyGroup), CancellationToken.None);
            var previewTask = DrawTaskObserver.ObservePreviewAsync(
                ShowPreviewAsync(previewPrizes, count, previewStudents, MusicSettings.AnimationMusic, allowManualStop), _logger, "lottery");
            List<Prize> drawn;
            List<Student> assignedStudents;
            var suppressResultPresentation = false;
            try
            {
                var attempt = await drawTask.ConfigureAwait(true);
                if (selectionRevision != _selectionRevision)
                    return;
                if (attempt.Result is not { } drawResult)
                {
                    ShowDrawFailure(attempt.InsufficientStudents ? SR.M_NoRemainingStudents : SR.M_RepeatLimitExhausted);
                    return;
                }

                drawn = drawResult.Numbers.ToList();
                assignedStudents = drawResult.AssignedStudents.ToList();
                suppressResultPresentation = drawResult.SuppressPresentation;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "可验证数字抽取失败。");
                ShowDrawFailure(SR.M_DrawFailed, FAInfoBarSeverity.Error);
                return;
            }

            if (suppressResultPresentation)
                StopPreview();
            else
                await previewTask.ConfigureAwait(true);
            if (selectionRevision != _selectionRevision)
                return;
            _lastResultPrizes = BuildDisplayPrizes(drawn, assignedStudents);
            ReplaceResults(_lastResultPrizes);
            IsResultVisible = true;
            DrawExecutionTrace.MarkMilestone("result-ready");
            if (!suppressResultPresentation)
                TriggerResultAnimation();
            // 号码抽奖同样推进教学，结果先准备好再切到结果提示。
            if (pushTutorialEvent)
                IAppHost.TryGetService<IGuideService>()?.PushEvent("tut.lottery.start");
            StatusText = string.Format(SR.M_DrawnCountFormat, ResultItems.Count);
            RefreshCounts();
            ResetExhaustedTemporaryRecords();
            await _drawAudioService.TransitionToResultMusicAsync(
                MusicSettings.ResultMusic,
                MusicSettings.ResultMusicVolume, MusicSettings.ResultMusicFadeIn, MusicSettings.ResultMusicFadeOut,
                MusicSettings.AnimationMusicFadeOut).ConfigureAwait(true);
            if (selectionRevision != _selectionRevision)
                return;
            var fullscreenVoiceActive = false;
            if (_notificationService is not null)
            {
                var presentation = _lastResultPrizes.Select(p => p.Presentation!).ToArray();
                _notificationService.QueueLottery(
                    string.Empty, drawn, assignedStudents, suppressPresentation: suppressResultPresentation,
                    presentation: presentation);

                if (_notificationService.UsesFullscreenNotificationService(NotificationSettingsType.Lottery))
                {
                    var snapshot = FullscreenNotificationComposer.CreateSnapshot(NotificationSettingsType.Lottery,
                        presentation, fullscreenPool, TotalCount, RemainingCount, courseName, historyGroup, SelectedPrizeListName);
                    _notificationService.CompleteFullscreenPresentation(NotificationSettingsType.Lottery,
                        snapshot, animate: !suppressResultPresentation);
                    fullscreenVoiceActive = snapshot.VoiceText is not null;
                }
                else if (fullscreenPool.Count > 0) _notificationService.CancelFullscreenPresentation(NotificationSettingsType.Lottery);
            }

            if (!fullscreenVoiceActive && _voiceAnnouncementService is not null && VoiceAnnouncementSettings.VoiceAnnouncementEnabled)
                await _voiceAnnouncementService.SpeakPrizesAsync(drawn).ConfigureAwait(true);
        }
        finally
        {
            SetDrawCommandRunning(false);
        }
    }


    [RelayCommand(CanExecute = nameof(CanEditDrawSettings))]
    private async Task ResetDisplayAsync()
    {
        if (!_featureAvailability.IsLotteryEnabled)
            return;

        var selectionRevision = _selectionRevision;
        var request = CreateResetRequest();
        await AuthorizePageOperationAsync(request.Operations(), async () =>
        {
            if (!_featureAvailability.IsLotteryEnabled || selectionRevision != _selectionRevision)
                return;

            if (UsesPhysicalStock && !await ConfirmStockResetAsync())
                return;

            // 对话框打开期间课程绑定、名单文件或抽取模式可能已经变化，不能把确认套用到新奖池。
            if (_featureAvailability.IsLotteryEnabled && selectionRevision == _selectionRevision)
                ResetRound(request.Behavior, showToast: true);
        }, onBlocked: ShowDrawAuthorizationNotice);
    }

    private async Task<bool> ConfirmStockResetAsync()
    {
        try
        {
            if (App.Current?.GetRootWindow() is not { } owner)
                return false;

            var message = string.Format(SR.ResourceManager.GetString("M_RestoreStock", SR.Culture)!, SelectedPrizeListName);
            if (IsStudentAssignmentEnabled)
                message += "\n" + string.Format(SR.ResourceManager.GetString("M_ResetRecipients", SR.Culture)!, AssignmentListName);
            var result = await new FAContentDialog
            {
                Title = SR.C_Reset,
                Content = message,
                PrimaryButtonText = SR.ResourceManager.GetString("C_RestoreStock", SR.Culture),
                CloseButtonText = SR.ResourceManager.GetString("C_Cancel", SR.Culture),
                DefaultButton = FAContentDialogButton.Close
            }.ShowAsync(owner);
            return result == FAContentDialogResult.Primary;
        }
        catch (InvalidOperationException exception)
        {
            _logger.LogWarning(exception, "无法显示恢复奖池库存确认框，已取消重置。");
            return false;
        }
    }

    /// <summary>远程重置的非交互闸门：需要本机验证时返回拒绝。</summary>
    public RemoteDrawOutcome? EvaluateRemoteReset() =>
        CanEditDrawSettings
            ? ControlDrawGateRejections.From(_linkageDrawCoordinator.EvaluateGate(SecurityOperation.LotteryReset))
            : RemoteDrawOutcome.Busy();

    /// <summary>
    ///     集控远程重置的**展示态**清理：抽奖页回到"还没抽过"的样子，不弹任何验证框。
    /// </summary>
    /// <remarks>
    ///     复用 <see cref="ClearPresentation" />（清结果区、清 <c>_lastResultPrizes</c>、隐藏结果、
    ///     刷新奖池剩余/候选计数），而不是只清临时记录——数据清了但页面上还挂着上一次的奖品，
    ///     看起来就是重置没生效。
    /// </remarks>
    public void ResetRemotePresentation() => ClearPresentation();

    private DrawResetRequest CreateResetRequest() => DrawResetRequest.Create(SecurityOperation.LotteryReset,
        IsNumberPrizeMode, Config.EffectiveRandomNumberSettings.ResetBehavior);

    private void ResetRound(RandomNumberResetBehavior behavior = RandomNumberResetBehavior.TemporaryOnly, bool showToast = false)
    {
        if (IsNumberPrizeMode)
            _lotteryDrawService.ResetNumbers(
                AssignmentListName,
                CurrentGroupScope,
                CurrentGenderScope,
                behavior);
        else
            _lotteryDrawService.Reset(
                AssignmentListName,
                CurrentGroupScope,
                CurrentGenderScope, IsGroupDraw, SelectedPrizeListName);
        ClearPresentation();
        StatusText = SR.M_ResetDone;
        if (showToast)
            MainView.ShowSuccessToast(StatusText);
    }

    // 集控按命令指定的奖池完成了数据重置；此处不得再重置本页另一个奖池或名单。
    private void ClearPresentation()
    {
        ClearResults();
        RefreshCounts();
    }

    private void ClearResults()
    {
        _selectionRevision++;
        if (_isDrawCommandRunning)
        {
            StopPreview();
            _notificationService?.CancelFullscreenPresentation(NotificationSettingsType.Lottery);
        }
        _lastResultPrizes.Clear();
        ResultItems.Clear();
        IsResultVisible = false;
        StatusText = SR.M_Ready;
    }

    private void ShowDrawFailure(string message, FAInfoBarSeverity severity = FAInfoBarSeverity.Warning)
    {
        ClearResults();
        StatusText = message;
        ShowDrawUnavailableToast(message, severity);
        RefreshCounts();
    }

    internal RemoteDrawOutcome ProtocolStartRejection() =>
        ControlDrawGateRejections.From(_linkageDrawCoordinator.EvaluateGate(
            [SecurityOperation.LotteryStart, SecurityOperation.LinkageAction]))
        ?? RemoteDrawOutcome.Denied("local_verification_required");

    public async Task<bool> StartProtocolDrawAsync(bool protectLinkage = false)
    {
        if (!_featureAvailability.IsLotteryEnabled)
            return false;

        var started = false;
        var authorized = await AuthorizePageOperationAsync(
            protectLinkage ? [SecurityOperation.LotteryStart, SecurityOperation.LinkageAction] : [SecurityOperation.LotteryStart],
            () =>
            {
                if (!_featureAvailability.IsLotteryEnabled)
                    return Task.CompletedTask;

                started = true;
                _ = StartDrawCoreAsync();
                return Task.CompletedTask;
            });
        return authorized && started;
    }

    public Task ToggleDrawFromShortcutAsync() => StartDrawFromSourceAsync(pushTutorialEvent: false);

    /// <summary>
    ///     集控 / 手机端远程抽奖：在指定奖池抽一次，结果留在这一页上给课堂看。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         与远程点名是同一条路子（<see cref="RollCallPageViewModel.StartRemoteDrawAsync" />）：
    ///         走本页既有的抽取与事务提交路径，远程只是"替老师按了按钮"，不是第二条抽取实现。
    ///         差别只在奖池与数量：奖品没有性别/分组，载荷里带这两个字段的请求早在解析阶段就被拒了。
    ///     </para>
    ///     <para>
    ///         奖池存在性与候选数用 <see cref="IProfileCatalogManager.LoadPrizeList" /> 判定：
    ///         它读的是**不切换活动档案**的快照，因此"奖池不存在/池里没有可抽的奖品"这些拒绝
    ///         不会在拒绝之前先把教室机的页面切到别的奖池上。
    ///     </para>
    ///     <para>
    ///         数量先按奖池候选数校验一次，切过来之后再按**本机当前的剩余库存**校验一次：
    ///         前者是"这个池子一共才 3 个奖品，你要 5 个"，后者是"这一轮已经抽掉 2 个，只剩 1 个"，
    ///         管理员看到的越界上界必须是后者——否则他会以为还能再抽，实际抽不动。
    ///     </para>
    ///     <para>
    ///         本机没开启抽奖功能时直接拒绝（<c>draw_denied</c> + <c>lottery_disabled</c>）：
    ///         那台机器上连抽奖页都不存在，远程替它抽一次只会得到一个教室里的意外。
    ///     </para>
    /// </remarks>
    public async Task<RemoteDrawOutcome> StartRemoteDrawAsync(
        ControlDrawTriggerRequest request,
        CancellationToken cancellationToken = default,
        bool allowInteractiveVerification = false)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_featureAvailability.IsLotteryEnabled)
            return RemoteDrawOutcome.Denied("lottery_disabled");

        SecurityOperation[] operations = [SecurityOperation.LotteryStart, SecurityOperation.LinkageAction];
        var gate = _linkageDrawCoordinator.EvaluateGate(operations);
        if (gate == LinkageDrawGate.RequiresLocalVerification && allowInteractiveVerification)
            gate = LinkageDrawGate.Allowed;
        if (ControlDrawGateRejections.From(gate) is { } rejection)
            return rejection;

        if (!CanEditDrawSettings)
            return RemoteDrawOutcome.Busy();

        RefreshPrizeLists();
        var poolName = request.ListName ?? SelectedPrizeListName;
        if (string.IsNullOrWhiteSpace(poolName) || !PrizeListNames.Contains(poolName))
            return RemoteDrawOutcome.Invalid("invalid_value:list_name:not_found");

        var prizes = _profileCatalogManager.LoadPrizeList(poolName)?.Prizes;
        if (!ControlDrawConditions.TryResolvePrizes(prizes, request, out _, out var reason))
            return RemoteDrawOutcome.Invalid(reason);

        // 发放对象范围（v1 条件集里的第二个维度）：奖品没有性别/分组，但"发给哪个范围的学生"有。
        // 名单存在性用不切换活动档案的快照判定；范围筛选沿用与点名同一条规则。
        StudentList? recipientList = null;
        if (request.Conditions is { StudentList: { } studentListName } conditions)
        {
            recipientList = _profileCatalogManager.LoadStudentList(studentListName);
            if (!ControlDrawConditions.TryResolveRecipients(
                    recipientList?.Students, conditions, out _, out var recipientReason))
                return RemoteDrawOutcome.Invalid(recipientReason);
        }

        // 切换页面选择与共享档案：抽取用的候选池取自共享档案，只改页面选择会抽到上一次的奖池。
        if (string.Equals(SelectedPrizeListName, poolName, StringComparison.Ordinal))
            _profileService.LoadPrizeProfile(poolName);
        else
            SelectedPrizeListName = poolName;

        // 先切发放对象与范围，再算数量：MaximumDrawCount 与候选池都跟着当前选择走。
        if (request.Conditions is { StudentList: { } assignmentList } assignmentConditions)
        {
            if (!string.Equals(SelectedStudentListName, assignmentList, StringComparison.Ordinal))
                SelectedStudentListName = assignmentList;

            SelectedGroup = assignmentConditions.Group ?? AllGroupsOption;
            SelectedGender = assignmentConditions.Gender ?? AllGendersOption;
        }

        RefreshCounts();

        var requestedCount = request.Count ?? 1;
        if (requestedCount > MaximumDrawCount)
            return RemoteDrawOutcome.Invalid($"invalid_value:count:out_of_range:1..{MaximumDrawCount}");

        DrawCount = requestedCount;

        if (!CanStartDraw)
            return RemoteDrawOutcome.Invalid("invalid_value:list_name:no_candidate");

        // 抽完才换引用：失败路径不清空上一轮结果，因此不能用"结果非空"判断这次是否成功。
        var previousResult = _lastResultPrizes;
        var authorized = await AuthorizePageOperationAsync(operations, () => StartDrawCoreAsync(allowManualStop: false), cancellationToken)
            .ConfigureAwait(true);

        if (!authorized)
            return allowInteractiveVerification ? ProtocolStartRejection() : RemoteDrawOutcome.Denied("local_verification_required");

        if (ReferenceEquals(previousResult, _lastResultPrizes) || _lastResultPrizes.Count == 0)
            return RemoteDrawOutcome.Denied("no_candidate");

        return RemoteDrawOutcome.DrawnFrom(
            ControlDrawnMembers.FromPrizes(_lastResultPrizes.Select(static prize => prize.Prize)),
            poolName);
    }

    public async Task<bool> ResetProtocolDrawAsync(bool protectLinkage = false)
    {
        if (!_featureAvailability.IsLotteryEnabled)
            return false;

        var reset = false;
        var request = CreateResetRequest();
        var authorized = await AuthorizePageOperationAsync(request.Operations(protectLinkage),
            () =>
            {
                if (!_featureAvailability.IsLotteryEnabled)
                    return Task.CompletedTask;

                reset = true;
                ResetRound(request.Behavior, showToast: true);
                return Task.CompletedTask;
            });
        return authorized && reset;
    }

    public void StopProtocolDraw()
    {
        if (_featureAvailability.IsLotteryEnabled)
            StopPreview();
    }

    public void RefreshPrizeLists()
    {
        if (_isRefreshingLists)
            return;

        _isRefreshingLists = true;
        try
        {
            var previousName = SelectedPrizeListName;
            PrizeListNames.Clear();
            // 首项永远是本地化的「不使用名单」：选中它即进入数字范围抽取，既不是奖池文件也不是活动档案。
            PrizeListNames.Add(NoListOption);
            foreach (var name in _profileCatalogManager.GetPrizeListNames())
                PrizeListNames.Add(name);

            var selected = ResolvePrizeListSelection(previousName);

            // 后台刷新（列表文件 watcher）会先清空下拉项，TwoWay 绑定把选中项回写成空值，
            // 随后又原样恢复为刷新前的选择；这种「假变化」不得把共享档案切回本页选中项，
            // 否则会打断闪抽等其它会话已切好的名单。仅当解析结果确实不同于刷新前（名单被删/改名等）
            // 或用户主动选择时才切换共享档案。
            _isApplyingSelectionRefresh = selected == previousName;
            try
            {
                SelectedPrizeListName = selected;
            }
            finally
            {
                _isApplyingSelectionRefresh = false;
            }

            NotifyNumberPrizeModeChanged();
        }
        finally
        {
            _isRefreshingLists = false;
        }
    }

    /// <summary>
    ///     解析刷新后应选中的奖池：没有真实奖池、或所有奖池都抽不出奖品时落到「不使用名单」，
    ///     否则沿用本页旧选择 → 配置的默认奖池（哨兵等于「不使用名单」）→ 第一个真实奖池。
    /// </summary>
    /// <remarks>
    ///     「有没有可抽奖品」用 <see cref="IProfileCatalogManager.LoadPrizeList" /> 的快照判断，
    ///     它不切换活动档案：刷新下拉框不能顺手把教室机上正在用的奖池换掉。
    /// </remarks>
    private string ResolvePrizeListSelection(string previousName)
    {
        var realNames = PrizeListNames.Skip(1).ToList();
        if (realNames.Count == 0 || !HasDrawablePrize())
            return NoListOption;

        var defaultPool = Config.LotterySettings.DefaultPool;
        // 旧配置里没有「默认奖池」时，出现可抽的真实奖池后自动把第一份设为默认并持久化：
        // 空串才代表「从未设置」，哨兵「不使用名单」是用户明确选择，必须保留。
        if (string.IsNullOrEmpty(defaultPool))
        {
            defaultPool = realNames[0];
            Config.LotterySettings.DefaultPool = defaultPool;
            _configHandler.Save();
        }

        if (PrizeListNames.Contains(previousName))
            return previousName;

        if (RosterSelection.IsNone(defaultPool))
            return NoListOption;
        if (PrizeListNames.Contains(defaultPool))
            return defaultPool;

        return realNames[0];
    }

    private void ApplyCourseBinding()
    {
        var mappedList = _courseRosterMapping?.ResolvePrizeList();
        var configuredList = Config.LotterySettings.DefaultPool;
        var selected = !string.IsNullOrWhiteSpace(mappedList) && PrizeListNames.Contains(mappedList)
            ? mappedList
            : RosterSelection.IsNone(configuredList) ? NoListOption : configuredList;
        if (!PrizeListNames.Contains(selected) || SelectedPrizeListName == selected)
            return;

        _isApplyingCourseBinding = true;
        try
        {
            SelectedPrizeListName = selected;
        }
        finally
        {
            _isApplyingCourseBinding = false;
        }
    }

    private void CourseRosterSelectionChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        RefreshPrizeLists();
        ApplyCourseBinding();
        RefreshCounts();
    });

    private bool HasDrawablePrize()
    {
        foreach (var name in _profileCatalogManager.GetPrizeListNames())
        {
            var prizeList = _profileCatalogManager.LoadPrizeList(name);
            if (prizeList?.Prizes.Any(static prize => prize.IsCandidate) == true)
                return true;
        }

        return false;
    }

    public void RefreshStudentLists()
    {
        var previousName = SelectedStudentListName;
        StudentListNames.Clear();
        StudentListNames.Add(NoStudentOption);

        foreach (var name in _profileCatalogManager.GetStudentListNames())
            StudentListNames.Add(name);

        var selected = StudentListNames.Contains(previousName) ? previousName : NoStudentOption;
        // 同 RollCall：刷新期间下拉框回写的空值恢复不算真实选择变化，不切换共享档案。
        _isApplyingSelectionRefresh = selected == previousName;
        try
        {
            SelectedStudentListName = selected;
        }
        finally
        {
            _isApplyingSelectionRefresh = false;
        }
        RefreshFilterOptions();
    }

    /// <summary>Refreshes the shared draw session after profile mutations made by settings or import flows.</summary>
    public void RefreshAfterProfileChange()
    {
        RefreshPrizeLists();
        RefreshStudentLists();
        RefreshCounts();
    }

    public void ClearTemporaryRecords()
    {
        if (ResetDisplayCommand.CanExecute(null))
            ResetDisplayCommand.Execute(null);
    }

    private void PrizeListNamesOnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(PrizeListNames));
    }

    private void StudentListNamesOnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(StudentListNames));
    }

    private FileSystemWatcher CreatePrizeListWatcher()
    {
        var watcher = new FileSystemWatcher(Utils.GetDirectoryPath("list"), "*")
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime
        };

        watcher.Created += PrizeListFiles_OnChanged;
        watcher.Deleted += PrizeListFiles_OnChanged;
        watcher.Renamed += PrizeListFiles_OnChanged;
        watcher.Changed += PrizeListFiles_OnChanged;
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    private void PrizeListFiles_OnChanged(object? sender, FileSystemEventArgs e)
    {
        if (!IsRosterFileEvent(e))
            return;
        QueuePrizeListRefresh();
    }

    private static bool IsRosterFileEvent(FileSystemEventArgs e) =>
        e.Name is { } name &&
        (name.Equals($"lottery{Utils.RosterDatabaseExtension}", StringComparison.OrdinalIgnoreCase) ||
         name.EndsWith(Utils.RosterDatabaseExtension, StringComparison.OrdinalIgnoreCase) ||
         name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) &&
        !name.EndsWith(Utils.RosterLegacyBackupExtension, StringComparison.OrdinalIgnoreCase) &&
        !name.EndsWith(Utils.RosterDatabaseMigratedExtension, StringComparison.OrdinalIgnoreCase);

    private void QueuePrizeListRefresh()
    {
        if (_prizeListDebouncer != null)
        {
            _prizeListDebouncer.Notify();
            return;
        }

        if (_isPrizeListRefreshQueued)
            return;

        _isPrizeListRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _isPrizeListRefreshQueued = false;
            RefreshAfterPrizeListFileChange();
        });
    }

    private void RefreshAfterPrizeListFileChange()
    {
        RefreshPrizeLists();
        RefreshCounts();
    }

    private FileSystemWatcher CreateStudentListWatcher()
    {
        var watcher = new FileSystemWatcher(Utils.GetDirectoryPath("list"), "*")
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime
        };

        watcher.Created += StudentListFiles_OnChanged;
        watcher.Deleted += StudentListFiles_OnChanged;
        watcher.Renamed += StudentListFiles_OnChanged;
        watcher.Changed += StudentListFiles_OnChanged;
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    private void StudentListFiles_OnChanged(object? sender, FileSystemEventArgs e)
    {
        if (!IsRosterFileEvent(e))
            return;
        QueueStudentListRefresh();
    }

    private void QueueStudentListRefresh()
    {
        if (_studentListDebouncer != null)
        {
            _studentListDebouncer.Notify();
            return;
        }

        if (_isStudentListRefreshQueued)
            return;

        _isStudentListRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _isStudentListRefreshQueued = false;
            RefreshAfterStudentListFileChange();
        });
    }

    private void RefreshAfterStudentListFileChange()
    {
        RefreshStudentLists();
        RefreshCounts();
    }

    public void RefreshRemainingList()
    {
        if (IsNumberPrizeMode)
            RefreshNumberRemainingList();
        else
            RefreshRemainingList(GetSelectedSnapshot().Progress);
    }

    private LotteryDrawSnapshot GetSelectedSnapshot() => _lotteryDrawService.GetSnapshot(
        AssignmentListName, CurrentGroupScope, CurrentGenderScope,
        _linkageDrawCoordinator.GetCourseName(), SelectedPrizeListName);

    private void RefreshCounts()
    {
        if (IsNumberPrizeMode)
        {
            // 数字奖池的库存来自抽奖服务：重复上限、按数量扣减等规则必须与真正抽取完全一致。
            var snapshot = _lotteryDrawService.GetNumberSnapshot(NumberRangeStart, NumberRangeEnd);
            TotalCount = snapshot.TotalCount;
            RemainingCount = snapshot.RemainingCount;
            DrawCount = Math.Clamp(DrawCount, 1, MaximumDrawCount);
            RefreshNumberRemainingList(snapshot.Progress);
        }
        else
        {
            var snapshot = GetSelectedSnapshot();
            TotalCount = snapshot.TotalCount;
            RemainingCount = snapshot.RemainingCount;
            DrawCount = Math.Clamp(DrawCount, 1, MaximumDrawCount);
            RefreshRemainingList(snapshot.Progress);
        }

        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(RemainingCount));
        OnPropertyChanged(nameof(MaximumDrawCount));
        OnPropertyChanged(nameof(CountSummary));
        OnPropertyChanged(nameof(CanStartDraw));
        OnPropertyChanged(nameof(DrawUnavailableMessage));
        OnPropertyChanged(nameof(IsDrawUnavailableNoticeVisible));
        OnPropertyChanged(nameof(CanDecreaseCount));
        OnPropertyChanged(nameof(CanIncreaseCount));
    }

    /// <summary>
    ///     数字奖池的剩余列表：每个数字就是一件单件库存，展示文本直接用数字本身。
    /// </summary>
    private void RefreshNumberRemainingList()
    {
        RefreshNumberRemainingList(_lotteryDrawService.GetNumberSnapshot(NumberRangeStart, NumberRangeEnd).Progress);
    }

    private void RefreshNumberRemainingList(IReadOnlyList<LotteryPrizeProgress> progress)
    {
        RemainingItems.Clear();
        foreach (var item in progress)
        {
            RemainingItems.Add(new LotteryRemainingItem(
                item.Prize.Name, item.Prize.Id, item.Prize.Name, item.Prize.Tags,
                item.RemainingCount, item.DrawnCount));
        }
    }

    private void RefreshRemainingList(IReadOnlyList<LotteryPrizeProgress> progress)
    {
        var prizes = progress.Select(item => item.Prize).ToList();
        var displayIds = GetPrizeDisplayIds(prizes);
        RemainingItems.Clear();
        foreach (var item in progress)
        {
            var displayId = displayIds.GetValueOrDefault(ProfileRecordIdentity.EnsureRecordId(item.Prize), 1);
            RemainingItems.Add(CreateRemainingItem(item, displayId));
        }
    }

    private IEnumerable<Prize> GetCurrentPrizes()
    {
        return IsNumberPrizeMode ? [] : _lotteryDrawService.GetPoolPrizes(SelectedPrizeListName);
    }

    private LotteryRemainingItem CreateRemainingItem(LotteryPrizeProgress progress, int displayId)
    {
        var prize = progress.Prize;
        return new LotteryRemainingItem(
            FormatPrize(prize, displayId), prize.Id, prize.Name, prize.Tags,
            progress.RemainingCount, progress.DrawnCount);
    }

    private async Task ShowPreviewAsync(
        IReadOnlyList<Prize> prizes,
        int count,
        IReadOnlyList<Student> studentCandidates,
        string animationMusic,
        bool allowManualStop)
    {
        if ((Config.EffectiveLotterySettings.OverrideDisplaySettings && Config.EffectiveLotterySettings.LotteryShowRandom < 0)
            || AnimationSettings.Animation == AnimationMode.NoAnimation)
            return;

        // 动画与真正抽取并行执行，抽取提交会实时更新临时记录；这里使用调用方在 DrawAsync 启动前
        // 冻结的学生候选池，动画全程保持一致（与点名页动画使用冻结候选的语义一致）。
        var previewCts = new CancellationTokenSource();
        _previewCts = previewCts;
        var token = previewCts.Token;
        var iterations = allowManualStop && AnimationSettings.Animation == AnimationMode.ManualStop
            ? int.MaxValue
            : Math.Clamp(AnimationSettings.AutoplayCount, 1, 999);
        var delay = PreviewAnimationDuration;

        IsDrawing = true;
        try
        {
            await _drawAudioService.StartAnimationMusicAsync(
                animationMusic,
                MusicSettings.AnimationMusicVolume,
                MusicSettings.AnimationMusicFadeIn, MusicSettings.AnimationMusicLoop).ConfigureAwait(true);
            if (token.IsCancellationRequested)
                return;

            for (var i = 0; i < iterations && !token.IsCancellationRequested; i++)
            {
                ReplaceResults(BuildDisplayPrizes(
                    prizes.OrderBy(_ => Random.Shared.Next()).Take(count).ToList(),
                    GetRandomAssignedStudents(count, studentCandidates)));
                IsResultVisible = true;
                TriggerPreviewAnimation();
                StatusText = SR.M_Drawing;
                try
                {
                    await Task.Delay(delay, token).ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_previewCts, previewCts))
            {
                _previewCts = null;
                IsDrawing = false;
            }

            previewCts.Dispose();
        }
    }

    private void StopPreview()
    {
        var previewCts = _previewCts;
        _previewCts = null;
        if (previewCts is not null)
        {
            previewCts.Cancel();
            IsDrawing = false;
            _ = _drawAudioService.StopAnimationMusicAsync(0, immediate: true);
        }
    }

    private void SetDrawCommandRunning(bool value)
    {
        if (_isDrawCommandRunning == value)
            return;

        _isDrawCommandRunning = value;
        NotifyDrawAvailability();
    }

    private async Task<bool> AuthorizePageOperationAsync(
        IReadOnlyCollection<SecurityOperation> operations,
        Func<Task> action,
        CancellationToken cancellationToken = default,
        Action<LinkageDrawGate, string?>? onBlocked = null)
    {
        if (!CanEditDrawSettings)
            return false;

        _isAuthorizing = true;
        NotifyDrawAvailability();
        try
        {
            return await _linkageDrawCoordinator.AuthorizeAsync(operations, action, cancellationToken, onBlocked);
        }
        finally
        {
            _isAuthorizing = false;
            NotifyDrawAvailability();
        }
    }

    private void NotifyDrawAvailability()
    {
        OnPropertyChanged(nameof(CanEditDrawSettings));
        OnPropertyChanged(nameof(CanDecreaseCount));
        OnPropertyChanged(nameof(CanIncreaseCount));
        ResetDisplayCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanStartDraw));
        OnPropertyChanged(nameof(DrawUnavailableMessage));
        OnPropertyChanged(nameof(IsDrawUnavailableNoticeVisible));
    }

    private void ShowDrawAuthorizationNotice(LinkageDrawGate gate, string? detail)
    {
        var message = gate switch
        {
            LinkageDrawGate.BlockedByClassTime => detail ?? SR.M_DrawAuthorizationDenied,
            LinkageDrawGate.BlockedByRemoteLock => SR.M_DrawLocked,
            _ => SR.M_DrawAuthorizationDenied
        };
        MainView.ShowToast(message, FAInfoBarSeverity.Warning);
    }

    private static void ShowDrawUnavailableToast(string message, FAInfoBarSeverity severity = FAInfoBarSeverity.Warning)
    {
        if (!string.IsNullOrWhiteSpace(message))
            MainView.ShowToast(message, severity);
    }

    private void TriggerPreviewAnimation()
    {
        PreviewAnimationRevision++;
    }

    /// <summary>Temporarily aligns the visible prize-pool selector and counters with a proof playback.</summary>
    public IDisposable BeginProofPlayback(string? rosterName, int candidateCount, int resultCount)
    {
        var state = new ProofPlaybackDisplayState(
            this,
            SelectedPrizeListName,
            DrawCount,
            TotalCount,
            RemainingCount);

        _isApplyingProofPlaybackState = true;
        try
        {
            if (!string.IsNullOrWhiteSpace(rosterName) && PrizeListNames.Contains(rosterName))
                SelectedPrizeListName = rosterName;

            DrawCount = Math.Clamp(resultCount, 1, Math.Max(1, candidateCount));
        }
        finally
        {
            _isApplyingProofPlaybackState = false;
        }

        TotalCount = Math.Max(0, candidateCount);
        RemainingCount = TotalCount;
        NotifyProofPlaybackDisplayState();
        return state;
    }

    private void NotifyProofPlaybackDisplayState()
    {
        OnPropertyChanged(nameof(SelectedPrizeListName));
        OnPropertyChanged(nameof(IsNumberPrizeMode));
        OnPropertyChanged(nameof(IsRemainingListVisible));
        OnPropertyChanged(nameof(DrawCount));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(RemainingCount));
        OnPropertyChanged(nameof(CountSummary));
        OnPropertyChanged(nameof(MaximumDrawCount));
        OnPropertyChanged(nameof(CanDecreaseCount));
        OnPropertyChanged(nameof(CanIncreaseCount));
        OnPropertyChanged(nameof(CanStartDraw));
    }

    private sealed class ProofPlaybackDisplayState(
        LotteryPageViewModel owner,
        string selectedPrizeListName,
        int drawCount,
        int totalCount,
        int remainingCount) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            owner._isApplyingProofPlaybackState = true;
            try
            {
                owner.SelectedPrizeListName = selectedPrizeListName;
                owner.DrawCount = drawCount;
            }
            finally
            {
                owner._isApplyingProofPlaybackState = false;
            }

            owner.TotalCount = totalCount;
            owner.RemainingCount = remainingCount;
            owner.NotifyProofPlaybackDisplayState();
        }
    }

    /// <summary>Replays a stored proof directly in the lottery page without consuming inventory or writing history.</summary>
    public async Task PlayProofPlaybackAsync(
        IReadOnlyList<ProofPlaybackCandidate> candidates,
        IReadOnlyList<ProofPlaybackResult> results,
        CancellationToken cancellationToken,
        IReadOnlyList<IReadOnlyList<int>>? playbackFrames = null)
    {
        IsDrawing = true;
        try
        {
            var pool = candidates.Where(IsPlayableCandidate).ToArray();
            var playbackCount = Math.Max(1, results.Count);
            var recordedFrames = ResolveRecordedFrames(candidates, playbackFrames, playbackCount);
            for (var iteration = 0; iteration < 16; iteration++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (recordedFrames is not null)
                {
                    ReplaceResults(recordedFrames[iteration]
                        .Select(index => CreatePlaybackPrize(candidates[index]))
                        .ToArray());
                }
                else
                {
                    var offset = pool.Length == 0 ? 0 : iteration % pool.Length;
                    var frame = pool.Length == 0
                        ? results.Take(playbackCount).Select(CreatePlaybackPrize).ToArray()
                        : pool.Skip(offset).Concat(pool.Take(offset)).Take(playbackCount)
                            .Select(CreatePlaybackPrize).ToArray();
                    ReplaceResults(frame);
                }

                IsResultVisible = true;
                TriggerPreviewAnimation();
                await Task.Delay(90, cancellationToken).ConfigureAwait(true);
            }

            ReplaceResults(results.Take(playbackCount).Select(CreatePlaybackPrize).ToArray());
            IsResultVisible = true;
            RemainingCount = Math.Max(0, pool.Length - results.Count);
            OnPropertyChanged(nameof(RemainingCount));
            OnPropertyChanged(nameof(CountSummary));
            TriggerResultAnimation();
        }
        finally
        {
            IsDrawing = false;
        }
    }

    /// <summary>
    ///     Accepts the proof's recorded spin frames only when they are fully usable: exactly the playback
    ///     frame count, every index inside the candidate list, and every frame at the playback count —
    ///     otherwise the playback falls back to deriving the rotation locally (pre-recording proofs).
    /// </summary>
    private static IReadOnlyList<IReadOnlyList<int>>? ResolveRecordedFrames(
        IReadOnlyList<ProofPlaybackCandidate> candidates,
        IReadOnlyList<IReadOnlyList<int>>? playbackFrames,
        int playbackCount)
    {
        if (playbackFrames is null || playbackFrames.Count == 0 || candidates.Count == 0)
            return null;

        return playbackFrames.All(frame =>
            frame.Count == playbackCount &&
            frame.All(index => index >= 0 && index < candidates.Count))
            ? playbackFrames
            : null;
    }

    private static bool IsPlayableCandidate(ProofPlaybackCandidate candidate) =>
        !string.IsNullOrWhiteSpace(candidate.Id) || !string.IsNullOrWhiteSpace(candidate.Name);

    private static LotteryDisplayPrize CreatePlaybackPrize(ProofPlaybackCandidate candidate) =>
        CreatePlaybackPrize(candidate.RecordId, candidate.Id, candidate.Name);

    private static LotteryDisplayPrize CreatePlaybackPrize(ProofPlaybackResult result) =>
        CreatePlaybackPrize(result.RecordId, result.Id, result.Name);

    /// <summary>
    ///     Rebuilds the played-back prize from the proof's own fields. The displayed text stays the prize name
    ///     (falling back to its number) because a lottery result is a prize list, not the "number + name" format
    ///     of the point-call page, and the leading sequence number belongs to the current pool, not to the proof.
    /// </summary>
    private static LotteryDisplayPrize CreatePlaybackPrize(Guid recordId, string id, string name)
    {
        var prize = new Prize { RecordId = recordId, Id = id, Name = name };
        return new LotteryDisplayPrize(prize, string.IsNullOrWhiteSpace(name) ? id : name, string.Empty);
    }

    private void ReplaceResults(IReadOnlyList<LotteryDisplayPrize> prizes)
    {
        ResultItems.Clear();
        foreach (var prize in prizes)
            ResultItems.Add(CreateResultItem(prize));
    }

    private void TriggerResultAnimation()
    {
        ResultAnimationRevision++;
    }

    private LotteryResultItem CreateResultItem(LotteryDisplayPrize item)
    {
        var prize = item.Prize;
        var content = item.Presentation is null || item.NumberTicket ? ResultContent.Name
            : ResultPresentation.Resolve(Config, NotificationSettingsType.Lottery);
        var showImage = content.HasFlag(ResultContent.Image);
        var display = item.Presentation is null || item.NumberTicket ? item.DisplayText
            : FullscreenNotificationComposer.FormatItem(item.Presentation, content);
        var accentBrush = ResolveAccentBrush();
        return new LotteryResultItem(
            display,
            item.Tags,
            ResultDisplayHints.ShowTags(content, display, item.Tags),
            accentBrush,
            DrawColorHelper.ResolveTextBrush(accentBrush, Config.Appearance.Theme),
            DisplaySettings.ShowWeightTransparency,
            $"权重 {prize.Weight:0.##}",
            showImage ? BuildImage(prize) : null,
            showImage,
            LotteryImagePosition,
            AvatarInitialResolver.Resolve(prize.Name, prize.Id),
            LotteryImageSize);
    }

    private List<LotteryDisplayPrize> BuildDisplayPrizes(IReadOnlyList<Prize> prizes, IReadOnlyList<Student> assignedStudents)
    {
        var displayIds = GetPrizeDisplayIds();
        var presentation = FullscreenNotificationComposer.MapPrizes(prizes, assignedStudents,
            IsGroupDraw, SelectedPrizeListName, isNumber: IsNumberPrizeMode);
        List<LotteryDisplayPrize> result = [];
        for (var i = 0; i < prizes.Count; i++)
        {
            var prize = prizes[i];
            var student = i < assignedStudents.Count ? assignedStudents[i] : null;
            var displayId = displayIds.GetValueOrDefault(ProfileRecordIdentity.EnsureRecordId(prize), i + 1);
            var title = student is null ? FormatPrize(prize, displayId) : FormatAssignedPrize(prize, student, displayId);
            result.Add(new LotteryDisplayPrize(prize, title, prize.Tags)
            {
                Presentation = presentation[i], NumberTicket = IsNumberPrizeMode
            });
        }

        return result;
    }

    private Dictionary<string, int> GetPrizeDisplayIds(IEnumerable<Prize>? source = null)
    {
        Dictionary<string, int> displayIds = [];
        foreach (var (prize, index) in (source ?? GetCurrentPrizes())
                     .OrderForList()
                     .Select((prize, index) => (prize, index)))
            displayIds.TryAdd(ProfileRecordIdentity.EnsureRecordId(prize), index + 1);

        return displayIds;
    }

    private List<Student> GetRandomAssignedStudents(int count, IReadOnlyList<Student> candidates)
    {
        if (count <= 0 || candidates.Count == 0)
            return [];

        return candidates.OrderBy(_ => Random.Shared.Next()).Take(Math.Min(count, candidates.Count)).ToList();
    }

    private IEnumerable<Student> GetStudentCandidates()
    {
        if (!IsStudentAssignmentEnabled)
            return [];

        if (IsNumberPrizeMode)
            return _lotteryDrawService.GetEligibleStudents(AssignmentListName, CurrentGroupScope, CurrentGenderScope);

        if (IsGroupDraw)
            return _lotteryDrawService.GetEligibleGroups(
                    CurrentGenderScope, _linkageDrawCoordinator.GetCourseName(), AssignmentListName, SelectedPrizeListName)
                .Select(group => GroupDrawCandidates.SampleMember(group, new CryptoRandomSource())
                    ?? new Student { Group = group.Name, Name = group.Name });

        return GetSelectedSnapshot().EligibleStudents;
    }

    private bool ResetExhaustedTemporaryRecords()
    {
        var reset = _lotteryDrawService.ResetExhaustedTemporaryRecords(
            AssignmentListName,
            CurrentGroupScope,
            CurrentGenderScope,
            IsStudentAssignmentEnabled,
            IsGroupDraw,
            IsNumberPrizeMode,
            NumberRangeStart,
            NumberRangeEnd,
            _linkageDrawCoordinator.GetCourseName(),
            SelectedPrizeListName);

        if (!reset)
            return false;

        RefreshCounts();
        MainView.ShowSuccessToast(SR.M_AutoResetDone);
        return true;
    }

    /// <summary>
    ///     只读预览和计数使用页面选择；实际抽取的历史写入依赖活动档案，提交前需对齐。
    /// </summary>
    private void EnsureActiveProfilesMatchSelection()
    {
        if (!IsNumberPrizeMode
            && !string.IsNullOrWhiteSpace(SelectedPrizeListName)
            && !string.Equals(_profileService.PrizeListConfig?.Name, SelectedPrizeListName, StringComparison.Ordinal))
        {
            _lotteryDrawService.SwitchPrizePool(SelectedPrizeListName, persistAsDefault: false);
        }

        if (IsStudentAssignmentEnabled
            && !string.IsNullOrWhiteSpace(SelectedStudentListName)
            && !string.Equals(_profileService.StudentListConfig?.Name, SelectedStudentListName, StringComparison.Ordinal))
        {
            _lotteryDrawService.SwitchStudentList(SelectedStudentListName, persistAsDefault: false);
        }
    }

    private void RefreshFilterOptions()
    {
        var students = _lotteryDrawService.GetStudentPoolCandidates(AssignmentListName, string.Empty, string.Empty);
        var group = SelectedGroup;
        var gender = SelectedGender;
        // TwoWay 下拉框在清空选项时会短暂回写空值；刷新同一份名单不应丢失筛选或抽奖结果。
        _isRefreshingFilters = true;
        try
        {
            ReplaceOptions(GroupOptions, AllGroupsOption, students.Select(student => student.Group));
            GroupOptions.Insert(1, DrawGroupsOption);
            ReplaceOptions(GenderOptions, AllGendersOption, students.Select(student => student.Gender));
            SelectedGroup = GroupOptions.Contains(group) ? group : AllGroupsOption;
            SelectedGender = GenderOptions.Contains(gender) ? gender : AllGendersOption;
        }
        finally
        {
            _isRefreshingFilters = false;
        }
        if (SelectedGroup != group || SelectedGender != gender)
            ClearResults();

        RefreshHistoryGroupOptions();
    }

    /// <summary>
    ///     记录组下拉项 = 默认项 + 已存在的点名历史记录组（抽奖页隔离的是「人」的历史）。
    /// </summary>
    private void RefreshHistoryGroupOptions()
    {
        if (!IsHistoryGroupSelectorVisible)
            return;

        IReadOnlyList<string> groups;
        try
        {
            groups = _historyGroupCatalog.GetGroupNames(HistoryGroupKind.RollCall);
        }
        catch (Exception exception)
        {
            // 组目录读不出来只降级成「只有默认项」，不能让抽奖页打不开。
            _logger.LogWarning(exception, "读取点名历史记录组失败。");
            return;
        }

        var previous = SelectedHistoryGroup;
        _isRefreshingFilters = true;
        try
        {
            ReplaceOptions(HistoryGroupOptions, DefaultHistoryGroupOption, groups);
            SelectedHistoryGroup = HistoryGroupOptions.Contains(previous) ? previous : DefaultHistoryGroupOption;
        }
        finally
        {
            _isRefreshingFilters = false;
        }
        if (previous != SelectedHistoryGroup)
            ClearResults();

        if (_historyGroupDefaultApplied)
            return;

        // 首次可见时把选择器落到「抽取设置 → 抽奖」里的默认记录组；此后页面上的切换只是
        // 本次会话的界面状态，绝不回写配置（选择器本身仍然不是持久化设置）。
        _historyGroupDefaultApplied = true;
        ApplyDefaultHistoryGroup();
    }

    /// <summary>把选择器套用到配置里的默认记录组；默认组已不存在时回落到「默认记录组」。</summary>
    private void ApplyDefaultHistoryGroup()
    {
        var configured = Config.EffectiveLotterySettings.HistoryGroup;
        var option = string.IsNullOrWhiteSpace(configured) ? DefaultHistoryGroupOption : configured;
        SelectedHistoryGroup = HistoryGroupOptions.Contains(option) ? option : DefaultHistoryGroupOption;
    }

    private string FormatPrize(Prize prize, int displayId)
    {
        return FormatLotteryProcessDisplay(prize, null, displayId);
    }

    private string FormatAssignedPrize(Prize prize, Student student, int displayId)
    {
        return FormatLotteryProcessDisplay(prize, student, displayId);
    }

    private string FormatLotteryProcessDisplay(Prize prize, Student? student, int displayId)
    {
        var template = Config.GetLotteryProcessDisplayTemplate();
        // 数字奖池里「奖品」就是数字本身：再拼一个序号会显示成「序号 数字」，这里让数字直接占位。
        var id = IsNumberPrizeMode ? string.Empty : displayId.ToString();
        var groupOnly = IsGroupDraw && !Config.EffectiveLotterySettings.ShowGroupMember;
        var formatted = LotteryProcessDisplayFormatter.Format(
            template,
            id,
            prize.Id,
            prize.Name,
            student?.Group,
            groupOnly ? null : student?.Id,
            groupOnly ? null : student?.Name);
        if (IsGroupDraw && student is not null && !string.IsNullOrWhiteSpace(student.Group)
            && !template.Contains("{group}", StringComparison.Ordinal))
            formatted = $"{formatted}\n{student.Group}";
        return formatted;
    }

    private void SettingsOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender == Config.EffectiveLotterySettings && e.PropertyName is nameof(LotterySettingsConfig.DrawType)
                or nameof(LotterySettingsConfig.DrawMode) or nameof(LotterySettingsConfig.AlgorithmId))
            ClearResults();

        if (sender == Config.EffectiveMoreSettings)
        {
            if (e.PropertyName is nameof(MoreSettingsConfig.RollCallRangeSelector) or nameof(MoreSettingsConfig.RollCallGenderSelector)
                or nameof(MoreSettingsConfig.RollCallHistoryGroupSelector))
                ClearResults();
            OnPropertyChanged(nameof(IsControlPanelOnLeft));
            OnPropertyChanged(nameof(IsControlPanelOnRight));
            OnPropertyChanged(nameof(ControlPanelContentAlignment));
            OnPropertyChanged(nameof(IsGroupSelectorVisible));
            OnPropertyChanged(nameof(IsGenderSelectorVisible));
            OnPropertyChanged(nameof(IsRemainingListVisible));
            // 选择器显隐会改变「当前生效的组」的含义（隐藏即不做组隔离），要重算并刷新一轮。
            OnPropertyChanged(nameof(IsHistoryGroupSelectorVisible));
            RefreshHistoryGroupOptions();
            RefreshCounts();
        }

        if (sender == Config.EffectiveLotterySettings && e.PropertyName == nameof(LotterySettingsConfig.HistoryGroup))
        {
            // 默认记录组在设置页被改掉后重新套用一次，回到主页面立刻看到新的初始选择。
            _historyGroupDefaultApplied = false;
            RefreshHistoryGroupOptions();
            RefreshCounts();
        }

        if (_lastResultPrizes.Count > 0)
            ReplaceResults(_lastResultPrizes);

        OnPropertyChanged(nameof(ResultFontSize));
        OnPropertyChanged(nameof(ResultFontFamily));
        OnPropertyChanged(nameof(ReminderText));
        OnPropertyChanged(nameof(ReminderFontSize));
        OnPropertyChanged(nameof(ReminderBrush));
        OnPropertyChanged(nameof(AnimationEnabled));
        OnPropertyChanged(nameof(AnimationStyle));
        OnPropertyChanged(nameof(AnimationDuration));
        RefreshCounts();
    }

    public void Dispose()
    {
        if (_courseRosterMapping is not null)
            _courseRosterMapping.SelectionChanged -= CourseRosterSelectionChanged;
        StopPreview();
        PrizeListNames.CollectionChanged -= PrizeListNamesOnCollectionChanged;
        StudentListNames.CollectionChanged -= StudentListNamesOnCollectionChanged;
        Config.EffectiveLotterySettings.PropertyChanged -= SettingsOnPropertyChanged;
        Config.EffectiveDefaultDrawSettings.PropertyChanged -= SettingsOnPropertyChanged;
        Config.EffectiveMoreSettings.PropertyChanged -= SettingsOnPropertyChanged;
        Config.RandomNumberSettings.PropertyChanged -= RandomNumberSettingsOnPropertyChanged;
        Config.Appearance.PropertyChanged -= SettingsOnPropertyChanged;
        _prizeListDebouncer?.Dispose();
        _studentListDebouncer?.Dispose();
        _prizeListWatcher?.Dispose();
        _studentListWatcher?.Dispose();
    }

    private IBrush BuildReminderBrush()
    {
        var color = DisplaySettings.ReminderTextColor;
        color = Color.FromArgb((byte)Math.Clamp(DisplaySettings.ReminderTextOpacity * 255 / 100, 0, 255),
            color.R, color.G, color.B);
        return new SolidColorBrush(color);
    }

    private static string JoinInline(params string[] values)
    {
        return string.Join(" - ", values.Select(value => value.Trim()).Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    private static string JoinLines(params string[] values)
    {
        return string.Join("\n", values.Select(value => value.Trim()).Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    private static void ReplaceOptions(ObservableCollection<string> target, string firstOption, IEnumerable<string> values)
    {
        target.Clear();
        target.Add(firstOption);
        foreach (var value in values
                     .Select(value => value.Trim())
                     .Where(value => !string.IsNullOrWhiteSpace(value))
                     .Distinct(StringComparer.CurrentCulture)
                     .OrderBy(value => value, StringComparer.CurrentCulture))
            target.Add(value);
    }

    private IBrush? ResolveAccentBrush()
    {
        return DrawColorHelper.ResolveAccentBrush(
            ColorSettings.AnimationColorTheme,
            ColorSettings.AnimationFixedColor,
            Config.Appearance.Theme);
    }

    private FontFamily BuildResultFontFamily()
    {
        var font = DisplaySettings.UseGlobalFont == UseGlobalFontMode.Custom
            ? DisplaySettings.CustomFont
            : Config.Appearance.Font;
        return new FontFamily(string.Equals(font, "MiSans", StringComparison.OrdinalIgnoreCase)
            ? "avares://SecRandom/Assets/Fonts/MiSans/#MiSans"
            : font);
    }

    internal static Bitmap? BuildImage(Prize prize)
    {
        var settings = prize.GetAttachedObject<DrawImageAttachedSettings>(Guid.Parse(GlobalConstants.DrawImageAttachedSettings));
        if (settings is not { IsAttachSettingsEnabled: true } || string.IsNullOrWhiteSpace(settings.ImagePath))
            return null;

        return DrawImageCache.Load(DataPathReference.Resolve(settings.ImagePath, Utils.DataRoot));
    }

    private string ToStatusMessage(DrawStatus status)
    {
        _logger.LogWarning("Lottery draw failed with status {Status}.", status);
        return status switch
        {
            DrawStatus.NoCandidates => SR.M_NoCandidates,
            DrawStatus.NoEligibleCandidates => SR.M_NoEligibleCandidates,
            DrawStatus.RepeatLimitExhausted => SR.M_RepeatLimitExhausted,
            DrawStatus.InvalidWeight => SR.M_InvalidWeight,
            _ => SR.M_DrawFailed
        };
    }

    public void ResetForCourseLinkage()
    {
        ResetRound();
    }
}

public sealed record LotteryDisplayPrize(Prize Prize, string DisplayText, string Tags)
{
    // 回放只含证明里的文字；真实抽取保留奖品和中奖者，供重新排版和不同通知渠道使用。
    public FullscreenResultItem? Presentation { get; init; }
    public bool NumberTicket { get; init; }
}

public sealed record LotteryResultItem(
    string DisplayText,
    string Tags,
    bool IsTagsVisible,
    IBrush? AccentBrush,
    IBrush TextBrush,
    bool IsWeightVisible,
    string WeightText,
    Bitmap? Image,
    bool IsImageEnabled,
    StudentImagePositionMode ImagePosition,
    string Initial,
    int ImageSize)
{
    public bool IsImageVisible => IsImageEnabled && Image is not null;
    public bool ImageOnly => IsImageEnabled && string.IsNullOrWhiteSpace(DisplayText) && !IsTagsVisible;
    public bool IsSingleCard => !ImageOnly;
    public bool IsPlaceholderVisible => IsImageEnabled && Image is null && !ImageOnly;
    public double InitialFontSize => ImageSize * 0.5;
    public Orientation ImageLayoutOrientation => ImagePosition is StudentImagePositionMode.Left or StudentImagePositionMode.Right
        ? Orientation.Horizontal
        : Orientation.Vertical;
    public bool IsImageBeforeText => IsImageEnabled && ImagePosition is StudentImagePositionMode.Left or StudentImagePositionMode.Top;
    public bool IsImageAfterText => IsImageEnabled && ImagePosition is StudentImagePositionMode.Right or StudentImagePositionMode.Bottom;
}

public sealed record LotteryRemainingItem(string DisplayText, string Id, string Name, string Tags, int Remaining, int DrawnCount)
{
    public bool IsTagsVisible => !string.IsNullOrWhiteSpace(Tags);
    public string CountText => string.Format(SR.M_RemainingCountFormat, Remaining, DrawnCount);
}
