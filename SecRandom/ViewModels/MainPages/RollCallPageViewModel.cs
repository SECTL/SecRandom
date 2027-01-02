using System;
using System.Globalization;
using System.Collections.Concurrent;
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
using SecRandom.Core.Models.AttachedSettings;
using SecRandom.Core.Models.Draw;
using SecRandom.Core.Models.Linkage;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Models.SubConfigs.Picking;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Linkage;
using SecRandom.Core.Services.Profiles;
using SecRandom.Helpers;
using SecRandom.Services.ControlNode;
using SecRandom.Services.Draw;
using SecRandom.Services.Linkage;
using SecRandom.Services.Notification;
using SecRandom.Services.Security;
using SecRandom.Services.Verification;
using SecRandom.ViewModels;
using SecRandom.Views;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;
using SecRandom.Shared.Extensions;
using SecRandom.Shared.Models.Profile;
using SR = SecRandom.Langs.MainPages.RollCall.Resources;

namespace SecRandom.ViewModels.MainPages;

public sealed partial class RollCallPageViewModel : ViewModelBase, IDisposable, IRemainingListOwner
{
    private static string AllGroupsOption => SR.O_AllGroups;
    private static string DrawGroupsOption => SR.O_DrawGroups;
    private static string AllGendersOption => SR.O_AllGenders;
    private static string DefaultHistoryGroupOption => SR.O_HistoryGroupDefault;

    /// <summary>「不使用名单」下拉项：选中它即进入数字范围抽取模式。</summary>
    public static string NoListOption => SR.O_NoList;

    private readonly DrawEngine _drawEngine;
    private readonly IProfileService _profileService;
    private readonly IProfileCatalogManager _profileCatalogManager;
    private readonly DrawResultChannel _resultChannel;
    private readonly DrawAudioService? _drawAudioService;
    private readonly ILogger<RollCallPageViewModel> _logger;
    private readonly ISecurityService _securityService;
    private readonly LinkageDrawCoordinator _linkageDrawCoordinator;
    private readonly CourseRosterMappingService? _courseRosterMapping;
    private readonly RollCallDrawService _rollCallDrawService;
    private readonly NotificationService? _notificationService;
    private readonly IHistoryGroupCatalog _historyGroupCatalog;
    private readonly FileSystemWatcher? _studentListWatcher;
    private readonly FileWatcherDebouncer? _studentListDebouncer;
    private List<Student> _lastResultStudents = [];
    private bool _lastResultWasGroupDraw;
    private bool _lastResultWasNumber;
    private bool _lastResultWasPlayback;
    private int _studentIdPadWidth;
    private bool _isRefreshingLists;
    private bool _disposed;
    private readonly ConcurrentQueue<(DrawListKey From, DrawListKey? To)> _pendingKeyChanges = new();
    private bool _playingProof;
    private bool _pendingListRefresh;
    private bool _isRefreshingFilters;
    private DrawListKey? _filterSource;
    private bool _hasExplicitSelection;
    private bool _isStudentListRefreshQueued;
    private bool _isDrawCommandRunning;
    private bool _historyGroupDefaultApplied;
    private bool _isApplyingProofPlaybackState;
    private CancellationTokenSource? _previewCts;
    private IReadOnlyDictionary<Student, double>? _displayWeightCache;

    [ObservableProperty] private string _selectedStudentListName = string.Empty;
    [ObservableProperty] private int _numberRangeStart = 1;
    [ObservableProperty] private int _numberRangeEnd = 50;
    [ObservableProperty] private string _selectedGroup = AllGroupsOption;
    [ObservableProperty] private string _selectedGender = AllGendersOption;
    [ObservableProperty] private DrawTagChoice _selectedTag = DrawTagChoice.All;
    [ObservableProperty] private string _selectedHistoryGroup = DefaultHistoryGroupOption;
    [ObservableProperty] private int _drawCount = 1;
    [ObservableProperty] private string _statusText = SR.M_Ready;
    [ObservableProperty] private bool _isResultVisible;
    [ObservableProperty] private int _previewAnimationRevision;
    [ObservableProperty] private int _resultAnimationRevision;
    [ObservableProperty] private bool _isDrawing;

    public RollCallPageViewModel(
        MainConfigHandler configHandler,
        DrawEngine drawEngine,
        IProfileService profileService,
        IProfileCatalogManager profileCatalogManager,
        ILogger<RollCallPageViewModel> logger,
        ISecurityService securityService,
        LinkageDrawCoordinator linkageDrawCoordinator,
        RollCallDrawService rollCallDrawService,
        IHistoryGroupCatalog historyGroupCatalog,
        IVoiceAnnouncementService? voiceAnnouncementService = null,
        DrawAudioService? drawAudioService = null,
        NotificationService? notificationService = null,
        CourseRosterMappingService? courseRosterMapping = null,
        MultiListDrawService? multiListDraw = null,
        RosterRuleService? rosterRules = null)
        : base(configHandler)
    {
        _multiListDraw = multiListDraw;
        _rules = rosterRules;
        _drawEngine = drawEngine;
        _profileService = profileService;
        _profileCatalogManager = profileCatalogManager;
        _logger = logger;
        _securityService = securityService;
        _linkageDrawCoordinator = linkageDrawCoordinator;
        _courseRosterMapping = courseRosterMapping;
        _rollCallDrawService = rollCallDrawService;
        _historyGroupCatalog = historyGroupCatalog;
        _resultChannel = new(NotificationSettingsType.RollCall, Config, notificationService, voiceAnnouncementService, logger);
        _drawAudioService = drawAudioService;
        _notificationService = notificationService;

        ResultText = ReminderSettings.ReminderText;
        if (App.IsDesktop && !OperatingSystem.IsIOS())
        {
            _studentListWatcher = CreateStudentListWatcher();
            _studentListDebouncer = new FileWatcherDebouncer(
                TimeSpan.FromMilliseconds(400),
                RefreshAfterListFileChange);
        }

        StudentListNames.CollectionChanged += StudentListNamesOnCollectionChanged;
        ResultItems.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ResultText));

        Config.EffectiveRollCallSettings.PropertyChanged += SettingsOnPropertyChanged;
        Config.DrawListKeyChanging += DrawListKeyChanging;
        Config.PropertyChanged += ListConfigChanged;
        Config.EffectiveDefaultDrawSettings.PropertyChanged += SettingsOnPropertyChanged;
        Config.EffectiveMoreSettings.PropertyChanged += SettingsOnPropertyChanged;
        Config.RandomNumberSettings.PropertyChanged += RandomNumberSettingsOnPropertyChanged;
        Config.Appearance.PropertyChanged += SettingsOnPropertyChanged;
        if (_courseRosterMapping is not null)
            _courseRosterMapping.SelectionChanged += CourseRosterSelectionChanged;

        RefreshLists();
        RefreshFilterOptions();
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

    public ObservableCollection<string> StudentListNames { get; } = [];
    public ObservableCollection<string> GroupOptions { get; } = [AllGroupsOption];
    public ObservableCollection<string> GenderOptions { get; } = [AllGendersOption];
    public IReadOnlyList<DrawTagChoice> TagOptions { get; private set; } = [DrawTagChoice.All];
    public ObservableCollection<string> HistoryGroupOptions { get; } = [DefaultHistoryGroupOption];
    public ObservableCollection<RollCallResultItem> ResultItems { get; } = [];
    public ObservableCollection<RollCallRemainingItem> RemainingItems { get; } = [];

    /// <summary>Students of the most recent draw, exposed so plugins can present the result themselves.</summary>
    public IReadOnlyList<Student> LastResultStudents => _lastResultStudents;

    /// <summary>
    ///     上一次结果的展示文本（按「显示格式」把编号和名称拼好），暴露给插件，
    ///     让插件牌面上的字和主程序内置结果卡完全一致。
    /// </summary>
    public IReadOnlyList<string> LastResultDisplayTitles =>
        _lastColumns.Count == 0
            ? _lastResultStudents.Select(student => FormatResult(student, MainContent)).ToArray()
            : _lastColumns.SelectMany(column => column.Students.Select(student =>
                FormatResult(student, MainContent, true, column.IsGroupDraw))).ToArray();

    private ResultContent MainContent => _lastResultWasNumber ? ResultContent.Name
        : _lastResultWasPlayback ? ResultContent.Name | ResultContent.Number
        : ResultPresentation.Resolve(Config, NotificationSettingsType.RollCall);

    public MoreSettingsConfig MoreSettings => Config.EffectiveMoreSettings;
    public bool IsControlPanelOnLeft => MoreSettings.RollCallControlPanelPosition == RollCallControlPanelPosition.Left;
    public bool IsControlPanelOnRight => !IsControlPanelOnLeft;

    /// <summary>
    ///     面板内容列（固定 144）朝哪一侧对齐：靠左的面板左对齐、靠右的面板右对齐，
    ///     使上方的按钮/下拉框与数字范围输入框共用同一条外边，起止标签落在旁边 36px 的留白里。
    /// </summary>
    public HorizontalAlignment ControlPanelContentAlignment =>
        IsControlPanelOnLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;

    /// <summary>
    ///     记录组选择器是否出现：由这一页的显隐开关控制；历史记录组本身始终可用。
    /// </summary>
    /// <remarks>
    ///     显隐开关落在 <c>MoreSettings</c>（与「范围/性别选择器」同一族，属于主页面布局偏好）。用派生属性而不是
    ///     手写 <c>IsVisible</c> 转换器，是为了让移动端复用同一份 VM 时自动一致。
    /// </remarks>
    public bool IsHistoryGroupSelectorVisible =>
        MoreSettings.RollCallHistoryGroupSelector && !IsNumberMode && (!UsesColumns || IsMultiList);

    /// <summary>
    ///     是否处于「不使用名单」的数字范围抽取模式：此时候选池是一段整数，与共享档案无关。
    /// </summary>
    public bool IsNumberMode => !UsesColumns && RosterSelection.IsNone(SelectedStudentListName);

    private DrawListKey? FirstList => UsesColumns ? _columns[0]
        : RosterSelection.IsUsable(SelectedStudentListName) ? new DrawListKey(SelectedStudentListName, false) : null;
    public bool IsGenderSelectorVisible => MoreSettings.RollCallGenderSelector && FirstList is { IsPrize: false };
    public bool IsTagSelectorVisible => MoreSettings.RollCallTagSelector && FirstList is not null && TagOptions.Count > 1;
    public bool IsGroupSelectorVisible => MoreSettings.RollCallRangeSelector && FirstList is { IsPrize: false };

    /// <summary>数字模式没有「剩余名单」可看，按钮随隐藏。</summary>
    public bool IsRemainingListButtonVisible => MoreSettings.RollCallRemainingButton && FirstList is not null;

    public bool CanDecreaseCount => DrawCount > 1;
    public bool CanIncreaseCount => DrawCount < MaximumDrawCount;
    public bool CanEditDrawSettings => !IsDrawing && !_isDrawCommandRunning;
    private bool HasFilter => !IsNumberMode && (CurrentGroupScope.Length != 0 || CurrentGenderScope.Length != 0
        || CurrentTagScope.Length != 0);
    private bool CanSupplement => !UsesColumns && !IsNumberMode && !IsGroupDraw && !HasFilter && RemainingCount > 0
        && _selectedRepeat == DrawMode.NoRepeat;
    private bool NeedsSupplement => DrawCount > RemainingCount && CanSupplement;
    private bool HasCapacity => UsesColumns ? DrawCount <= RemainingCount : TotalCount > 0 && (DrawCount <= RemainingCount || NeedsSupplement
        || (RemainingCount == 0 && !HasFilter));
    public bool CanStartDraw => IsDrawing || (CanEditDrawSettings && HasCapacity);
    public string DrawUnavailableMessage => !CanEditDrawSettings ? string.Empty
        : IsMultiList ? HasCapacity ? string.Empty : string.Format(Text("M_LimitedList"), _limitingList, RemainingCount, DrawCount)
        : TotalCount == 0 ? HasFilter ? SR.M_NoStudents : SR.M_EmptyList
        : NeedsSupplement ? string.Format(SR.ResourceManager.GetString("M_RoundSplit", SR.Culture)!, RemainingCount, DrawCount - RemainingCount)
        : !HasCapacity ? string.Format(SR.ResourceManager.GetString("M_Insufficient", SR.Culture)!, RemainingCount, DrawCount)
        : string.Empty;
    public bool IsDrawUnavailableNoticeVisible => !string.IsNullOrEmpty(DrawUnavailableMessage);
    public string DrawButtonText => IsDrawing ? SR.C_Stop : SR.C_Start;
    public int TotalCount { get; private set; }
    public int RemainingCount { get; private set; }
    public int MaximumDrawCount => Math.Max(1, Math.Max(TotalCount, RemainingCount));
    public string CountSummary => IsMultiList ? string.Format(Text("M_AvailableGroups"), RemainingCount) : IsNumberMode
        ? string.Format(SR.M_NumberCountSummary, RemainingCount, TotalCount)
        : string.Format(SR.M_CountSummaryFormat, TotalCount, RemainingCount);
    public string ResultText { get; private set; }
    public IBrush ReminderBrush => BuildReminderBrush();
    public double ResultFontSize => DisplaySettings.FontSize;
    public double ReminderFontSize => ReminderSettings.ReminderFontSize;
    public FontFamily ResultFontFamily => BuildResultFontFamily();
    public bool AnimationEnabled => AnimationSettings.Animation != AnimationMode.NoAnimation;
    public DrawAnimationStyleMode AnimationStyle => AnimationSettings.AnimationStyle;
    
public string PluginAnimationId => AnimationSettings.PluginAnimationId;
    public int AnimationDuration => 250;
    public int PreviewAnimationDuration => AnimationSettings.Animation == AnimationMode.AutoPlay
        ? Math.Clamp(AnimationSettings.AnimationInterval, 1, 10000)
        : 80;

    private DrawSettingsConfigBase DisplaySettings =>
        Config.GetOverrideDrawSettings(DrawSettingsType.RollCall, OverridableDrawSettingsType.Display);

    private DrawSettingsConfigBase AnimationSettings =>
        Config.GetOverrideDrawSettings(DrawSettingsType.RollCall, OverridableDrawSettingsType.Animation);

    private DrawSettingsConfigBase ColorSettings =>
        Config.GetOverrideDrawSettings(DrawSettingsType.RollCall, OverridableDrawSettingsType.Color);

    private DrawSettingsConfigBase StudentImageSettings =>
        Config.GetOverrideDrawSettings(DrawSettingsType.RollCall, OverridableDrawSettingsType.StudentImage);

    private DrawSettingsConfigBase ReminderSettings =>
        Config.GetOverrideDrawSettings(DrawSettingsType.RollCall, OverridableDrawSettingsType.Reminder);

    private DrawSettingsConfigBase MusicSettings =>
        Config.GetOverrideDrawSettings(DrawSettingsType.RollCall, OverridableDrawSettingsType.Music);

    private StudentList? CurrentStudentList => FirstList is not { IsPrize: false } list ? null
        : _profileService.StudentListConfig?.Name == list.Name ? _profileService.CurrentStudentList
        : _profileCatalogManager.LoadStudentList(list.Name);
    private bool IsGroupDraw => SelectedGroup == DrawGroupsOption && IsGroupSelectorVisible;
    private string CurrentGroupScope => SelectedGroup == AllGroupsOption || IsGroupDraw ? string.Empty : SelectedGroup ?? string.Empty;
    private string CurrentTagScope => IsTagSelectorVisible ? SelectedTag?.Value ?? string.Empty : string.Empty;
    private string CurrentGenderScope => SelectedGender == AllGendersOption ? string.Empty : SelectedGender ?? string.Empty;

    /// <summary>
    ///     本次抽取要读写的记录组；<see langword="null" /> 表示不做组隔离（看全部历史）。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         三态语义：<see langword="null" /> = 不按组过滤（本页选择器隐藏时的旧行为）；
    ///         空串 = 「默认记录组」，即 <c>HistoryItem.HistoryGroup</c> 为空串的未分组记录；
    ///         其余 = 该组的记录。空串与 <see langword="null" /> 必须分开，否则「默认记录组」这个
    ///         选项会把已分组记录也算进来，标签就成了假话。
    ///     </para>
    ///     <para>
    ///         这里刻意把「选择器当前不可见」也算成 <see langword="null" />：本页显隐开关被关掉之后，
    ///         隐藏起来的选择器不可能再被用户看见，这时若继续沿用内存里残留的
    ///         旧选择，抽取就会静默落进一个用户以为已经失效的组——这是这个功能最容易出的
    ///         「静默写错地方」，所以在唯一取值点上兜住。
    ///     </para>
    /// </remarks>
    private string? CurrentHistoryGroup =>
        IsHistoryGroupSelectorVisible
            ? SelectedHistoryGroup == DefaultHistoryGroupOption ? string.Empty : SelectedHistoryGroup
            : null;

    partial void OnSelectedStudentListNameChanged(string value)
    {
        if (_isApplyingProofPlaybackState || string.IsNullOrWhiteSpace(value))
            return;
        ActivateSingle(value);
    }

    private void ActivateSingle(string value)
    {
        _displayWeightCache = null;
        var leavingColumns = UsesColumns;
        _columns = [];
        _hasExplicitSelection = !_isRefreshingLists;
        ClearUncommittedPreview();
        StatusText = SR.M_Ready;
        if (!IsNumberMode) _rollCallDrawService.SwitchList(value, persistAsDefault: false);
        NotifyListMode();
        RefreshFilterOptions(leavingColumns);
        RefreshCounts();
    }

    partial void OnNumberRangeStartChanged(int value)
    {
        NormalizeNumberRange(startChanged: true, value);
    }

    partial void OnNumberRangeEndChanged(int value)
    {
        NormalizeNumberRange(startChanged: false, value);
    }

    /// <summary>
    ///     把起始/终止数字夹到 <see cref="RosterSelection" /> 允许的区间：起始不小于 0、终止不小于起始、
    ///     跨度不超过 <see cref="RosterSelection.MaxNumberRangeSpan" />。
    /// </summary>
    /// <remarks>
    ///     夹紧后的值再写回属性会重新进入这里；用「值确实变了才回写」收敛，避免自激。
    /// </remarks>
    private void NormalizeNumberRange(bool startChanged, int value)
    {
        var start = Math.Max(0, startChanged ? value : NumberRangeStart);
        var end = RosterSelection.ClampEnd(start, startChanged ? NumberRangeEnd : value);
        if (startChanged && start != value)
        {
            NumberRangeStart = start;
            return;
        }

        if (!startChanged && end != value)
        {
            NumberRangeEnd = end;
            return;
        }

        if (end != NumberRangeEnd)
        {
            NumberRangeEnd = end;
            return;
        }

        if (IsNumberMode)
            ClearUncommittedPreview();
        RefreshCounts();
    }

    partial void OnSelectedGroupChanged(string value)
    {
        _displayWeightCache = null;
        RefreshCounts();
    }

    partial void OnSelectedGenderChanged(string value)
    {
        _displayWeightCache = null;
        RefreshCounts();
    }

    partial void OnSelectedTagChanged(DrawTagChoice value)
    {
        _displayWeightCache = null;
        RefreshCounts();
    }

    partial void OnSelectedHistoryGroupChanged(string value)
    {
        _displayWeightCache = null;
        // 组选择是纯界面状态：不写配置、不触发验证、只刷新计数与剩余名单。
        // 「换组即改权重」全靠这一条路径，所以这里绝不能顺手 Save()。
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
        OnPropertyChanged(nameof(CanStartDraw));
        OnPropertyChanged(nameof(DrawUnavailableMessage));
        OnPropertyChanged(nameof(IsDrawUnavailableNoticeVisible));
    }

    partial void OnIsDrawingChanged(bool value)
    {
        if (!value) RefreshPendingLists();
        OnPropertyChanged(nameof(CanEditDrawSettings));
        OnPropertyChanged(nameof(CanStartDraw));
        OnPropertyChanged(nameof(DrawUnavailableMessage));
        OnPropertyChanged(nameof(IsDrawUnavailableNoticeVisible));
        OnPropertyChanged(nameof(DrawButtonText));
    }

    [RelayCommand]
    private void IncreaseCount()
    {
        if (CanEditDrawSettings) DrawCount++;
    }

    public void IncreaseCountFromShortcut()
    {
        IncreaseCount();
    }

    [RelayCommand]
    private void DecreaseCount()
    {
        if (CanEditDrawSettings) DrawCount--;
    }

    public void DecreaseCountFromShortcut()
    {
        DecreaseCount();
    }

    [RelayCommand]
    private async Task ResetDrawHistoryAsync()
    {
        if (!CanEditDrawSettings) return;
        SetDrawCommandRunning(true);
        try
        {
            if (UsesColumns)
            {
                await ResetColumnsAsync();
                return;
            }
            var request = DrawResetRequest.Create(SecurityOperation.RollCallReset, IsNumberMode,
                Config.EffectiveRandomNumberSettings.ResetBehavior);
            if (await _linkageDrawCoordinator.AuthorizeAsync(request.Operations(), () => Task.CompletedTask))
                ResetDrawHistoryCore(request.Behavior, showToast: true);
        }
        finally { SetDrawCommandRunning(false); }
    }

    /// <summary>远程重置的非交互闸门：需要本机验证时返回拒绝，由调用方回给控制台/手机。</summary>
    public RemoteDrawOutcome? EvaluateRemoteReset() =>
        ControlDrawGateRejections.From(_linkageDrawCoordinator.EvaluateGate(SecurityOperation.RollCallReset));

    /// <summary>集控已清除指定名单的记录；本页可能查看其他名单，只清展示。</summary>
    public void ResetRemotePresentation() => ClearPresentation();

    private void ClearPresentation()
    {
        ClearUncommittedPreview();
        StatusText = SR.M_Ready;
        RefreshCounts();
    }

    private void ResetDrawHistoryCore(RandomNumberResetBehavior behavior = RandomNumberResetBehavior.TemporaryOnly, bool showToast = false)
    {
        using var rules = UseStudentRules();
        if (IsNumberMode)
            _rollCallDrawService.ResetNumbers(behavior);
        else
            _rollCallDrawService.Reset(CurrentGroupScope, CurrentGenderScope, IsGroupDraw, SelectedStudentListName, CurrentTagScope);
        ClearPresentation();
        StatusText = HasFilter ? SR.ResourceManager.GetString("M_FilterReset", SR.Culture)! : SR.M_ResetDone;
        if (showToast)
            MainView.ShowSuccessToast(StatusText);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task StartDrawAsync(object? source) => StartDrawFromSourceAsync(pushTutorialEvent: true,
        origin: CapsuleAnchor.FromButton(source));

    private async Task StartDrawFromSourceAsync(bool pushTutorialEvent, CapsuleAnchor? origin = null)
    {
        if (IsDrawing)
        {
            StopPreview();
            return;
        }

        // 数字教程中若漏选了随机数，不能把本次练习意外记入学生历史。
        if (pushTutorialEvent && !IsNumberMode &&
            IAppHost.TryGetService<IGuideService>()?.CurrentLine?.WaitEvent == "tut.rollcall.numbers") return;

        using var drawTrace = DrawExecutionTrace.Begin(_logger, IsNumberMode ? "roll-call-number" : "roll-call");
        if (!CanEditDrawSettings) return;
        if (UsesColumns)
        {
            await DrawColumnsAsync(pushTutorialEvent, origin);
            return;
        }
        SetDrawCommandRunning(true);
        try
        {
            if (!await _linkageDrawCoordinator.AuthorizeAsync(
                    SecurityOperation.RollCallStart,
                    () => Task.CompletedTask,
                    onBlocked: ShowDrawAuthorizationNotice))
                return;
        }
        finally { SetDrawCommandRunning(false); }
        await StartDrawCoreAsync(pushTutorialEvent, origin: origin);
    }

    private async Task StartDrawCoreAsync(bool pushTutorialEvent = false, bool allowManualStop = true,
        CapsuleAnchor? origin = null)
    {
        if (!CanEditDrawSettings)
            return;

        using var drawTrace = DrawExecutionTrace.BeginIfMissing(_logger, IsNumberMode ? "roll-call-number" : "roll-call");
        ReturnToSingleList();

        if (IsNumberMode)
        {
            await StartNumberDrawCoreAsync(pushTutorialEvent, allowManualStop, origin);
            return;
        }

        using var rules = UseStudentRules();
        using (DrawExecutionTrace.Measure("roll-call.profile-selection"))
            EnsureActiveProfileMatchesSelection();
        _lastResultWasNumber = _lastResultWasPlayback = false;
        _lastResultWasGroupDraw = IsGroupDraw;

        IReadOnlyList<Student> candidates;
        using (DrawExecutionTrace.Measure("roll-call.page-count-refresh"))
            candidates = RefreshDrawPool();
        if (!CanStartDraw)
        {
            StatusText = DrawUnavailableMessage;
            ShowDrawUnavailableToast(StatusText);
            return;
        }

        var split = NeedsSupplement ? RemainingCount : (int?)null;
        if (candidates.Count < DrawCount)
        {
            StatusText = SR.M_NoRemainingStudents;
            ShowDrawUnavailableToast(StatusText);
            return;
        }

        var count = DrawCount;
        _displayWeightCache = null;
        // 组抽取的实际候选仍是一组一个单位；动画/通知需要在开启时带上该组的一名
        // 代表成员，但不能把组内所有成员展开后改变组的等概率语义。
        var presentationCandidates = BuildGroupPresentationCandidates(candidates);
        // 记录组与候选池同一刻冻结：候选用的是这一刻的组，记录也要落进同一个组，
        // 否则中途切组会让「按 A 组权重抽出来的人写进 B 组记录」。
        var historyGroup = CurrentHistoryGroup;
        SetDrawCommandRunning(true);
        var textLibraryId = SecRandom.Core.Services.Notification.TextLibraryBinding.Get(_profileService.CurrentStudentList);
        IReadOnlyList<FullscreenResultItem> fullscreenPool = [];
        try
        {
            var fullscreen = _notificationService?.UsesFullscreenNotificationService(NotificationSettingsType.RollCall) == true;
            var checkImages = pushTutorialEvent && ResultDisplayHints.NeedsImages(Config, _notificationService, NotificationSettingsType.RollCall);
            if (fullscreen || checkImages)
                fullscreenPool = FullscreenNotificationComposer.MapStudents(presentationCandidates, _lastResultWasGroupDraw, SelectedStudentListName);
            if (checkImages)
                ResultDisplayHints.WarnIfMissing(fullscreenPool);
            if (fullscreen)
            {
                _notificationService!.BeginFullscreenPresentation(
                    NotificationSettingsType.RollCall,
                    FullscreenNotificationComposer.CreateSeed(
                        NotificationSettingsType.RollCall,
                        fullscreenPool,
                        TotalCount,
                        RemainingCount,
                        SelectedStudentListName));
            }

            var courseName = _linkageDrawCoordinator.GetCourseName();
            var request = new RollCallDrawRequest(
                SelectedStudentListName, CurrentGroupScope, CurrentGenderScope, count, courseName, historyGroup, IsGroupDraw)
                { NextRoundStart = split, Tag = CurrentTagScope };
            var previewTask = DrawTaskObserver.ObservePreviewAsync(
                ShowPreviewAsync(presentationCandidates, count, MusicSettings.AnimationMusic, allowManualStop), _logger, "roll-call");
            var drawTask = DrawTaskObserver.RunDrawAsync(_profileService, () => _rollCallDrawService.DrawAsync(request));
            List<Student> drawnStudents;
            var suppressResultPresentation = false;
            try
            {
                RollCallDrawResult? drawResult;
                using (DrawExecutionTrace.Measure("roll-call.result-wait"))
                    drawResult = await drawTask.ConfigureAwait(true);
                if (drawResult is null)
                {
                    // The list still has eligible members but every one of them is temporarily excluded
                    // (post-draw shield), so this is a drawable-member state, not a failed draw.
                    StopPreview();
                    ClearUncommittedPreview();
                    _notificationService?.CancelFullscreenPresentation(NotificationSettingsType.RollCall);
                    StatusText = SR.M_NoCandidates;
                    ShowDrawUnavailableToast(StatusText);
                    return;
                }

                drawnStudents = drawResult.Students.ToList();
                suppressResultPresentation = drawResult.SuppressPresentation;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "可验证点名抽取失败。");
                StopPreview();
                ClearUncommittedPreview();
                _notificationService?.CancelFullscreenPresentation(NotificationSettingsType.RollCall);
                StatusText = SR.M_DrawFailed;
                ShowDrawUnavailableToast(StatusText, FAInfoBarSeverity.Error);
                return;
            }

            if (suppressResultPresentation)
                StopPreview();
            else
                await previewTask.ConfigureAwait(true);
            using (DrawExecutionTrace.Measure("roll-call.result-build"))
            {
                _displayWeightCache = null;
                _lastResultStudents = drawnStudents;
                RefreshResultItems();
            }

            IsResultVisible = ResultItems.Count > 0;
            DrawExecutionTrace.MarkMilestone("result-ready");
            if (!suppressResultPresentation)
                TriggerResultAnimation();
            // 只有主界面上的本地点名会推进教学。结果先准备好，再切到结果提示。
            if (pushTutorialEvent)
                IAppHost.TryGetService<IGuideService>()?.PushEvent("tut.rollcall.start");
            using (DrawExecutionTrace.Measure("roll-call.result-music"))
                await PlayResultMusicAsync(drawnStudents.FirstOrDefault()).ConfigureAwait(true);
            StatusText = string.Format(SR.M_DrawnCountFormat, ResultItems.Count);
            RefreshDrawPool();
            OnPropertyChanged(nameof(ResultText));

            var notificationStudents = _lastResultWasGroupDraw
                ? drawnStudents.Select(student => new Student { Name = FormatStudent(student), Group = student.Group }).ToList()
                : drawnStudents;
            await _resultChannel.PublishAsync(new(notificationStudents), notifications =>
            {
                var items = FullscreenNotificationComposer.MapStudents(drawnStudents, _lastResultWasGroupDraw, SelectedStudentListName);
                notifications.QueueStudents(NotificationSettingsType.RollCall, SelectedStudentListName,
                    notificationStudents, suppressResultPresentation, items, origin);
                return items;
            }, fullscreenPool, TotalCount, RemainingCount, courseName, historyGroup, SelectedStudentListName,
                suppressResultPresentation, fullscreen, textLibraryId);
        }
        finally
        {
            SetDrawCommandRunning(false);
        }
    }

    private void ApplyDefaultList()
    {
        var key = _courseRosterMapping?.ResolveDrawList() is { } mapped && Choices.Any(item => item.Key == mapped)
            ? mapped
            : RosterSelection.ResolveDefault(Config, Choices.Select(c => c.Key).OfType<DrawListKey>()
                .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase));
        if (key.IsPrize)
        {
            if (SelectedStudentListName.Length == 0) SelectedStudentListName = RosterSelection.None;
            if (SelectedChoice?.Key != key) SelectLists([key]);
        }
        else SelectSingle(key.Name);
    }

    private void DrawListKeyChanging(DrawListKey from, DrawListKey? to) => _pendingKeyChanges.Enqueue((from, to));

    private void ListConfigChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Config.DrawListOrder))
        {
            // 导入可在后台线程进行。等目录写入和活动档案切换完成后再刷新界面。
            if (Dispatcher.UIThread.CheckAccess() && _isRefreshingLists) return;
            var order = Config.DrawListOrder;
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed && ReferenceEquals(order, Config.DrawListOrder)) RefreshLists();
            });
            return;
        }
        if (e.PropertyName != nameof(Config.DefaultDrawList) || !CanEditDrawSettings) return;
        // 改名、换字段和删除会跟着更新默认键，目录刷新会处理这些变更，保留其他勾选。
        if (_pendingKeyChanges.Any(change => change.To == Config.DefaultDrawList)) return;
        _hasExplicitSelection = false;
        RefreshLists();
    }

    private void CourseRosterSelectionChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (!CanEditDrawSettings) return;
        _hasExplicitSelection = false;
        RefreshLists();
        RefreshCounts();
    });

    /// <summary>
    ///     数字范围抽取：候选池是一段连续整数（每个整数一张"票"），与任何名单/共享档案无关。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         预览候选在开始抽取**之前**就冻结：动画期间区间值可能被改动，而提交用的区间来自
    ///         同一刻的 <see cref="NumberRangeStart" />/<see cref="NumberRangeEnd" />，冻结预览只是为了让
    ///         舞台上滚动的数字和真正参与抽取的数字是同一批。
    ///     </para>
    ///     <para>
    ///         公平性与可验证证明由 <see cref="RollCallDrawService.DrawNumbersAsync" /> 内部完成（重复规则、
    ///         权重、证明发布、事务提交），这里只做界面编排，结果处理与名单抽取保持一致。
    ///     </para>
    /// </remarks>
    private async Task StartNumberDrawCoreAsync(bool pushTutorialEvent, bool allowManualStop, CapsuleAnchor? origin)
    {
        _lastResultWasNumber = true;
        _lastResultWasGroupDraw = _lastResultWasPlayback = false;
        var frozenCandidates = RefreshDrawPool();
        if (RemainingCount <= 0)
        {
            StatusText = TotalCount == 0 ? SR.M_NoStudents : SR.M_NoRemainingStudents;
            ShowDrawUnavailableToast(StatusText);
            return;
        }

        if (frozenCandidates.Count < DrawCount)
        {
            StatusText = string.Format(SR.ResourceManager.GetString("M_Insufficient", SR.Culture)!, frozenCandidates.Count, DrawCount);
            ShowDrawUnavailableToast(StatusText);
            return;
        }

        var count = DrawCount;
        var historyGroup = CurrentHistoryGroup;

        SetDrawCommandRunning(true);
        IReadOnlyList<FullscreenResultItem> fullscreenPool = [];
        try
        {
            if (_notificationService is not null
                && _notificationService.UsesFullscreenNotificationService(NotificationSettingsType.RollCall))
            {
                fullscreenPool = FullscreenNotificationComposer.MapStudents(frozenCandidates, isNumber: true);
                _notificationService.BeginFullscreenPresentation(
                    NotificationSettingsType.RollCall,
                    FullscreenNotificationComposer.CreateSeed(
                        NotificationSettingsType.RollCall,
                        fullscreenPool,
                        TotalCount,
                        RemainingCount,
                        NoListOption));
            }

            var courseName = _linkageDrawCoordinator.GetCourseName();
            var request = new RollCallNumberDrawRequest(NumberRangeStart, NumberRangeEnd, count, courseName, historyGroup);
            var previewTask = DrawTaskObserver.ObservePreviewAsync(
                ShowPreviewAsync(frozenCandidates, count, MusicSettings.AnimationMusic, allowManualStop), _logger, "roll-call");
            var drawTask = DrawTaskObserver.RunDrawAsync(_profileService, () => _rollCallDrawService.DrawNumbersAsync(request));
            List<Student> drawnStudents;
            var suppressResultPresentation = false;
            try
            {
                var drawResult = await drawTask.ConfigureAwait(true);
                if (drawResult is null)
                {
                    StopPreview();
                    ClearUncommittedPreview();
                    _notificationService?.CancelFullscreenPresentation(NotificationSettingsType.RollCall);
                    StatusText = SR.M_NoCandidates;
                    ShowDrawUnavailableToast(StatusText);
                    return;
                }

                drawnStudents = drawResult.Numbers.ToList();
                suppressResultPresentation = drawResult.SuppressPresentation;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "可验证数字点名抽取失败。");
                StopPreview();
                ClearUncommittedPreview();
                _notificationService?.CancelFullscreenPresentation(NotificationSettingsType.RollCall);
                StatusText = SR.M_DrawFailed;
                ShowDrawUnavailableToast(StatusText, FAInfoBarSeverity.Error);
                return;
            }

            if (suppressResultPresentation)
                StopPreview();
            else
                await previewTask.ConfigureAwait(true);
            _displayWeightCache = null;
            _lastResultStudents = drawnStudents;
            RefreshResultItems();

            IsResultVisible = ResultItems.Count > 0;
            DrawExecutionTrace.MarkMilestone("result-ready");
            if (!suppressResultPresentation)
                TriggerResultAnimation();
            if (pushTutorialEvent)
                IAppHost.TryGetService<IGuideService>()?.PushEvent("tut.rollcall.numbers");
            await PlayResultMusicAsync(drawnStudents.FirstOrDefault()).ConfigureAwait(true);
            StatusText = string.Format(SR.M_DrawnCountFormat, ResultItems.Count);
            RefreshDrawPool();
            OnPropertyChanged(nameof(ResultText));

            await _resultChannel.PublishAsync(new(drawnStudents), notifications =>
            {
                var items = FullscreenNotificationComposer.MapStudents(drawnStudents, isNumber: true);
                notifications.QueueStudents(NotificationSettingsType.RollCall, NoListOption, drawnStudents,
                    suppressResultPresentation, items, origin);
                return items;
            }, fullscreenPool, TotalCount, RemainingCount, courseName, historyGroup, NoListOption,
                suppressResultPresentation, fullscreenPool.Count > 0);
        }
        finally
        {
            SetDrawCommandRunning(false);
        }
    }

    internal RemoteDrawOutcome ProtocolStartRejection() =>
        ControlDrawGateRejections.From(_linkageDrawCoordinator.EvaluateGate(
            [SecurityOperation.RollCallStart, SecurityOperation.LinkageAction]))
        ?? RemoteDrawOutcome.Denied("local_verification_required");

    public Task<bool> StartProtocolDrawAsync(bool protectLinkage = false) => _linkageDrawCoordinator.AuthorizeAsync(
        protectLinkage ? [SecurityOperation.RollCallStart, SecurityOperation.LinkageAction] : [SecurityOperation.RollCallStart],
        () =>
        {
            _ = StartDrawCoreAsync();
            return Task.CompletedTask;
        });

    /// <summary>
    ///     集控 / 手机端远程点名：指定名单与条件抽一次，结果留在这一页上给课堂看。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         与本地抽取走**同一条**路径（同一份候选池、同一套重复规则、同一个事务提交）：
    ///         远程只是"替老师按了按钮"，不是第二条抽取实现。差别只在三处：条件由载荷指定、
    ///         先做无交互闸门判定、结果回执要带上抽到了谁。
    ///     </para>
    ///     <para>
    ///         名单存在性用 <see cref="IProfileCatalogManager.LoadStudentList" /> 判定：
    ///         它读的是**不切换活动档案**的快照，所以"名单不存在/条件不成立"这些拒绝
    ///         不会在拒绝之前先把教室机的页面切到别的名单上。
    ///     </para>
    ///     <para>
    ///         条件校验在切换之前完成（<see cref="ControlDrawConditions.TryResolve" />），
    ///         通过之后才切名单与筛选条件——切过去就意味着这台机器接下来的点名都在这条名单上，
    ///         一个注定被拒绝的命令不该留下这个副作用。
    ///     </para>
    ///     <para>
    ///         这里**不弹交互式验证**：手机那头没人能替教室机输密码。先问 <c>EvaluateGate</c>，
    ///         需要本机验证时直接拒绝，控制台/手机看到"设备拒绝"而不是一条挂住的命令。
    ///     </para>
    /// </remarks>
    public async Task<RemoteDrawOutcome> StartRemoteDrawAsync(
        ControlDrawTriggerRequest request,
        CancellationToken cancellationToken = default,
        bool allowInteractiveVerification = false)
    {
        ArgumentNullException.ThrowIfNull(request);

        SecurityOperation[] operations = [SecurityOperation.RollCallStart, SecurityOperation.LinkageAction];
        var gate = _linkageDrawCoordinator.EvaluateGate(operations);
        // 本地 IPC 的调用方就在这台机器前，可以拉起验证框；集控/手机那头没人，仍按原样拒绝。
        if (gate == LinkageDrawGate.RequiresLocalVerification && allowInteractiveVerification)
            gate = LinkageDrawGate.Allowed;
        if (ControlDrawGateRejections.From(gate) is { } rejection)
            return rejection;

        if (!CanEditDrawSettings)
            return RemoteDrawOutcome.Busy();

        RefreshLists();
        // 数字模式用稳定哨兵值表示：载荷里的空串与哨兵都映射成「不使用名单」；
        // null 仍保持旧语义——沿用本页当前选择。
        var listName = request.ListName is null ? SelectedStudentListName : request.ListName;
        if (string.IsNullOrWhiteSpace(listName)) listName = RosterSelection.None;
        if (!StudentListNames.Contains(listName))
            return RemoteDrawOutcome.Invalid("invalid_value:list_name:not_found");

        var isNumberDraw = RosterSelection.IsNone(listName);
        if (!isNumberDraw)
        {
            var members = _profileCatalogManager.LoadStudentList(listName)?.Students;
            if (members is null || members.Count == 0)
                return RemoteDrawOutcome.Invalid("invalid_value:list_name:no_candidate");

            if (!ControlDrawConditions.TryResolve(members, request, out _, out var reason))
                return RemoteDrawOutcome.Invalid(reason);

            // 切换页面选择与共享档案：抽取用的候选池取自共享档案，只改页面选择会抽到上一次的名单。
            if (string.Equals(SelectedStudentListName, listName, StringComparison.Ordinal))
                _profileService.LoadStudentProfile(listName);
            else
                SelectedStudentListName = listName;
        }
        else if (!RosterSelection.IsNone(SelectedStudentListName))
        {
            // 数字模式仅切换本页选择，不修改默认名单。
            SelectedStudentListName = RosterSelection.None;
        }

        ReturnToSingleList();
        SelectedTag = DrawTagChoice.All;
        SelectedGender = request.Gender ?? AllGendersOption;
        SelectedGroup = request.Group ?? AllGroupsOption;
        RefreshCounts();
        DrawCount = request.Count ?? 1;

        if (!CanStartDraw)
            return RemoteDrawOutcome.Invalid(allowInteractiveVerification && RemainingCount > 0 && DrawCount > RemainingCount
                ? $"invalid_value:count:out_of_range:1..{RemainingCount}"
                : "invalid_value:list_name:no_candidate");

        // 抽完才换引用：失败路径不清空上一轮结果，因此不能用"结果非空"判断这次是否成功。
        var previousResult = _lastResultStudents;
        var authorized = await _linkageDrawCoordinator.AuthorizeAsync(
                operations,
                () => StartDrawCoreAsync(allowManualStop: false),
                cancellationToken)
            .ConfigureAwait(true);

        if (!authorized)
            return allowInteractiveVerification ? ProtocolStartRejection() : RemoteDrawOutcome.Denied("local_verification_required");

        if (ReferenceEquals(previousResult, _lastResultStudents) || _lastResultStudents.Count == 0)
            return RemoteDrawOutcome.Denied("no_candidate");

        return RemoteDrawOutcome.DrawnFrom(ControlDrawnMembers.FromStudents(_lastResultStudents), listName);
    }

    public Task ToggleDrawFromShortcutAsync() => StartDrawFromSourceAsync(pushTutorialEvent: false);

    public Task<bool> ResetProtocolDrawAsync(bool protectLinkage = false)
    {
        var request = DrawResetRequest.Create(SecurityOperation.RollCallReset,
            RosterSelection.IsNone(SelectedStudentListName), Config.EffectiveRandomNumberSettings.ResetBehavior);
        return _linkageDrawCoordinator.AuthorizeAsync(request.Operations(protectLinkage), () =>
        {
            ReturnToSingleList();
            ResetDrawHistoryCore(request.Behavior, showToast: true);
            return Task.CompletedTask;
        });
    }

    public void StopProtocolDraw() => StopPreview();

    [RelayCommand]
    private void OpenRollCallSettings()
    {
        App.ShowSettingsWindow("settings.picking.default");
    }

    [RelayCommand]
    private void OpenListSettings()
    {
        App.ShowSettingsWindow("settings.listManagement.rollCallList");
    }

    public void RefreshLists() => RefreshLists(null, null);

    private void RefreshLists(IReadOnlyList<DrawListKey>? order, IReadOnlySet<DrawListKey>? included)
    {
        if (_isRefreshingLists)
            return;
        if (!CanEditDrawSettings || _playingProof)
        {
            _pendingListRefresh = true;
            return;
        }

        _pendingListRefresh = false;
        _isRefreshingLists = true;
        try
        {
            var keys = _multiListDraw is not null ? RosterOrder.Load(_profileCatalogManager, Config, order)
                : RosterOrder.Resolve(_profileCatalogManager.GetStudentListNames().Select(name => new DrawListKey(name, false)),
                    Config.DrawListOrder);
            var realNames = keys.Where(key => !key.IsPrize).Select(key => key.Name);
            if (!StudentListNames.SequenceEqual(realNames.Prepend(RosterSelection.None)))
            {
                StudentListNames.Clear();
                StudentListNames.Add(RosterSelection.None);
                foreach (var name in realNames) StudentListNames.Add(name);
            }
            RefreshSelection(keys, included);
        }
        finally
        {
            _isRefreshingLists = false;
        }
    }

    private void RefreshPendingLists()
    {
        if (_pendingListRefresh && CanEditDrawSettings && !_playingProof) RefreshLists();
    }

    /// <summary>Refreshes the shared draw session after profile mutations made by settings or import flows.</summary>
    public void RefreshAfterProfileChange()
    {
        RefreshLists();
        RefreshFilterOptions();
        RefreshCounts();
    }

    public void ClearTemporaryRecords() => ResetDrawHistoryCommand.Execute(null);

    public void Dispose()
    {
        _disposed = true;
        if (_courseRosterMapping is not null)
            _courseRosterMapping.SelectionChanged -= CourseRosterSelectionChanged;
        StopPreview();
        _ = _drawAudioService?.StopAnimationMusicAsync(0, immediate: true);
        StudentListNames.CollectionChanged -= StudentListNamesOnCollectionChanged;
        Config.DrawListKeyChanging -= DrawListKeyChanging;
        Config.PropertyChanged -= ListConfigChanged;
        Config.RandomNumberSettings.PropertyChanged -= RandomNumberSettingsOnPropertyChanged;
        Config.EffectiveRollCallSettings.PropertyChanged -= SettingsOnPropertyChanged;
        Config.EffectiveDefaultDrawSettings.PropertyChanged -= SettingsOnPropertyChanged;
        Config.EffectiveMoreSettings.PropertyChanged -= SettingsOnPropertyChanged;
        Config.Appearance.PropertyChanged -= SettingsOnPropertyChanged;
        _studentListDebouncer?.Dispose();
        _studentListWatcher?.Dispose();
    }

    private void StudentListNamesOnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(StudentListNames));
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

    private static bool IsRosterFileEvent(FileSystemEventArgs e) =>
        e.Name is { } name &&
        (name.Equals($"roll_call{Utils.RosterDatabaseExtension}", StringComparison.OrdinalIgnoreCase) ||
         name.EndsWith(Utils.RosterDatabaseExtension, StringComparison.OrdinalIgnoreCase) ||
         name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) &&
        !name.EndsWith(Utils.RosterLegacyBackupExtension, StringComparison.OrdinalIgnoreCase) &&
        !name.EndsWith(Utils.RosterDatabaseMigratedExtension, StringComparison.OrdinalIgnoreCase);

    private void QueueStudentListRefresh()
    {
        // 合并短时间内的连续文件事件；没有去抖器（移动端）时退回原来的即时合并逻辑。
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
            RefreshAfterListFileChange();
        });
    }

    private void RefreshAfterListFileChange()
    {
        RefreshLists();
        RefreshFilterOptions();
        RefreshCounts();
    }

    private void SettingsOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _displayWeightCache = null;
        if (sender == Config.EffectiveMoreSettings)
        {
            OnPropertyChanged(nameof(IsControlPanelOnLeft));
            OnPropertyChanged(nameof(IsControlPanelOnRight));
            OnPropertyChanged(nameof(ControlPanelContentAlignment));
            if (!MoreSettings.RollCallTagSelector) SelectedTag = DrawTagChoice.All;
            OnPropertyChanged(nameof(IsTagSelectorVisible));
            OnPropertyChanged(nameof(IsGenderSelectorVisible));
            OnPropertyChanged(nameof(IsGroupSelectorVisible));
            OnPropertyChanged(nameof(IsRemainingListButtonVisible));
            // 选择器显隐会改变「当前生效的组」的含义（隐藏即不做组隔离），所以要重算
            // 派生属性、刷新可选组与计数。
            OnPropertyChanged(nameof(IsHistoryGroupSelectorVisible));
            RefreshHistoryGroupOptions();
            RefreshCounts();
        }

        if (sender == Config.EffectiveRollCallSettings && e.PropertyName == nameof(RollCallSettingsConfig.HistoryGroup))
        {
            // 默认记录组在设置页被改掉后重新套用一次，回到主页面立刻看到新的初始选择。
            _historyGroupDefaultApplied = false;
            RefreshHistoryGroupOptions();
            RefreshCounts();
        }

        if (IsResultVisible && !IsDrawing)
        {
            if (!UsesColumns) RefreshResultItems();
            else if (_lastColumns.Count > 0) ShowColumns(_lastColumns, ResultItems.Count, false);
        }

        if (!IsResultVisible)
            ResultText = ReminderSettings.ReminderText;

        OnPropertyChanged(nameof(ResultFontSize));
        OnPropertyChanged(nameof(ReminderFontSize));
        OnPropertyChanged(nameof(ReminderBrush));
        OnPropertyChanged(nameof(ResultFontFamily));
        OnPropertyChanged(nameof(AnimationEnabled));
        OnPropertyChanged(nameof(AnimationStyle));
        OnPropertyChanged(nameof(AnimationDuration));
        OnPropertyChanged(nameof(ResultText));
        RefreshCounts();
    }

    private void TriggerResultAnimation()
    {
        ResultAnimationRevision++;
    }

    private void RefreshResultItems()
    {
        ResultItems.Clear();
        foreach (var student in _lastResultStudents.Select(CreateResultItem))
            ResultItems.Add(student);

        ResultText = string.Join(SR.M_ResultSeparator, ResultItems.Select(item => item.DisplayText).Where(text => text.Length > 0));
    }

    private async Task ShowPreviewAsync(IReadOnlyList<Student> candidates, int count, string animationMusic, bool allowManualStop)
    {
        if (AnimationSettings.Animation == AnimationMode.NoAnimation)
            return;

        var previewCts = new CancellationTokenSource();
        _previewCts = previewCts;
        var token = previewCts.Token;
        var isManualStop = allowManualStop && AnimationSettings.Animation == AnimationMode.ManualStop;
        var iterations = isManualStop
            ? int.MaxValue
            : Math.Clamp(AnimationSettings.AutoplayCount, 1, 999);
        var delay = PreviewAnimationDuration;

        IsDrawing = true;
        try
        {
            using var stage = DrawExecutionTrace.Measure("roll-call.preview");
            var pool = candidates.ToArray();
            // 首帧音乐可能异步加载，提前冻结预览权重，避免与历史提交并发读取。
            if (pool.Length > 0 && DisplaySettings.ShowWeightTransparency)
                BuildDisplayWeight(pool[0]);
            await PlayAnimationMusicAsync(animationMusic).ConfigureAwait(true);
            if (token.IsCancellationRequested)
                return;

            var clock = new PreviewFrameClock(delay);
            for (var i = 0; i < iterations && !token.IsCancellationRequested; i++)
            {
                _lastResultStudents = DrawTaskObserver.SamplePreview(pool, count);
                RefreshResultItems();
                IsResultVisible = true;
                TriggerPreviewAnimation();
                DrawExecutionTrace.MarkMilestone("preview-first-frame");
                StatusText = isManualStop ? SR.M_Drawing : SR.M_Ready;

                try
                {
                    await clock.WaitAsync(token).ConfigureAwait(true);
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
            _ = _drawAudioService?.StopAnimationMusicAsync(0, immediate: true);
        }
    }

    private void ClearUncommittedPreview()
    {
        _lastResultStudents.Clear();
        _lastColumns = [];
        ResultItems.Clear();
        IsResultVisible = false;
        ResultText = ReminderSettings.ReminderText;
        OnPropertyChanged(nameof(ResultText));
    }

    private void SetDrawCommandRunning(bool value)
    {
        if (_isDrawCommandRunning == value)
            return;

        _isDrawCommandRunning = value;
        if (!value) RefreshPendingLists();
        OnPropertyChanged(nameof(CanEditDrawSettings));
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

    /// <summary>Temporarily aligns the visible roster selector and counters with a proof playback.</summary>
    public IDisposable BeginProofPlayback(
        string? rosterName,
        int candidateCount,
        int resultCount,
        int rosterEntryCount = 0)
    {
        var displayTotalCount = rosterEntryCount > 0 ? rosterEntryCount : candidateCount;
        _playingProof = true;
        var state = new ProofPlaybackDisplayState(
            this,
            SelectedStudentListName,
            _columns,
            DrawCount,
            TotalCount,
            RemainingCount);

        _isApplyingProofPlaybackState = true;
        try
        {
            _columns = [];
            SelectedStudentListName = rosterName is not null && StudentListNames.Contains(rosterName)
                ? rosterName : string.Empty;

            DrawCount = Math.Clamp(resultCount, 1, Math.Max(1, candidateCount));
        }
        finally
        {
            _isApplyingProofPlaybackState = false;
        }

        TotalCount = Math.Max(0, displayTotalCount);
        // The proof may have filtered the roster; keep the remaining count tied to the frozen candidate pool.
        RemainingCount = Math.Max(0, candidateCount);
        NotifyProofPlaybackDisplayState();
        return state;
    }

    private void NotifyProofPlaybackDisplayState()
    {
        OnPropertyChanged(nameof(SelectedStudentListName));
        NotifyListMode();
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
        RollCallPageViewModel owner,
        string selectedStudentListName,
        DrawListKey[] columns,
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
                owner._columns = columns;
                owner.SelectedStudentListName = selectedStudentListName;
                owner.DrawCount = drawCount;
            }
            finally
            {
                owner._isApplyingProofPlaybackState = false;
            }

            owner.TotalCount = totalCount;
            owner.RemainingCount = remainingCount;
            owner.NotifyProofPlaybackDisplayState();
            owner._playingProof = false;
            owner.RefreshPendingLists();
        }
    }

    /// <summary>Replays a stored proof directly in the point-call page without writing history.</summary>
    public async Task PlayProofPlaybackAsync(
        IReadOnlyList<ProofPlaybackCandidate> candidates,
        IReadOnlyList<ProofPlaybackResult> results,
        CancellationToken cancellationToken,
        IReadOnlyList<IReadOnlyList<int>>? playbackFrames = null)
    {
        IsDrawing = true;
        var previousIdPadWidth = _studentIdPadWidth;
        _lastResultWasGroupDraw = _lastResultWasNumber = false;
        _lastResultWasPlayback = true;
        try
        {
            // 学号补零宽度要按证明自己的候选池算：播放期间下拉框虽然显示证明的名单，但档案并没有切换，
            // 沿用当前名单的宽度会把「037」这类学号补成别的位数。
            _studentIdPadWidth = CalculateNumericPadWidth(candidates.Select(candidate => candidate.Id));
            var pool = candidates.Where(IsPlayableCandidate).ToArray();
            var playbackCount = Math.Max(1, results.Count);
            var finalFrame = results.Take(playbackCount)
                .Select(CreatePlaybackStudent)
                .ToList();
            var recordedFrames = ResolveRecordedFrames(candidates, playbackFrames, playbackCount);
            for (var iteration = 0; iteration < 16; iteration++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (recordedFrames is not null)
                {
                    _lastResultStudents = recordedFrames[iteration]
                        .Select(index => CreatePlaybackStudent(candidates[index]))
                        .ToList();
                }
                else
                {
                    _lastResultStudents = BuildPlaybackFrame(pool, playbackCount, iteration, finalFrame);
                }

                RefreshResultItems();
                IsResultVisible = true;
                TriggerPreviewAnimation();
                await Task.Delay(90, cancellationToken).ConfigureAwait(true);
            }

            _lastResultStudents = finalFrame;
            RefreshResultItems();
            ResultText = string.Join(SR.M_ResultSeparator, ResultItems.Select(item => item.DisplayText));
            IsResultVisible = true;
            RemainingCount = Math.Max(0, pool.Length - results.Count);
            OnPropertyChanged(nameof(RemainingCount));
            OnPropertyChanged(nameof(CountSummary));
            TriggerResultAnimation();
            OnPropertyChanged(nameof(ResultText));
        }
        finally
        {
            _studentIdPadWidth = previousIdPadWidth;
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

    private static List<Student> BuildPlaybackFrame(
        IReadOnlyList<ProofPlaybackCandidate> pool,
        int playbackCount,
        int iteration,
        IReadOnlyList<Student> finalFrame)
    {
        if (pool.Count == 0)
            return finalFrame.ToList();

        var offset = iteration % pool.Count;
        return pool.Skip(offset)
            .Concat(pool.Take(offset))
            .Take(playbackCount)
            .Select(CreatePlaybackStudent)
            .ToList();
    }

    private static Student CreatePlaybackStudent(ProofPlaybackCandidate candidate) =>
        CreatePlaybackStudent(candidate.RecordId, candidate.Id, candidate.Name);

    private static Student CreatePlaybackStudent(ProofPlaybackResult result) =>
        CreatePlaybackStudent(result.RecordId, result.Id, result.Name);

    /// <summary>
    ///     Rebuilds the played-back student from the proof's own fields so the display format can print the
    ///     student number and the name in their own slots.
    /// </summary>
    private static Student CreatePlaybackStudent(Guid recordId, string id, string name) =>
        new()
        {
            RecordId = recordId,
            Id = id,
            Name = name
        };

    private void RefreshFilterOptions(bool leavingColumns = false)
    {
        var first = FirstList;
        var changed = (UsesColumns || leavingColumns) && first != _filterSource;
        var group = changed || (leavingColumns && !IsGroupSelectorVisible) ? AllGroupsOption : SelectedGroup;
        var gender = changed || (leavingColumns && !IsGenderSelectorVisible) ? AllGendersOption : SelectedGender;
        var tag = first == _filterSource ? CurrentTagScope : string.Empty;
        var students = GetVisibleStudents().ToList();
        var tags = first is { IsPrize: true } stock
            ? _multiListDraw!.GetStockTags(stock.Name)
            : students.Select(student => student.Tags);
        // 两侧面板清空下拉项时会短暂回写空值，不能据此重算可抽数量或丢失仍有效的筛选。
        _isRefreshingFilters = true;
        try
        {
            _filterSource = first;
            if (changed) _historyGroupDefaultApplied = false;
            DrawFilterOptions.Replace(GroupOptions, students.Select(s => s.Group), AllGroupsOption, DrawGroupsOption);
            DrawFilterOptions.Replace(GenderOptions, students.Select(s => s.Gender), AllGendersOption);
            DrawTagChoice[] options = [DrawTagChoice.All, .. DrawFilterOptions.Names(
                tags.SelectMany(RosterImportParser.SplitTags)).Select(value => new DrawTagChoice(value))];
            if (!TagOptions.SequenceEqual(options))
            {
                TagOptions = options;
                OnPropertyChanged(nameof(TagOptions));
            }
            SelectedTag = TagOptions.FirstOrDefault(option => option.Value == tag) ?? DrawTagChoice.All;
            OnPropertyChanged(nameof(IsTagSelectorVisible));
            SelectedGroup = GroupOptions.Contains(group) ? group : AllGroupsOption;
            SelectedGender = GenderOptions.Contains(gender) ? gender : AllGendersOption;
            RefreshHistoryGroupOptions();
        }
        finally { _isRefreshingFilters = false; }
    }

    /// <summary>
    ///     记录组下拉项 = 默认项 + 当前档案里已存在的记录组。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         组名来自「注册过的组 ∪ 记录上出现过的组名」，因此删掉组登记后旧记录仍会作为选项出现，
    ///         不会让用户手里只剩一个看不到数据的空组。
    ///     </para>
    ///     <para>
    ///         选中项在刷新后仍然存在就保留，否则回落到默认项——但仅在选择器可见时才回写，
    ///         免得隐藏期间把用户的选择悄悄清掉。
    ///     </para>
    /// </remarks>
    private void RefreshHistoryGroupOptions()
    {
        if (!IsHistoryGroupSelectorVisible)
            return;

        IReadOnlyList<string> groups;
        try
        {
            groups = IsMultiList
                ? _historyGroupCatalog.GetGroupSummaries(
                    _columns[0].IsPrize ? HistoryGroupKind.Lottery : HistoryGroupKind.RollCall, _columns[0].Name)
                    .Select(item => item.Name).ToArray()
                : _historyGroupCatalog.GetGroupNames(HistoryGroupKind.RollCall);
        }
        catch (Exception exception)
        {
            // 组目录读不出来时只降级成「只有默认项」，不能连主页面都打不开。
            _logger.LogWarning(exception, "读取点名历史记录组失败。");
            groups = [];
        }

        var selected = SelectedHistoryGroup;
        DrawFilterOptions.Replace(HistoryGroupOptions, groups, DefaultHistoryGroupOption);
        SelectedHistoryGroup = HistoryGroupOptions.Contains(selected) ? selected : DefaultHistoryGroupOption;

        if (_historyGroupDefaultApplied)
            return;

        // 首次可见时把选择器落到「抽取设置 → 抽取」里的默认记录组；此后页面上的切换只是
        // 本次会话的界面状态，绝不回写配置（选择器本身仍然不是持久化设置）。
        _historyGroupDefaultApplied = true;
        ApplyDefaultHistoryGroup();
    }

    /// <summary>把选择器套用到配置里的默认记录组；默认组已不存在时回落到「默认记录组」。</summary>
    private void ApplyDefaultHistoryGroup()
    {
        var configured = FirstList is { IsPrize: true }
            ? Config.EffectiveLotterySettings.HistoryGroup : Config.EffectiveRollCallSettings.HistoryGroup;
        var option = string.IsNullOrWhiteSpace(configured) ? DefaultHistoryGroupOption : configured;
        SelectedHistoryGroup = HistoryGroupOptions.Contains(option) ? option : DefaultHistoryGroupOption;
    }

    private IReadOnlyList<Student> RefreshCounts(bool resetExhaustedColumns = false)
    {
        if (_isRefreshingFilters) return [];
        IReadOnlyList<Student> pool = [];
        using var rules = UseStudentRules();
        _selectedRepeat = Config.EffectiveRollCallSettings.DrawMode;
        if (!UsesColumns) UpdateStudentIdPadWidth();

        if (UsesColumns)
            RefreshColumnCounts(resetExhaustedColumns);
        else if (IsNumberMode)
        {
            var snapshot = _rollCallDrawService.GetNumberSnapshot(NumberRangeStart, NumberRangeEnd);
            TotalCount = snapshot.TotalCount;
            RemainingCount = snapshot.RemainingCount;
            DrawCount = Math.Clamp(DrawCount, 1, Math.Max(1, TotalCount));
            RefreshNumberRemainingList(snapshot.Remaining);
            pool = snapshot.Remaining;
        }
        else
        {
            var snapshot = GetPageSnapshot();
            TotalCount = snapshot.TotalCount;
            RemainingCount = snapshot.RemainingCount;
            DrawCount = Math.Clamp(DrawCount, 1, Math.Max(1, TotalCount));
            RefreshRemainingList(snapshot.Remaining);
            pool = NeedsSupplement ? snapshot.Candidates : snapshot.Remaining;
        }

        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(RemainingCount));
        OnPropertyChanged(nameof(CountSummary));
        OnPropertyChanged(nameof(MaximumDrawCount));
        OnPropertyChanged(nameof(CanDecreaseCount));
        OnPropertyChanged(nameof(CanIncreaseCount));
        OnPropertyChanged(nameof(CanStartDraw));
        OnPropertyChanged(nameof(DrawUnavailableMessage));
        OnPropertyChanged(nameof(IsDrawUnavailableNoticeVisible));
        return pool;
    }

    internal RemainingListSource RemainingLists => new(this,
        () => SelectedLists.Select(key => new DrawChoice(Label(key), key)).ToArray(), CaptureRemainingList);

    // 只读当前列的候选和进度。切换查看列不能激活档案、重置轮次或改动抽取页的筛选。
    internal RemainingListSnapshot CaptureRemainingList(int index = 0)
    {
        var lists = SelectedLists;
        if (index < 0 || index >= lists.Count) return RemainingListSnapshot.Empty;
        var key = lists[index];
        var column = UsesColumns ? CaptureColumns(_columns)[index]
            : new DrawColumnSelection(key, CurrentGroupScope, CurrentGenderScope, CurrentHistoryGroup, IsGroupDraw, CurrentTagScope);
        var name = Label(key);
        var course = _linkageDrawCoordinator.GetCourseName();
        if (key.IsPrize)
        {
            var stock = _multiListDraw!.ReadStockProgress(column, course);
            return RemainingListSnapshot.ForPrizes(name, column.Tag, stock,
                (prize, _) => string.IsNullOrWhiteSpace(prize.Name) ? prize.Id : prize.Name);
        }

        using var rules = _rules?.Use(key);
        var snapshot = _rollCallDrawService.ReadSnapshot(column.Group, column.Gender, column.DrawGroups,
            course, key.Name, tag: column.Tag);
        var filters = new[] { column.Group, column.Gender, column.Tag };
        var padWidth = UsesColumns ? CalculateNumericPadWidth(snapshot.Candidates.Select(s => s.Id)) : _studentIdPadWidth;
        return RemainingListSnapshot.ForMembers(name, string.Join(" · ", filters.Where(s => s.Length > 0)),
            snapshot, column.DrawGroups, student => CreateRemainingItem(student, column.DrawGroups, padWidth));
    }

    /// <summary>数字模式的剩余名单：每张票的显示文本就是数字本身，不带编号/名称格式。</summary>
    private void RefreshNumberRemainingList(IReadOnlyList<Student> remaining)
    {
        RemainingItems.Clear();
        foreach (var item in remaining
                     .OrderForList()
                     .Select(student => new RollCallRemainingItem(
                         student.Name,
                         student.Id,
                         student.Name,
                         student.Group,
                         student.Gender,
                         student.Tags)))
            RemainingItems.Add(item);
    }

    private void RefreshRemainingList(IEnumerable<Student> remaining)
    {
        RemainingItems.Clear();
        foreach (var item in remaining
                       .OrderForList()
                       .Select(CreateRemainingItem))
            RemainingItems.Add(item);
    }

    private IReadOnlyList<Student> RefreshDrawPool()
    {
        // 剩余计数和预览取自同一快照，只有整轮耗尽才需要重读。
        var pool = RefreshCounts();
        if (RemainingCount > 0 || TotalCount <= 0 || HasFilter) return pool;
        var reset = IsNumberMode
            ? _rollCallDrawService.ResetNumbersIfExhausted(NumberRangeStart, NumberRangeEnd)
            : _rollCallDrawService.ResetIfExhausted(
                CurrentGroupScope, CurrentGenderScope, IsGroupDraw, _linkageDrawCoordinator.GetCourseName(), SelectedStudentListName);
        if (!reset) return pool;
        pool = RefreshCounts();
        MainView.ShowSuccessToast(SR.M_AutoResetDone);
        return pool;
    }

    /// <summary>
    ///     动画候选和剩余统计都读取共享档案；闪抽等其它会话可能已把共享档案切到别的名单，
    ///     抽取前必须先切回本页选中的名单，否则动画/候选会取自错误名单。
    /// </summary>
    private void EnsureActiveProfileMatchesSelection()
    {
        if (string.IsNullOrWhiteSpace(SelectedStudentListName)
            || string.Equals(_profileService.StudentListConfig?.Name, SelectedStudentListName, StringComparison.Ordinal))
            return;

        _rollCallDrawService.SwitchList(SelectedStudentListName, persistAsDefault: false);
    }

    private IEnumerable<Student> GetVisibleStudents()
    {
        return CurrentStudentList?.Students.Where(student => student.IsCandidate) ?? [];
    }

    private IReadOnlyList<Student> BuildGroupPresentationCandidates(IReadOnlyList<Student> candidates)
    {
        if (!IsGroupDraw)
            return candidates;

        var tag = CurrentTagScope;
        var groups = GroupDrawCandidates.Build(GetVisibleStudents().Where(s => DrawCandidateFilter.MatchesTag(s.Tags, tag)), CurrentGenderScope)
            .ToDictionary(group => group.Name, StringComparer.Ordinal);
        var random = new CryptoRandomSource();
        return candidates.Select(candidate =>
        {
            if (!groups.TryGetValue(candidate.Group, out var group))
                return candidate;

            return GroupDrawCandidates.SampleMember(group, random) ?? candidate;
        }).ToArray();
    }

    private RollCallDrawSnapshot GetPageSnapshot() =>
        _rollCallDrawService.GetDrawSnapshot(CurrentGroupScope, CurrentGenderScope, IsGroupDraw,
            _linkageDrawCoordinator.GetCourseName(), SelectedStudentListName, CurrentTagScope);

    public void ResetForCourseLinkage()
    {
        if (UsesColumns) ClearPresentation();
        else ResetDrawHistoryCore();
    }

    private static Dictionary<Student, double> BuildWeightSnapshot(
        IReadOnlyCollection<Student> drawnStudents,
        IReadOnlyDictionary<Guid, double> frozenWeights)
    {
        // 权重快照取自 proof 冻结输入，避免提交时重算与证明分叉。
        Dictionary<Student, double> snapshot = [];
        foreach (var student in drawnStudents)
        {
            ProfileRecordIdentity.EnsureRecordId(student);
            snapshot[student] = frozenWeights.GetValueOrDefault(student.RecordId, 1.0);
        }

        return snapshot;
    }

    private RollCallResultItem CreateResultItem(Student student) => CreateResultItem(student, false);

    private RollCallResultItem CreateResultItem(Student student, bool inColumn, bool groupColumn = false)
    {
        var content = MainContent;
        var showImage = content.HasFlag(ResultContent.Image);
        var display = FormatResult(student, content, inColumn, groupColumn);
        var weight = inColumn || !DisplaySettings.ShowWeightTransparency ? 1 : BuildDisplayWeight(student);
        var accentBrush = ResolveAccentBrush();
        return new RollCallResultItem(
            display,
            student.Name,
            student.Id,
            student.Group,
            student.Gender,
            student.Tags,
            ResultDisplayHints.ShowTags(content, display, student.Tags),
            accentBrush,
            DrawColorHelper.ResolveTextBrush(accentBrush, Config.Appearance.Theme),
            inColumn ? 1 : BuildResultOpacity(weight),
            !inColumn && DisplaySettings.ShowWeightTransparency,
            string.Format(SecRandom.Langs.Common.Resources.C_DrawWeight, weight),
            showImage ? BuildImage(student) : null,
            showImage,
            StudentImageSettings.StudentImagePosition,
            AvatarInitialResolver.Resolve(student.Name, student.Id),
            StudentImageSettings.StudentImageSize);
    }

    private string FormatResult(Student student, ResultContent content, bool inColumn = false, bool groupColumn = false)
    {
        var id = inColumn || _lastResultWasNumber ? student.Id : FormatNumericId(student.Id, _studentIdPadWidth);
        return ResultPresentation.Format(content, student.Name, id, student.Group, inColumn ? groupColumn : _lastResultWasGroupDraw,
            Config.EffectiveRollCallSettings.GroupMemberDisplay != GroupMemberDisplayMode.GroupAndMemberWithDash,
            student.Tags);
    }

    private RollCallRemainingItem CreateRemainingItem(Student student) =>
        CreateRemainingItem(student, IsGroupDraw, _studentIdPadWidth);

    private RollCallRemainingItem CreateRemainingItem(Student student, bool group, int padWidth) => new(
        group ? student.Group : FormatMember(student, padWidth), student.Id, student.Name,
        group ? "" : student.Group, student.Gender, student.Tags);

    private string FormatGroupResult(Student student)
    {
        var group = student.Group;
        var member = student.Name == group ? string.Empty : student.Name;
        return Config.EffectiveRollCallSettings.GroupMemberDisplay switch
        {
            GroupMemberDisplayMode.GroupOnly => group,
            GroupMemberDisplayMode.GroupAndMemberOnSeparateLines when !string.IsNullOrWhiteSpace(member) => $"{group}\n{member}",
            GroupMemberDisplayMode.GroupAndMemberWithDash when !string.IsNullOrWhiteSpace(member) => $"{group} - {member}",
            _ => group
        };
    }

    private string FormatStudent(Student student) =>
        _lastResultWasGroupDraw ? FormatGroupResult(student) : FormatMember(student, _studentIdPadWidth);

    private string FormatMember(Student student, int padWidth)
    {
        // 数字票的 Id 与 Name 是同一个号码，套用"编号 + 名称"的显示格式会得到「7 7」这种结果，
        // 所以号码直接显示一次。这里按学生自身判定而不是记住上一次抽取的模式：切换名单后，
        // 上一次数字结果与剩余列表还要按各自的数据正确显示。
        var rawId = student.Id.Trim();
        var name = student.Name.Trim();
        if (rawId.Length > 0 && string.Equals(rawId, name, StringComparison.Ordinal) && int.TryParse(name, out _))
            return name;

        var id = FormatNumericId(student.Id, padWidth);
        return DisplaySettings.DisplayFormat switch
        {
            DisplayFormatMode.Id => string.IsNullOrWhiteSpace(id) ? name : id,
            DisplayFormatMode.Name => string.IsNullOrWhiteSpace(name) ? id : name,
            _ => string.IsNullOrWhiteSpace(id) ? name : $"{id} {name}".Trim()
        };
    }

    private IBrush BuildReminderBrush()
    {
        var color = ReminderSettings.ReminderTextColor;
        color = Color.FromArgb((byte)Math.Clamp(ReminderSettings.ReminderTextOpacity * 255 / 100, 0, 255),
            color.R, color.G, color.B);
        return new SolidColorBrush(color);
    }

    private double BuildDisplayWeight(Student student)
    {
        if (_lastResultWasGroupDraw || _lastResultWasNumber)
            return 1;
        if (Config.EffectiveRollCallSettings.DrawType != DrawType.Fair)
            return 1;

        // 显示的权重要和真正抽取时读到的是同一份历史：锁定记录组时只看该组的记录，
        // 否则结果卡片上的权重会按全局历史算，选中组的同学权重看起来完全没变。
        _displayWeightCache ??= _drawEngine.CalculateStudentWeight(
                GetVisibleStudents().ToList(),
                courseName: _linkageDrawCoordinator.GetCourseName(),
                historyGroup: CurrentHistoryGroup)
            .ToDictionary(candidate => candidate.Candidate, candidate => candidate.Weight);
        return _displayWeightCache.GetValueOrDefault(student, 1);
    }

    private double BuildResultOpacity(double weight)
    {
        if (!DisplaySettings.ShowWeightTransparency || Config.EffectiveRollCallSettings.DrawType != DrawType.Fair)
            return 1;

        return Math.Clamp(0.42 + Math.Min(weight, 3) / 3 * 0.58, 0.42, 1);
    }

    private IBrush? ResolveAccentBrush()
    {
        return DrawColorHelper.ResolveAccentBrush(
            ColorSettings.AnimationColorTheme,
            ColorSettings.AnimationFixedColor,
            Config.Appearance.Theme);
    }

    private void UpdateStudentIdPadWidth()
    {
        _studentIdPadWidth = CalculateNumericPadWidth(CurrentStudentList?.Students.Select(student => student.Id) ?? []);
    }

    private static int CalculateNumericPadWidth(IEnumerable<string> values)
    {
        return values
            .Where(value => int.TryParse(value, out _))
            .Select(value => value.Trim().Length)
            .DefaultIfEmpty(0)
            .Max();
    }

    private static string FormatNumericId(string value, int width)
    {
        var trimmed = value.Trim();
        return width > 0 && int.TryParse(trimmed, out var number)
            ? number.ToString($"D{width}", CultureInfo.CurrentCulture)
            : trimmed;
    }

    private static Bitmap? BuildImage(Student student)
    {
        var settings = student.GetAttachedObject<DrawImageAttachedSettings>(
            Guid.Parse(GlobalConstants.DrawImageAttachedSettings));
        if (settings is not { IsAttachSettingsEnabled: true } || string.IsNullOrWhiteSpace(settings.ImagePath))
            return null;

        return DrawImageCache.Load(DataPathReference.Resolve(settings.ImagePath, Utils.DataRoot));
    }

    private Task PlayAnimationMusicAsync(string animationMusic)
    {
        return _drawAudioService?.StartAnimationMusicAsync(
            animationMusic,
            MusicSettings.AnimationMusicVolume,
            MusicSettings.AnimationMusicFadeIn,
            MusicSettings.AnimationMusicLoop) ?? Task.CompletedTask;
    }

    private async Task PlayResultMusicAsync(Student? musicTarget)
    {
        if (_drawAudioService is null)
            return;

        await _drawAudioService.TransitionToResultMusicAsync(
            DrawMusicAttachedSettingsResolver.GetResultMusic(musicTarget, MusicSettings.ResultMusic),
            MusicSettings.ResultMusicVolume,
            MusicSettings.ResultMusicFadeIn,
            MusicSettings.ResultMusicFadeOut,
            MusicSettings.AnimationMusicFadeOut).ConfigureAwait(false);
    }

    private FontFamily BuildResultFontFamily()
    {
        var font = DisplaySettings.UseGlobalFont == UseGlobalFontMode.Custom
            ? DisplaySettings.CustomFont
            : Config.Appearance.Font;

        if (string.Equals(font, "MiSans", StringComparison.OrdinalIgnoreCase))
            font = "avares://SecRandom/Assets/Fonts/MiSans/#MiSans";

        return new FontFamily(font);
    }

    private string ToStatusMessage(DrawStatus status)
    {
        _logger.LogWarning("Roll-call draw failed with status {Status}.", status);
        return status switch
        {
            DrawStatus.NoCandidates => SR.M_NoCandidates,
            DrawStatus.NoEligibleCandidates => SR.M_NoEligibleCandidates,
            DrawStatus.RepeatLimitExhausted => SR.M_RepeatLimitExhausted,
            DrawStatus.InvalidWeight => SR.M_InvalidWeight,
            _ => SR.M_DrawFailed
        };
    }

}

public sealed record RollCallResultItem(
    string DisplayText,
    string Name,
    string Id,
    string Group,
    string Gender,
    string Tags,
    bool IsTagsVisible,
    IBrush? AccentBrush,
    IBrush TextBrush,
    double Opacity,
    bool IsWeightVisible,
    string WeightText,
    Bitmap? Image,
    bool IsImageEnabled,
    StudentImagePositionMode ImagePosition,
    string Initial,
    int ImageSize)
{
    public bool IsImageVisible => IsImageEnabled && Image is not null;
    public IReadOnlyList<DrawResultCell>? Cells { get; init; }
    public bool IsGrouped => Cells is not null;
    public bool ImageOnly => IsImageEnabled && string.IsNullOrWhiteSpace(DisplayText) && !IsTagsVisible;
    public bool IsSingleImage => ImageOnly && !IsGrouped;
    public bool IsSingleCard => !IsGrouped && !ImageOnly;
    public Bitmap? CardBackgroundImage => IsSingleCard && IsImageEnabled && ImagePosition == StudentImagePositionMode.CardBackground
        ? Image : null;
    public bool IsInlineImage => !ImageOnly && IsImageEnabled && ImagePosition != StudentImagePositionMode.CardBackground;
    public bool IsPlaceholderVisible => IsInlineImage && Image is null;
    public double InitialFontSize => ImageSize * 0.5;
    public Orientation ImageLayoutOrientation => ImagePosition is StudentImagePositionMode.Left or StudentImagePositionMode.Right
        ? Orientation.Horizontal
        : Orientation.Vertical;
    public bool IsImageBeforeText => IsInlineImage && ImagePosition is StudentImagePositionMode.Left or StudentImagePositionMode.Top;
    public bool IsImageAfterText => IsInlineImage && ImagePosition is StudentImagePositionMode.Right or StudentImagePositionMode.Bottom;
}

public sealed record RollCallRemainingItem(
    string DisplayText,
    string Id,
    string Name,
    string Group,
    string Gender,
    string Tags)
{
    internal bool Available { get; init; } = true;
    internal int DrawnCount { get; init; }
    public string StatusText { get; init; } = "";
    public bool HasStatus => StatusText.Length > 0;
    public bool IsDimmed => !Available;
    public string Details => string.Join(" · ", new[] { Gender, Group, Tags }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public bool HasDetails => IsGroupVisible || IsTagsVisible || !string.IsNullOrWhiteSpace(Gender);
    public string CountText { get; init; } = "";
    public bool IsCountVisible => CountText.Length > 0;
    public bool IsGroupVisible => !string.IsNullOrWhiteSpace(Group);
    public bool ShowGroupLine => IsGroupVisible && !HasStatus;
    public string CardTags => HasStatus && IsGroupVisible ? (IsTagsVisible ? $"{Group} · {Tags}" : Group) : Tags;
    public bool ShowCardTags => IsTagsVisible || (HasStatus && IsGroupVisible);
    public bool IsTagsVisible => !string.IsNullOrWhiteSpace(Tags);

    internal bool Matches(string term) => DisplayText.Contains(term, StringComparison.CurrentCultureIgnoreCase)
        || Id.Contains(term, StringComparison.CurrentCultureIgnoreCase)
        || Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)
        || Group.Contains(term, StringComparison.CurrentCultureIgnoreCase)
        || Tags.Contains(term, StringComparison.CurrentCultureIgnoreCase);
}

internal static class ResultDisplayHints
{
    public static bool ShowTags(ResultContent content, string title, string tags) =>
        content.HasFlag(ResultContent.Tags) && !string.IsNullOrWhiteSpace(tags) && title != tags.Trim();

    public static bool NeedsImages(SecRandom.Core.Models.MainConfigModel config, NotificationService? notifications,
        NotificationSettingsType kind) => ResultPresentation.Resolve(config, kind) == ResultContent.Image
        || notifications?.UsesFullscreenNotificationService(kind) == true &&
           ResultPresentation.Resolve(config, kind, fullscreen: true) == ResultContent.Image
        || notifications?.UsesBuiltInNotificationService(kind) == true &&
           ResultPresentation.Resolve(config, kind, floating: true) == ResultContent.Image;

    public static void WarnIfMissing(IEnumerable<FullscreenResultItem> candidates)
    {
        var missing = FullscreenNotificationComposer.CountMissingImages(candidates);
        if (missing > 0)
            MainView.ShowToast(string.Format(RollCallPageViewModel.Text("M_MissingImages"), missing), FAInfoBarSeverity.Warning);
    }
}
