using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
using Microsoft.Extensions.Logging;
using SecRandom.Core;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Abstraction.Services.Presentation;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Interfaces;
using SecRandom.Core.Models.AttachedSettings;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs.Picking;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.FloatingWindow;
using SecRandom.Core.Services.Linkage;
using SecRandom.Core.Services.Presentation;
using SecRandom.Core.Services.Profiles;
using SecRandom.Core.Services.Verification;
using SecRandom.Helpers;
using QuickDrawResources = SecRandom.Langs.MainPages.QuickDraw.Resources;
using SecRandom.Services.ControlNode;
using SecRandom.Services.Draw;
using SecRandom.Services.Linkage;
using SecRandom.Services.Notification;
using SecRandom.Services.Security;
using SecRandom.Services.Verification;
using SecRandom.ViewModels;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;
using SecRandom.Shared.Extensions;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.ViewModels.MainPages;

public sealed partial class QuickDrawPageViewModel : ViewModelBase, IDisposable
{
    private readonly DrawEngine _drawEngine;
    private readonly IProfileService _profileService;
    private readonly QuickDrawDrawService? _quickDrawDrawService;
    private readonly MultiListDrawService? _listDraw;
    private DrawListKey _selectedList;
    private bool _drawingStock;
    private readonly DrawAudioService _drawAudioService;
    private readonly ILogger<QuickDrawPageViewModel> _logger;
    private readonly ISecurityService _securityService;
    private readonly LinkageDrawCoordinator _linkageDrawCoordinator;
    private readonly CourseRosterMappingService? _courseRosterMapping;
    private readonly IHistoryGroupCatalog _historyGroupCatalog;
    private readonly IProfileCatalogManager? _profileCatalogManager;
    private readonly IVoiceAnnouncementService? _voiceAnnouncementService;
    private readonly NotificationService? _notificationService;
    private bool _isDrawCommandRunning;
    private bool _isCoolingDown;
    private CancellationTokenSource? _previewCts;
    private int? _notificationAutoCloseTime;
    private int _drawBlockedNoticeRevision;
    private HistoryGroupScope _historyGroupScope;
    private IReadOnlyDictionary<Student, double>? _displayWeightCache;
    private bool _suppressNotificationPresentation;
    private IReadOnlyList<Student> _lastResultStudents = [];
    private string _drawDisplayName = string.Empty;
    private bool _drawingNumbers;

    [ObservableProperty] private string _selectedStudentListName = string.Empty;
    [ObservableProperty] private string _statusText = QuickDrawResources.M_Ready;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowStatus))] private bool _isResultVisible;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowStatus))] private bool _isImageOnly;
    public bool ShowStatus => !IsResultVisible && !IsImageOnly;
    [ObservableProperty] private int _resultGroupSize = 1;
    [ObservableProperty] private int _previewAnimationRevision;
    [ObservableProperty] private int _resultAnimationRevision;
    [ObservableProperty] private int _notificationDisplayRevision;
    [ObservableProperty] private bool _isDrawing;
    [ObservableProperty] private string _drawBlockedNotice = string.Empty;
    [ObservableProperty] private Student? _lastDrawnStudent;

    private readonly RosterRuleService? _rules;
    public QuickDrawPageViewModel(
        MainConfigHandler configHandler,
        DrawEngine drawEngine,
        IProfileService profileService,
        DrawAudioService drawAudioService,
        ILogger<QuickDrawPageViewModel> logger,
        ISecurityService securityService,
        LinkageDrawCoordinator linkageDrawCoordinator,
        IHistoryGroupCatalog historyGroupCatalog,
        IVoiceAnnouncementService? voiceAnnouncementService = null,
        NotificationService? notificationService = null,
        IProfileCatalogManager? profileCatalogManager = null,
        CourseRosterMappingService? courseRosterMapping = null,
        SecRandom.Core.Services.FeatureConfiguration.FeatureRuntimeSnapshot? features = null,
        QuickDrawDrawService? quickDrawDrawService = null,
        RosterRuleService? rules = null,
        MultiListDrawService? listDraw = null)
        : base(configHandler)
    {
        _rules = rules;
        _listDraw = listDraw;
        _features = features;
        _drawEngine = drawEngine;
        _profileService = profileService;
        _quickDrawDrawService = quickDrawDrawService;
        _drawAudioService = drawAudioService;
        _logger = logger;
        _securityService = securityService;
        _linkageDrawCoordinator = linkageDrawCoordinator;
        _courseRosterMapping = courseRosterMapping;
        _historyGroupCatalog = historyGroupCatalog;
        _profileCatalogManager = profileCatalogManager;
        _voiceAnnouncementService = voiceAnnouncementService;
        _notificationService = notificationService;
        ResultItems.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ResultFontSize));
        Config.EffectiveQuickDrawSettings.PropertyChanged += SettingsOnPropertyChanged;
        Config.EffectiveDefaultDrawSettings.PropertyChanged += SettingsOnPropertyChanged;
        if (_courseRosterMapping is not null)
            _courseRosterMapping.SelectionChanged += CourseRosterSelectionChanged;
        RefreshStudentLists();
        RefreshHistoryGroupScope();
    }

    public ObservableCollection<string> StudentListNames { get; } = [];
    public ObservableCollection<QuickDrawResultItem> ResultItems { get; } = [];

    /// <summary>Students of the most recent draw, exposed so plugins can present the result themselves.</summary>
    public IReadOnlyList<Student> LastResultStudents => _lastResultStudents;

    /// <summary>
    ///     上一次结果的展示文本（按「显示格式」把编号和名称拼好），暴露给插件，
    ///     让插件牌面上的字和主程序内置结果卡完全一致。
    /// </summary>
    public IReadOnlyList<string> LastResultDisplayTitles =>
        LastResultStudents.Select(FormatStudent).ToArray();
    private readonly SecRandom.Core.Services.FeatureConfiguration.FeatureRuntimeSnapshot? _features;
    public bool IsQuickDrawAvailable => _features?.IsEnabled(SecRandom.Core.Services.FeatureConfiguration.StartupFeatureCatalog.QuickDraw) != false;
    public bool CanStartDraw => IsQuickDrawAvailable && (IsDrawing || (!_isDrawCommandRunning && !_isCoolingDown
        && (RosterSelection.IsNone(SelectedStudentListName) || RosterSelection.IsUsable(SelectedStudentListName))));
    public bool IsDrawBlockedNoticeVisible => !string.IsNullOrWhiteSpace(DrawBlockedNotice);
    public bool ShouldPresentNotificationResult => !_suppressNotificationPresentation;
    public string DrawButtonText => IsDrawing ? QuickDrawResources.C_Stop : QuickDrawResources.C_Start;

    /// <summary>
    ///     上一次结果还在展示（"抽取后禁用"的秒数内）。悬浮窗单击/长按触发的闪抽在这段时间里
    ///     要直接忽略，否则连点会把刚抽出来的结果顶掉。
    /// </summary>
    public bool IsCoolingDown => _isCoolingDown;

    /// <summary>
    ///     闪抽是否真的锁定了某个具名记录组（悬浮窗只在此时显示提示）。
    /// </summary>
    /// <remarks>
    ///     「默认记录组」不显示提示：它只算未分组的记录，对从不分组的用户来说就是全部历史，
    ///     此时再往悬浮窗上写一行范围提示只是噪音。
    /// </remarks>
    public bool IsHistoryGroupHintVisible => !_drawingNumbers && !string.IsNullOrEmpty(_historyGroupScope.Group);

    /// <summary>悬浮窗显示的记录组提示文本：解析后的组名，而不是配置里的原值。</summary>
    public string HistoryGroupHintText => _historyGroupScope.Group ?? string.Empty;

    /// <summary>配置里那个组已经不存在，本次闪抽按默认记录组计算。</summary>
    public bool IsHistoryGroupMissingHintVisible => !_drawingNumbers && _historyGroupScope.ConfiguredGroupMissing;
    public double ResultFontSize
    {
        get
        {
            var scale = ResultItems.Count switch
            {
                <= 1 => 1.24,
                2 => 1.18,
                3 => 1.12,
                4 => 1.06,
                _ => 1
            };
            return Math.Clamp(DisplaySettings.FontSize * scale, 1, 300);
        }
    }
    public FontFamily ResultFontFamily => BuildResultFontFamily();
    public bool AnimationEnabled => AnimationSettings.Animation != AnimationMode.NoAnimation;
    public DrawAnimationStyleMode AnimationStyle => AnimationSettings.AnimationStyle;
    
public string PluginAnimationId => AnimationSettings.PluginAnimationId;
    public int AnimationDuration => 250;
    public int PreviewAnimationDuration => AnimationSettings.Animation == AnimationMode.AutoPlay
        ? Math.Clamp(AnimationSettings.AnimationInterval, 1, 10000)
        : 80;
    public int ResultAutoCloseTime => _notificationAutoCloseTime ?? 0;

    private DrawSettingsConfigBase DisplaySettings =>
        Config.GetOverrideDrawSettings(DrawSettingsType.QuickDraw, OverridableDrawSettingsType.Display);

    private DrawSettingsConfigBase AnimationSettings =>
        Config.GetOverrideDrawSettings(DrawSettingsType.QuickDraw, OverridableDrawSettingsType.Animation);

    private DrawSettingsConfigBase ColorSettings =>
        Config.GetOverrideDrawSettings(DrawSettingsType.QuickDraw, OverridableDrawSettingsType.Color);

    private DrawSettingsConfigBase StudentImageSettings =>
        Config.GetOverrideDrawSettings(DrawSettingsType.QuickDraw, OverridableDrawSettingsType.StudentImage);

    private DrawSettingsConfigBase MusicSettings =>
        Config.GetOverrideDrawSettings(DrawSettingsType.QuickDraw, OverridableDrawSettingsType.Music);

    private DrawSettingsConfigBase VoiceAnnouncementSettings =>
        Config.GetOverrideDrawSettings(DrawSettingsType.QuickDraw, OverridableDrawSettingsType.VoiceAnnouncement);

    partial void OnSelectedStudentListNameChanged(string value) => OnPropertyChanged(nameof(CanStartDraw));

    partial void OnIsDrawingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStartDraw));
        OnPropertyChanged(nameof(DrawButtonText));
    }

    partial void OnDrawBlockedNoticeChanged(string value) => OnPropertyChanged(nameof(IsDrawBlockedNoticeVisible));

    public void ShowDrawBlockedNotice(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        void Show()
        {
            var revision = ++_drawBlockedNoticeRevision;
            DrawBlockedNotice = message;
            DispatcherTimer.RunOnce(() =>
            {
                if (_drawBlockedNoticeRevision == revision)
                    DrawBlockedNotice = string.Empty;
            }, TimeSpan.FromSeconds(6));
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            Show();
            return;
        }

        // Authorization can finish on a worker thread. Wait until the bound property is
        // visible on the UI thread so the floating-window caller can open the notice
        // immediately instead of racing the dispatcher queue.
        Dispatcher.UIThread.InvokeAsync(Show).GetAwaiter().GetResult();
    }

    public void ShowDrawAuthorizationNotice(
        LinkageDrawGate gate,
        string? detail,
        Action<string>? showNotice = null)
    {
        var message = gate switch
        {
            LinkageDrawGate.BlockedByClassTime => detail ?? QuickDrawResources.M_DrawAuthorizationDenied,
            LinkageDrawGate.BlockedByRemoteLock => QuickDrawResources.M_DrawLocked,
            _ => QuickDrawResources.M_DrawAuthorizationDenied
        };
        (showNotice ?? (value => DesktopDrawNotice.Show(value)))(message);
    }

    public void ShowCooldownNotice(Action<string>? showNotice = null)
        => (showNotice ?? (value => DesktopDrawNotice.Show(value)))(QuickDrawResources.M_Cooldown);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task StartDrawAsync()
    {
        if (!IsQuickDrawAvailable) return;
        if (IsDrawing)
        {
            StopPreview();
            return;
        }

        if (_isCoolingDown || _isDrawCommandRunning)
        {
            if (_isCoolingDown)
                ShowCooldownNotice();
            return;
        }

        if (!await _linkageDrawCoordinator.AuthorizeAsync(
                SecurityOperation.QuickDrawStart,
                () => Task.CompletedTask,
                onBlocked: (gate, detail) => ShowDrawAuthorizationNotice(gate, detail)))
            return;
        await StartAuthorizedTriggeredDrawAsync();
    }

    public Task<bool> AuthorizeTriggeredDrawAsync(Action<LinkageDrawGate, string?>? onBlocked = null) => _linkageDrawCoordinator.AuthorizeAsync(
        SecurityOperation.QuickDrawStart,
        () => Task.CompletedTask,
        onBlocked: onBlocked ?? ((gate, detail) => ShowDrawAuthorizationNotice(gate, detail)));

    /// <summary>
    ///     触发一次闪抽；<paramref name="count" /> 是浮窗长按快选选好的人数（默认 1 人）。
    /// </summary>
    public Task StartAuthorizedTriggeredDrawAsync(int count = 1) => StartDrawCoreAsync(count, allowManualStop: true);

    internal Task StartAuthorizedTriggeredDrawAsync(int count, CapsuleAnchor origin) =>
        StartDrawCoreAsync(count, allowManualStop: true, origin: origin);

    private async Task StartDrawCoreAsync(int count, bool allowManualStop, CapsuleAnchor? origin = null)
    {
        if (!IsQuickDrawAvailable || IsDrawing || _isDrawCommandRunning)
            return;

        if (_isCoolingDown)
        {
            ShowCooldownNotice();
            return;
        }

        using var drawTrace = DrawExecutionTrace.Begin(_logger, "quick-draw");
        ClearNotificationPresentation();
        ResultItems.Clear();
        SetLastDrawnStudents([]);
        IsResultVisible = false;
        bool hasActiveList;
        using (DrawExecutionTrace.Measure("quick-draw.profile-selection"))
            hasActiveList = TryLoadDefaultList();
        if (!hasActiveList)
        {
            ShowDrawBlockedNotice(StatusText);
            return;
        }

        var courseName = _linkageDrawCoordinator.GetCourseName();
        var list = _selectedList;
        var listName = list.Name;
        _drawingStock = list.IsPrize;
        _drawingNumbers = RosterSelection.IsNone(listName);
        IsImageOnly = QuickDrawContent == ResultContent.Image;
        ResultGroupSize = 1;
        using var scope = _drawingNumbers ? null : _rules?.Use(list);
        _drawDisplayName = _drawingNumbers ? SecRandom.Langs.MainPages.RollCall.Resources.O_NoList : listName;
        OnPropertyChanged(nameof(IsHistoryGroupHintVisible));
        OnPropertyChanged(nameof(IsHistoryGroupMissingHintVisible));
        var stockColumn = new DrawColumnSelection(list) { StockChannel = DrawPresentationChannel.QuickDraw };
        LotteryDrawSnapshot? stock = null;
        RollCallNumberSnapshot? numbers;
        IReadOnlyList<Student> candidates;
        using (DrawExecutionTrace.Measure("quick-draw.page-candidate-pool"))
        {
            numbers = _drawingNumbers ? _quickDrawDrawService?.GetNumbersForDraw() : null;
            if (list.IsPrize && _listDraw is not null)
            {
                _listDraw.Prepare(stockColumn, courseName);
                stock = _listDraw.GetStockSnapshot(stockColumn, courseName);
            }
            candidates = list.IsPrize ? stock?.Remaining.Select(DrawColumn.ToDisplayStudent).ToArray() ?? []
                : _drawingNumbers ? numbers?.Remaining ?? []
                : _quickDrawDrawService?.GetCandidatesForDraw(listName, courseName) ?? [];
        }
        if (candidates.Count == 0)
        {
            StatusText = _drawingNumbers ? QuickDrawResources.M_DrawFailed : QuickDrawResources.M_NoMembers;
            ShowDrawBlockedNotice(StatusText);
            return;
        }

        // 浮窗长按快选最多一次 5 人；候选不足时按实际人数收窄，绝不向抽样层要超过池子大小的数量。
        // 库存按剩余份数限制数量，同一条目可以有多份。
        count = Math.Clamp(count, 1, Math.Min(QuickDrawLongPressGesture.MaxCount, stock?.RemainingCount ?? candidates.Count));
        _displayWeightCache = null;
        // 关闭后抽取期间不显示"正在抽取"：动画已经在动，多一行字反而会在结果落定前跳一次版
        StatusText = Config.QuickDrawSettings.ShowDrawingStatus ? QuickDrawResources.M_Drawing : string.Empty;
        _notificationAutoCloseTime = null;
        SetDrawCommandRunning(true);
        var textLibraryId = numbers is not null ? null
            : list.IsPrize ? SecRandom.Core.Services.Notification.TextLibraryBinding.Get(_profileCatalogManager?.LoadPrizeList(listName))
            : SecRandom.Core.Services.Notification.TextLibraryBinding.Get(_profileService.CurrentStudentList);
        IReadOnlyList<FullscreenResultItem> fullscreenPool = [];
        // 全屏渠道要显示"还剩几人/共几人"，闪抽没有像点名页那样的 TotalCount/RemainingCount 属性，
        // 所以在这里按抽前的候选快照算一次：总数=名单里可抽的人，剩余=当前这次能抽到的人。
        var fullscreenTotalCount = stock?.TotalCount ?? numbers?.TotalCount
            ?? (_profileService.CurrentStudentList?.Students ?? []).Count(student => student.IsCandidate);
        var fullscreenRemainingCount = stock?.RemainingCount ?? candidates.Count;
        try
        {
            if (_notificationService is not null
                && _notificationService.UsesFullscreenNotificationService(NotificationSettingsType.QuickDraw))
            {
                fullscreenPool = stock is null ? FullscreenNotificationComposer.MapStudents(candidates, isNumber: _drawingNumbers)
                    : FullscreenNotificationComposer.MapPrizes(stock.Remaining, sourceKey: "prize:" + listName);
                _notificationService.BeginFullscreenPresentation(
                    NotificationSettingsType.QuickDraw,
                    FullscreenNotificationComposer.CreateSeed(
                        NotificationSettingsType.QuickDraw,
                        fullscreenPool,
                        fullscreenTotalCount,
                        fullscreenRemainingCount,
                        _drawDisplayName));
            }

            // 记录组与候选池在同一刻冻结（和点名页一致）：抽取中途改设置不会让这一轮读到另一个组的历史。
            var historyGroup = numbers is null ? ResolveQuickDrawHistoryGroup() : null;
            var orchestrationPlan = stock is null && numbers is null ? _quickDrawDrawService?.PrepareOrchestrationPlan(
                listName, candidates, courseName, historyGroup) : null;
            if (orchestrationPlan is { Order.Count: > 0 })
                count = Math.Min(count, orchestrationPlan.Order.Count);

            if (stock is null && numbers is null && AnimationSettings.Animation != AnimationMode.NoAnimation &&
                DisplaySettings.ShowWeightTransparency && !IsImageOnly &&
                _notificationService?.UsesBuiltInNotificationService(NotificationSettingsType.QuickDraw) == true)
                BuildDisplayWeight(candidates[0]);

            // 先请求建窗，后台同时完成抽取。预览仍等定位和采色结束后再显示。
            var windowTask = PreparePreviewWindowAsync();
            var request = new QuickDrawExecutionRequest(listName, candidates, count, courseName, historyGroup, orchestrationPlan);
            var drawTask = DrawTaskObserver.RunDrawAsync(_profileService, () => stock is not null
                ? DrawStockAsync(stockColumn with { HistoryGroup = historyGroup }, request.Count, courseName)
                : numbers is not null
                ? _quickDrawDrawService!.DrawNumbersAsync(numbers, request.Count, courseName)
                : _quickDrawDrawService!.DrawAsync(request));
            var showBuiltInNotificationAnimation = await windowTask;
            var skipPreview = !showBuiltInNotificationAnimation;
            var previewTask = skipPreview || orchestrationPlan is { Order.Count: 0 }
                ? Task.CompletedTask
                : ShowPreviewAsync(candidates, count, MusicSettings.AnimationMusic, allowManualStop);
            var previewCompletion = DrawTaskObserver.ObservePreviewAsync(previewTask, _logger, "quick-draw");
            List<Student> drawn;
            QuickDrawDrawResult drawResult;
            try
            {
                QuickDrawDrawResult? completedResult;
                using (DrawExecutionTrace.Measure("quick-draw.result-wait"))
                    completedResult = await drawTask.ConfigureAwait(true);
                if (completedResult is null)
                {
                    // The list still has members but every one of them is temporarily excluded
                    // (post-draw shield), so this is a state message rather than a failed draw.
                    StopPreview();
                    if (showBuiltInNotificationAnimation)
                        _notificationService?.CancelBuiltInNotificationPresentation(NotificationSettingsType.QuickDraw);
                    _notificationService?.CancelFullscreenPresentation(NotificationSettingsType.QuickDraw);
                    ResultItems.Clear();
                    SetLastDrawnStudents([]);
                    IsResultVisible = false;
                    StatusText = numbers is null ? QuickDrawResources.M_NoMembers : QuickDrawResources.M_DrawFailed;
                    ShowDrawBlockedNotice(StatusText);
                    return;
                }

                drawResult = completedResult;
                drawn = drawResult.Students.ToList();
                count = drawn.Count;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "可验证闪抽失败。");
                StopPreview();
                if (showBuiltInNotificationAnimation)
                    _notificationService?.CancelBuiltInNotificationPresentation(NotificationSettingsType.QuickDraw);
                _notificationService?.CancelFullscreenPresentation(NotificationSettingsType.QuickDraw);
                ResultItems.Clear();
                SetLastDrawnStudents([]);
                IsResultVisible = false;
                StatusText = QuickDrawResources.M_DrawFailed;
                ShowDrawBlockedNotice(StatusText);
                return;
            }

            if (drawResult.SuppressPresentation)
                StopPreview();
            else
                await previewCompletion.ConfigureAwait(true);
            _displayWeightCache = null;

            SetLastDrawnStudents(drawn);
            _notificationAutoCloseTime = showBuiltInNotificationAnimation
                ? ResolveNotificationAutoCloseTime()
                : null;
            ReplaceResults(drawn);
            IsResultVisible = true;
            DrawExecutionTrace.MarkMilestone("result-ready");
            StatusText = string.Format(numbers is null ? QuickDrawResources.M_DrawnCountFormat
                : QuickDrawResources.ResourceManager.GetString("M_NumbersDrawnFormat", QuickDrawResources.Culture)!, ResultItems.Count);
            await _drawAudioService.TransitionToResultMusicAsync(
                DrawMusicAttachedSettingsResolver.GetResultMusic(drawn.FirstOrDefault(), MusicSettings.ResultMusic),
                MusicSettings.ResultMusicVolume, MusicSettings.ResultMusicFadeIn, MusicSettings.ResultMusicFadeOut,
                MusicSettings.AnimationMusicFadeOut).ConfigureAwait(true);
            var fullscreenVoiceActive = false;
            if (_notificationService is not null)
            {
                var presentation = FullscreenNotificationComposer.MapStudents(drawn, isNumber: _drawingNumbers);
                _notificationService.QueueStudents(
                    NotificationSettingsType.QuickDraw,
                    _drawDisplayName,
                    drawn,
                    suppressPresentation: drawResult.SuppressPresentation, presentation: presentation, origin: origin);

                // 闪抽用全屏渠道时不再借用浮窗的自动关闭时间：全屏窗口有自己的倒计时。
                if (_notificationService.UsesFullscreenNotificationService(NotificationSettingsType.QuickDraw))
                {
                    var snapshot = FullscreenNotificationComposer.CreateSnapshot(
                        NotificationSettingsType.QuickDraw, presentation, fullscreenPool,
                        fullscreenTotalCount, fullscreenRemainingCount, courseName, historyGroup,
                        _drawDisplayName, textLibraryId);
                    fullscreenVoiceActive = snapshot.VoiceText is not null;
                    _notificationService.CompleteFullscreenPresentation(NotificationSettingsType.QuickDraw, snapshot,
                        animate: !drawResult.SuppressPresentation);
                }
            }

            if (!fullscreenVoiceActive && _voiceAnnouncementService is not null && VoiceAnnouncementSettings.VoiceAnnouncementEnabled)
                await _voiceAnnouncementService.SpeakStudentsAsync(drawn).ConfigureAwait(true);

            StartCooldown();
            if (stock is not null)
                _listDraw!.ResetIfExhausted(stockColumn, courseName);
            else if (numbers is null)
                _quickDrawDrawService?.ResetRoundIfExhausted(listName, courseName);
        }
        finally
        {
            SetDrawCommandRunning(false);
        }
    }

    [RelayCommand]
    private Task ClearHistoryAsync() => ResetProtocolDrawAsync();

    /// <summary>远程重置的非交互闸门：需要本机验证时返回拒绝。</summary>
    public RemoteDrawOutcome? EvaluateRemoteReset() =>
        ControlDrawGateRejections.From(_linkageDrawCoordinator.EvaluateGate(SecurityOperation.QuickDrawReset));

    /// <summary>
    ///     集控远程重置的**展示态**清理：快抽窗回到"还没抽过"的样子，不弹任何验证框。
    /// </summary>
    /// <remarks>
    ///     复用 <see cref="ClearPresentation" />（清结果列表、清 <c>LastDrawnStudent</c>、隐藏结果区、
    ///     恢复提示语），而不是只清临时记录——窗口里留着上一次抽到的人，看起来就是没重置。
    ///     快抽与点名共用同一份学生临时记录，所以远程重置学生会同时清这两个页面的展示态。
    /// </remarks>
    public void ResetRemotePresentation() => ClearPresentation();

    private void ClearHistoryCore(bool allowStatisticsReset)
    {
        RefreshStudentLists();
        if (string.IsNullOrEmpty(SelectedStudentListName)) return;
        if (_selectedList.IsPrize) _listDraw?.Reset(_selectedList);
        else _quickDrawDrawService?.Reset(SelectedStudentListName, allowStatisticsReset);
        ClearPresentation();
    }

    private void ClearPresentation()
    {
        IsImageOnly = false;
        _notificationAutoCloseTime = null;
        ResultItems.Clear();
        SetLastDrawnStudents([]);
        IsResultVisible = false;
        StatusText = RosterSelection.IsNone(SelectedStudentListName)
            ? QuickDrawResources.ResourceManager.GetString("M_NumbersReset", QuickDrawResources.Culture)!
            : QuickDrawResources.M_ResetDone;
        OnPropertyChanged(nameof(CanStartDraw));
    }

    private int? ResolveNotificationAutoCloseTime()
    {
        var basicSettings = Config.GetOverrideNotificationSettings(
            NotificationSettingsType.QuickDraw,
            OverridableNotificationSettingsType.Basic);
        if (!basicSettings.Enabled)
            return null;

        return Math.Clamp(Config.GetOverrideNotificationSettings(
                NotificationSettingsType.QuickDraw,
                OverridableNotificationSettingsType.Service).DisplayDuration,
            1,
            60);
    }

    internal RemoteDrawOutcome ProtocolStartRejection() =>
        ControlDrawGateRejections.From(_linkageDrawCoordinator.EvaluateGate(
            [SecurityOperation.QuickDrawStart, SecurityOperation.LinkageAction]))
        ?? RemoteDrawOutcome.Denied("local_verification_required");

    public Task<bool> StartProtocolDrawAsync(bool protectLinkage = false) => !IsQuickDrawAvailable ? Task.FromResult(false) : _linkageDrawCoordinator.AuthorizeAsync(
        protectLinkage ? [SecurityOperation.QuickDrawStart, SecurityOperation.LinkageAction] : [SecurityOperation.QuickDrawStart],
        async () =>
        {
            SetLastDrawnStudents([]);
            await StartDrawCoreAsync(1, allowManualStop: false);
        });

    public Task<bool> ResetProtocolDrawAsync(bool protectLinkage = false)
    {
        RefreshStudentLists();
        var request = DrawResetRequest.Create(SecurityOperation.QuickDrawReset,
            RosterSelection.IsNone(SelectedStudentListName), Config.EffectiveRandomNumberSettings.ResetBehavior);
        return _linkageDrawCoordinator.AuthorizeAsync(request.Operations(protectLinkage), () =>
        {
            ClearHistoryCore(request.Behavior == RandomNumberResetBehavior.TemporaryAndStatistics);
            return Task.CompletedTask;
        });
    }

    /// <summary>
    ///     集控节点远程触发的一次快抽。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         远程命令**绝不拉起交互式验证**：教室机可能没人，一个等密码输入的对话框会让命令一直挂着。
    ///         因此先用非交互闸门判定，需要本机输入密码/TOTP/USB 时直接拒绝（控制台看到"设备拒绝"），
    ///         通过后再走与本地、IPC 完全相同的抽取与事务提交路径。
    ///     </para>
    ///     <para>
    ///         返回值从"成功/失败"升级成带原因与抽中名单的结局，是为了让手机端能显示**抽到了谁**
    ///         与"为什么没抽成"——旧控制台只按 ok/原因码判读，这一层不影响它们。
    ///     </para>
    /// </remarks>
    public async Task<RemoteDrawOutcome> StartRemoteDrawAsync(
        CancellationToken cancellationToken = default,
        bool allowInteractiveVerification = false,
        int requestedCount = QuickDrawLongPressGesture.DefaultCount)
    {
        if (!IsQuickDrawAvailable) return RemoteDrawOutcome.Invalid("feature_disabled");
        SecurityOperation[] operations = [SecurityOperation.QuickDrawStart, SecurityOperation.LinkageAction];
        var gate = _linkageDrawCoordinator.EvaluateGate(operations);
        if (gate == LinkageDrawGate.RequiresLocalVerification && allowInteractiveVerification)
            gate = LinkageDrawGate.Allowed;
        if (ControlDrawGateRejections.From(gate) is { } rejection)
            return rejection;

        if (IsDrawing || _isDrawCommandRunning)
            return RemoteDrawOutcome.Busy();

        if (allowInteractiveVerification && _isCoolingDown)
            return RemoteDrawOutcome.Denied("cooldown");

        SetLastDrawnStudents([]);
        var authorized = await _linkageDrawCoordinator.AuthorizeAsync(
            operations,
            () => StartDrawCoreAsync(
                Math.Clamp(requestedCount, QuickDrawLongPressGesture.DefaultCount, QuickDrawLongPressGesture.MaxCount),
                allowManualStop: false),
            cancellationToken);

        if (!authorized)
            return allowInteractiveVerification ? ProtocolStartRejection() : RemoteDrawOutcome.Denied("local_verification_required");

        // 授权通过却没抽到人：名单空、候选池被重复限制掏空等。页面上已经写了原因，
        // 这里给控制台一个能分辨的细因，而不是笼统的"被拒绝"。
        return LastResultStudents.Count == 0
            ? RemoteDrawOutcome.Denied(allowInteractiveVerification && string.IsNullOrWhiteSpace(SelectedStudentListName)
                ? "default_list_required" : "no_candidate")
            : RemoteDrawOutcome.DrawnFrom(
                ControlDrawnMembers.FromStudents(LastResultStudents),
                _drawDisplayName);
    }

    private void SetLastDrawnStudents(IReadOnlyList<Student> students)
    {
        _lastResultStudents = [.. students];
        LastDrawnStudent = _lastResultStudents.FirstOrDefault();
        OnPropertyChanged(nameof(LastResultStudents));
    }

    private void RefreshStudentLists()
    {
        DrawListKey[] keys = _profileCatalogManager is not null
            ? RosterOrder.Load(_profileCatalogManager, Config, persist: false)
            : _profileService?.CurrentStudentList is { Name.Length: > 0 } current ? [new(current.Name, false)] : [];
        StudentListNames.Clear();
        foreach (var key in keys) StudentListNames.Add(key.Name);

        // 课程只覆盖本次选择。具名名单丢失时不能悄悄抽取同名的另一份名单。
        _selectedList = _courseRosterMapping?.ResolveQuickDrawList() is { } mapped && keys.Contains(mapped)
            ? mapped : RosterSelection.QuickDrawDefault(Config, keys);
        SelectedStudentListName = RosterSelection.IsNone(_selectedList.Name) || keys.Contains(_selectedList)
            ? _selectedList.Name : string.Empty;
    }

    private bool TryLoadDefaultList()
    {
        RefreshStudentLists();
        if (RosterSelection.IsNone(SelectedStudentListName)) return true;
        if (!RosterSelection.IsUsable(SelectedStudentListName))
        {
            StatusText = QuickDrawResources.M_DefaultListRequired;
            return false;
        }
        if (!_selectedList.IsPrize) _quickDrawDrawService?.SwitchList(SelectedStudentListName);
        return true;
    }

    // 库存与权重名单沿用抽取页的验证、提交和回滚，只有浮窗和旧 IPC 需要转换显示字段。
    private async Task<QuickDrawDrawResult?> DrawStockAsync(DrawColumnSelection column, int count, string courseName)
    {
        var columns = await _listDraw!.DrawSelectedAsync([column], count, courseName).ConfigureAwait(false);
        if (columns is not [var result]) return null;
        return new QuickDrawDrawResult(result.Prizes.Select(DrawColumn.ToDisplayStudent).ToArray(), result.ProofId,
            result.DrawRoundId, new Dictionary<Guid, double>(), SuppressPresentation: result.SuppressPresentation)
            { Prizes = result.Prizes };
    }

    private async Task<bool> PreparePreviewWindowAsync()
    {
        if (_notificationService is null) return false;
        using var stage = DrawExecutionTrace.Measure("quick-draw.preview-window");
        try
        {
            return await _notificationService.BeginBuiltInNotificationPresentationAsync(NotificationSettingsType.QuickDraw);
        }
        catch (Exception error)
        {
            _logger.LogWarning(error, "准备闪抽预览窗口失败，继续等待抽取结果。");
            _notificationService.CancelBuiltInNotificationPresentation(NotificationSettingsType.QuickDraw);
            return false;
        }
    }

    private async Task ShowPreviewAsync(IReadOnlyList<Student> candidates, int count, string animationMusic, bool allowManualStop)
    {
        if (AnimationSettings.Animation == AnimationMode.NoAnimation)
            return;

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
            using var stage = DrawExecutionTrace.Measure("quick-draw.preview");
            await _drawAudioService.StartAnimationMusicAsync(
                animationMusic,
                MusicSettings.AnimationMusicVolume,
                MusicSettings.AnimationMusicFadeIn, MusicSettings.AnimationMusicLoop).ConfigureAwait(true);
            if (token.IsCancellationRequested)
                return;

            var pool = candidates.ToArray();
            var clock = new PreviewFrameClock(delay);
            for (var i = 0; i < iterations && !token.IsCancellationRequested; i++)
            {
                // 同一条目可以有多份库存，预览卡片数也要与实际抽取数量一致。
                ReplaceResults(_drawingStock && count > pool.Length
                    ? Enumerable.Range(0, count).Select(_ => pool[Random.Shared.Next(pool.Length)]).ToArray()
                    : DrawTaskObserver.SamplePreview(pool, count));
                IsResultVisible = true;
                TriggerPreviewAnimation();
                DrawExecutionTrace.MarkMilestone("preview-first-frame");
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
            _ = _drawAudioService.StopAnimationMusicAsync(0, immediate: true);
        }
    }

    private void SetDrawCommandRunning(bool value)
    {
        if (_isDrawCommandRunning == value)
            return;

        _isDrawCommandRunning = value;
        OnPropertyChanged(nameof(CanStartDraw));
    }

    private void TriggerPreviewAnimation()
    {
        PreviewAnimationRevision++;
    }

    private void ReplaceResults(IReadOnlyList<Student> students)
    {
        var content = QuickDrawContent;
        IsImageOnly = content == ResultContent.Image;
        ResultGroupSize = 1;
        ResultItems.Clear();
        foreach (var student in students)
            ResultItems.Add(CreateResultItem(student, content, students.Count));
    }

    private void TriggerResultAnimation()
    {
        ResultAnimationRevision++;
    }

    public void ShowNotificationResult(
        IReadOnlyCollection<string> items,
        int autoCloseTime,
        bool animate,
        bool preserveQuickDrawResult,
        bool suppressPresentation = false,
        IReadOnlyList<FullscreenResultItem>? presentation = null,
        ResultContent content = ResultContent.None)
    {
        _notificationAutoCloseTime = Math.Clamp(autoCloseTime, 0, 60);
        NotificationAnimationEnabled = animate;
        _suppressNotificationPresentation = suppressPresentation;
        SetNotificationItems(items, preserveQuickDrawResult, presentation, content);

        if (ResultItems.Count == 0)
            return;

        IsResultVisible = true;
        OnPropertyChanged(nameof(ResultAutoCloseTime));
        NotificationDisplayRevision++;
    }

    public void ShowNotificationPreview(
        IReadOnlyCollection<string> items,
        bool preserveQuickDrawResult,
        IReadOnlyList<FullscreenResultItem>? presentation = null,
        ResultContent content = ResultContent.None)
    {
        _notificationAutoCloseTime = null;
        _suppressNotificationPresentation = false;
        SetNotificationItems(items, preserveQuickDrawResult, presentation, content);

        if (ResultItems.Count == 0)
            return;

        IsResultVisible = true;
        OnPropertyChanged(nameof(ResultAutoCloseTime));
        TriggerPreviewAnimation();
    }

    internal void PrepareNotification(ResultContent content)
    {
        IsImageOnly = content == ResultContent.Image;
        ResultGroupSize = 1;
        ResultItems.Clear();
        IsResultVisible = false;
    }

    private void SetNotificationItems(IReadOnlyCollection<string> items, bool preserveQuickDrawResult,
        IReadOnlyList<FullscreenResultItem>? presentation, ResultContent content)
    {
        if (preserveQuickDrawResult && ResultItems.Count > 0 &&
            (content == ResultContent.None || IsImageOnly == (content == ResultContent.Image)))
            return;

        PrepareNotification(content);
        if (presentation is { Count: > 0 })
        {
            ResultGroupSize = Math.Clamp(presentation[0].ColumnCount, 1, presentation.Count);
            foreach (var item in presentation)
            {
                var image = content.HasFlag(ResultContent.Image) && !string.IsNullOrWhiteSpace(item.ImagePath)
                    ? DrawImageCache.Load(item.ImagePath) : null;
                ResultItems.Add(CreateVisualItem(item.DisplayText, item.Tags, image, content, presentation.Count,
                    Config.EffectiveDefaultDrawSettings));
            }
            return;
        }

        foreach (var item in items.Where(item => !string.IsNullOrWhiteSpace(item)))
            ResultItems.Add(CreateNotificationResultItem(item));
    }

    /// <summary>Replays a stored proof in the existing quick-draw page without creating a draw record.</summary>
    public async Task PlayProofPlaybackAsync(
        IReadOnlyList<ProofPlaybackCandidate> candidates,
        IReadOnlyList<ProofPlaybackResult> results,
        CancellationToken cancellationToken)
    {
        IsDrawing = true;
        try
        {
            var pool = candidates.Where(IsPlayableCandidate).Select(CreatePlaybackStudent).ToArray();
            var playbackCount = Math.Max(1, results.Count);
            for (var iteration = 0; iteration < 16; iteration++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var offset = pool.Length == 0 ? 0 : iteration % pool.Length;
                var frame = pool.Length == 0
                    ? results.Take(playbackCount).Select(CreatePlaybackStudent).ToArray()
                    : pool.Skip(offset).Concat(pool.Take(offset)).Take(playbackCount).ToArray();
                ShowNotificationPreview(frame.Select(FormatPlaybackStudent).ToArray(), preserveQuickDrawResult: false);
                await Task.Delay(90, cancellationToken).ConfigureAwait(true);
            }

            ShowNotificationResult(
                results.Take(playbackCount).Select(CreatePlaybackStudent).Select(FormatPlaybackStudent).ToArray(),
                0,
                animate: true,
                preserveQuickDrawResult: false);
        }
        finally
        {
            IsDrawing = false;
        }
    }

    private static bool IsPlayableCandidate(ProofPlaybackCandidate candidate) =>
        !string.IsNullOrWhiteSpace(candidate.Id) || !string.IsNullOrWhiteSpace(candidate.Name);

    private static Student CreatePlaybackStudent(ProofPlaybackCandidate candidate) =>
        CreatePlaybackStudent(candidate.RecordId, candidate.Id, candidate.Name);

    private static Student CreatePlaybackStudent(ProofPlaybackResult result) =>
        CreatePlaybackStudent(result.RecordId, result.Id, result.Name);

    /// <summary>
    ///     Rebuilds the played-back student from the proof's own fields so the notification text keeps the
    ///     student number and the name in their own slots.
    /// </summary>
    private static Student CreatePlaybackStudent(Guid recordId, string id, string name) =>
        new()
        {
            RecordId = recordId,
            Id = id,
            Name = name
        };

    public bool NotificationAnimationEnabled { get; private set; }

    [ObservableProperty] private double? _notificationOpacity;

    /// <summary>
    ///     本次通知的自适应配色。由 <see cref="App" /> 在窗口显示前按桌面亮度算好，
    ///     页面据此换掉 Fluent 画笔；为 null 时沿用应用主题。
    /// </summary>
    [ObservableProperty] private AdaptiveTheme? _notificationTheme;

    /// <summary>
    ///     通知卡片实际底色对应的文字色（纯黑或纯白）。由页面在换完底色之后按"画出来的卡片有多亮"
    ///     算好并写回，因此即使没有自适应主题（开关关闭、低配回退、采样失败）字色也依然跟着底色走，
    ///     而不是跟着应用主题走。
    /// </summary>
    [ObservableProperty] private IBrush? _notificationInk;

    public void ApplyNotificationTheme(AdaptiveTheme? theme)
    {
        // 同值赋给 ObservableProperty 不会通知页面，不能先把页面按自定义背景选好的字色覆盖掉。
        if (NotificationTheme == theme)
            return;

        // 建页时先写入的应用主题墨色不能盖过刚完成的桌面采样；首帧创建前就同步好两者。
        NotificationInk = theme is { } adaptive ? new SolidColorBrush(adaptive.Foreground) : null;
        NotificationTheme = theme;
        RefreshResultTextBrushes();
    }

    /// <summary>
    ///     接收页面按实际卡片亮度选出的文字色，并把已显示的结果项一起换成它。
    /// </summary>
    public void ApplyNotificationInk(IBrush? ink)
    {
        NotificationInk = ink;
        RefreshResultTextBrushes();
    }

    /// <summary>
    ///     把已经在显示的结果项文字色换成新的通知文字色。
    /// </summary>
    /// <remarks>
    ///     通知窗口会复用之前手动闪抽留下的结果项（<c>preserveQuickDrawResult</c>），这些项是按应用
    ///     主题构造的，换背景时它们不会自己变——这正是"只换窗口颜色、不换字体颜色"的来源。
    ///     这里用 <c>with</c> 只替换画刷，名字、头像、标记全部照旧。
    /// </remarks>
    private void RefreshResultTextBrushes()
    {
        if (ResultItems.Count == 0)
            return;

        for (var index = 0; index < ResultItems.Count; index++)
        {
            var item = ResultItems[index];
            var brush = ResolveNotificationTextBrush(item.AccentBrush);
            if (!ReferenceEquals(item.TextBrush, brush))
                ResultItems[index] = item with { TextBrush = brush };
        }
    }

    /// <summary>
    ///     通知里的一段文字该用什么颜色：优先用页面按卡片亮度算出的黑/白，其次自适应前景，
    ///     最后（手动闪抽且没有通知装配时）才回到强调色/主题色。
    /// </summary>
    private IBrush ResolveNotificationTextBrush(IBrush? accentBrush)
    {
        if (NotificationInk is { } ink)
            return ink;

        return NotificationTheme is { } theme
            ? DrawColorHelper.ResolveTextBrush(null, Config.Appearance.Theme, theme.Foreground)
            : DrawColorHelper.ResolveTextBrush(accentBrush, Config.Appearance.Theme);
    }

    public void ClearNotificationPresentation()
    {
        _suppressNotificationPresentation = false;
        DrawBlockedNotice = string.Empty;
        NotificationOpacity = null;
        NotificationTheme = null;
        NotificationInk = null;
        RefreshResultTextBrushes();
    }

    public void ResetForCourseLinkage()
    {
        ClearHistoryCore(allowStatisticsReset: false);
    }

    private ResultContent QuickDrawContent => _drawingNumbers ? ResultContent.Number :
        ResultPresentation.Resolve(Config, NotificationSettingsType.QuickDraw, floating: true);

    private QuickDrawResultItem CreateResultItem(Student student, ResultContent content, int count)
    {
        if (_drawingNumbers)
            return CreateNotificationResultItem(student.Name);
        var image = content.HasFlag(ResultContent.Image) ? BuildImage(student) : null;
        return CreateVisualItem(FormatStudent(student), student.Tags, image, content, count, StudentImageSettings,
            !_drawingStock && DisplaySettings.ShowWeightTransparency && content != ResultContent.Image ? BuildDisplayWeight(student) : null);
    }

    private QuickDrawResultItem CreateVisualItem(string text, string? tags, Bitmap? image,
        ResultContent content, int count, DrawSettingsConfigBase imageSettings, double? weight = null)
    {
        var imageOnly = content == ResultContent.Image;
        if (imageOnly) text = string.Empty;
        var showTags = content.HasFlag(ResultContent.Tags) && !string.IsNullOrWhiteSpace(tags) && text != tags;
        var accentBrush = ResolveAccentBrush();
        return new QuickDrawResultItem(
            text,
            showTags ? tags! : string.Empty,
            showTags,
            accentBrush,
            ResolveNotificationTextBrush(accentBrush),
            weight.HasValue,
            weight.HasValue ? string.Format(SecRandom.Langs.Common.Resources.C_DrawWeight, weight) : string.Empty,
            weight.HasValue ? BuildResultOpacity(weight.Value) : 1,
            image,
            content.HasFlag(ResultContent.Image),
            imageSettings.StudentImagePosition,
            imageOnly ? string.Empty : AvatarInitialResolver.Resolve(text, string.Empty),
            imageOnly ? count switch { 1 => 300, <= 4 => 188, _ => 144 } : imageSettings.StudentImageSize);
    }

    private QuickDrawResultItem CreateNotificationResultItem(string item)
    {
        var accentBrush = ResolveAccentBrush();
        // 通知卡片压在桌面（用户自己的壁纸/PPT）上，强调色在这里只留给边框：文字如果继续用
        // 强调色，浅色桌面上一个亮黄/亮青的强调色会直接消失。
        var textBrush = ResolveNotificationTextBrush(accentBrush);
        return new QuickDrawResultItem(
            item,
            string.Empty,
            false,
            accentBrush,
            textBrush,
            false,
            string.Empty,
            1,
            null,
            false,
            StudentImagePositionMode.Top,
            item.Trim()[0].ToString(),
            StudentImageSettings.StudentImageSize);
    }

    private string FormatStudent(Student student) => ResultPresentation.Format(
        QuickDrawContent, student.Name, student.Id, student.Group, tags: student.Tags);

    // 证明不携带图片或标签，不从当前名单补查；用证明自身的名称和编号回放。
    private string FormatPlaybackStudent(Student student)
    {
        var id = student.Id.Trim();
        var name = student.Name.Trim();
        // 数字票的编号与名称就是同一个号码，套用「编号 + 名称」会打出「7 7」；点名页对同一形态有相同特判。
        if (id.Length > 0 && string.Equals(id, name, StringComparison.Ordinal) && int.TryParse(name, out _))
            return name;
        return DisplaySettings.DisplayFormat switch
        {
            DisplayFormatMode.Id => string.IsNullOrWhiteSpace(id) ? name : id,
            DisplayFormatMode.Name => string.IsNullOrWhiteSpace(name) ? id : name,
            _ => string.IsNullOrWhiteSpace(id) ? name : $"{id} {name}".Trim()
        };
    }

    private double BuildDisplayWeight(Student student)
    {
        if (!string.Equals(Config.EffectiveQuickDrawSettings.AlgorithmId, "builtin.fair", StringComparison.OrdinalIgnoreCase))
            return 1;

        // 闪抽没有自己的选择器，权重按当前冻结的记录组算；否则锁组后显示的权重仍是全局历史的结果。
        _displayWeightCache ??= _drawEngine.CalculateStudentWeight(
                (_profileService.CurrentStudentList?.Students ?? []).Where(s => s.IsCandidate).ToList(),
                courseName: _linkageDrawCoordinator.GetCourseName(),
                historyGroup: _historyGroupScope.Group)
            .ToDictionary(candidate => candidate.Candidate, candidate => candidate.Weight);
        return _displayWeightCache.GetValueOrDefault(student, 1);
    }

    private double BuildResultOpacity(double weight)
    {
        return DisplaySettings.ShowWeightTransparency
            ? Math.Clamp(0.42 + Math.Min(weight, 3) / 3 * 0.58, 0.42, 1)
            : 1;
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

    private static Bitmap? BuildImage(Student student)
    {
        var settings = student.GetAttachedObject<DrawImageAttachedSettings>(Guid.Parse(GlobalConstants.DrawImageAttachedSettings));
        if (settings is not { IsAttachSettingsEnabled: true } || string.IsNullOrWhiteSpace(settings.ImagePath))
            return null;

        return DrawImageCache.Load(DataPathReference.Resolve(settings.ImagePath, Utils.DataRoot));
    }

    private async void StartCooldown()
    {
        _isCoolingDown = true;
        OnPropertyChanged(nameof(CanStartDraw));
        OnPropertyChanged(nameof(IsCoolingDown));
        await Task.Delay(Math.Clamp(Config.EffectiveQuickDrawSettings.DisableAfterClick, 0, 60) * 1000).ConfigureAwait(true);
        _isCoolingDown = false;
        OnPropertyChanged(nameof(CanStartDraw));
        OnPropertyChanged(nameof(IsCoolingDown));
    }

    /// <summary>
    ///     解析本次闪抽要锁定的历史记录组；<see langword="null" /> 表示不做组隔离（看全部历史）。
    /// </summary>
    /// <remarks>
    ///     空串不是「不分组」而是「默认记录组」（未分组记录）。
    /// </remarks>
    private string? ResolveQuickDrawHistoryGroup()
    {
        RefreshHistoryGroupScope();
        return _historyGroupScope.Group;
    }

    /// <summary>
    ///     重新解析「默认记录组」配置：组已被删除或改名时回落到默认记录组（删除组会把记录移回默认组），
    ///     目录读不到时不做组隔离（不拿一个未知清单去判断组名是否失效）。
    /// </summary>
    private void RefreshHistoryGroupScope()
    {
        _displayWeightCache = null;
        IReadOnlyList<string>? groups = null;
        try
        {
            var kind = _selectedList.IsPrize ? HistoryGroupKind.Lottery : HistoryGroupKind.RollCall;
            groups = RosterSelection.IsUsable(_selectedList.Name)
                ? _historyGroupCatalog.GetGroupSummaries(kind, _selectedList.Name).Select(group => group.Name).ToArray()
                : [];
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "读取历史记录组失败，本次闪抽按全部历史处理。");
        }

        _historyGroupScope = HistoryGroupScope.Resolve(Config.EffectiveQuickDrawSettings.HistoryGroup, groups);
    }

    private void SettingsOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _displayWeightCache = null;
        var isQuickDrawSettings = ReferenceEquals(sender, Config.EffectiveQuickDrawSettings);
        var isDefaultDrawSettings = ReferenceEquals(sender, Config.EffectiveDefaultDrawSettings);
        if (!isQuickDrawSettings && !isDefaultDrawSettings)
            return;

        if (isQuickDrawSettings && e.PropertyName == nameof(QuickDrawSettingsConfig.DefaultList))
            RefreshStudentLists();

        if (isQuickDrawSettings && (string.IsNullOrEmpty(e.PropertyName)
                                    || e.PropertyName is nameof(QuickDrawSettingsConfig.HistoryGroup) or nameof(QuickDrawSettingsConfig.DefaultList)))
        {
            RefreshHistoryGroupScope();
            OnPropertyChanged(nameof(IsHistoryGroupHintVisible));
            OnPropertyChanged(nameof(HistoryGroupHintText));
            OnPropertyChanged(nameof(IsHistoryGroupMissingHintVisible));
        }

        OnPropertyChanged(nameof(ResultFontSize));
        OnPropertyChanged(nameof(ResultFontFamily));
    }

    public void Dispose()
    {
        if (_courseRosterMapping is not null)
            _courseRosterMapping.SelectionChanged -= CourseRosterSelectionChanged;
        Config.EffectiveQuickDrawSettings.PropertyChanged -= SettingsOnPropertyChanged;
        Config.EffectiveDefaultDrawSettings.PropertyChanged -= SettingsOnPropertyChanged;
        StopPreview();
    }

    private void CourseRosterSelectionChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        RefreshStudentLists();
        RefreshHistoryGroupScope();
        OnPropertyChanged(nameof(CanStartDraw));
    });
}

public sealed record QuickDrawResultItem(
    string DisplayText,
    string Tags,
    bool IsTagsVisible,
    IBrush? AccentBrush,
    IBrush TextBrush,
    bool IsWeightVisible,
    string WeightText,
    double Opacity,
    Bitmap? Image,
    bool IsImageEnabled,
    StudentImagePositionMode ImagePosition,
    string Initial,
    int ImageSize)
{
    public bool IsImageVisible => IsImageEnabled && Image is not null;
    public bool IsImageOnly => IsImageEnabled && string.IsNullOrEmpty(DisplayText) && !IsTagsVisible;
    public Bitmap? CardBackgroundImage => !IsImageOnly && IsImageEnabled && ImagePosition == StudentImagePositionMode.CardBackground
        ? Image : null;
    public bool IsInlineImage => !IsImageOnly && IsImageEnabled && ImagePosition != StudentImagePositionMode.CardBackground;
    public bool IsPlaceholderVisible => IsInlineImage && Image is null;
    public bool IsMissingImage => IsImageOnly && Image is null;
    public double PhotoWidth => ImageSize * 1.4;
    public double InitialFontSize => ImageSize * 0.5;
    public Orientation ImageLayoutOrientation => ImagePosition is StudentImagePositionMode.Left or StudentImagePositionMode.Right
        ? Orientation.Horizontal
        : Orientation.Vertical;
    public bool IsImageBeforeText => IsInlineImage && ImagePosition is StudentImagePositionMode.Left or StudentImagePositionMode.Top;
    public bool IsImageAfterText => IsInlineImage && ImagePosition is StudentImagePositionMode.Right or StudentImagePositionMode.Bottom;
}
