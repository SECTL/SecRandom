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
using SecRandom.Core.Abstraction.Services.Messaging;
using SecRandom.Core.Abstraction.Services.Presentation;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Interfaces;
using SecRandom.Core.Models.AttachedSettings;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.Orchestration;
using SecRandom.Core.Models.SubConfigs.Picking;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.FloatingWindow;
using SecRandom.Core.Services.Linkage;
using SecRandom.Core.Services.Orchestration;
using SecRandom.Core.Services.Presentation;
using SecRandom.Core.Services.Profiles;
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
    private readonly IDrawTemporaryRecordService _temporaryRecordService;
    private readonly IDrawCommitService _drawCommitService;
    private readonly MainConfigHandler _configHandler;
    private readonly DrawAudioService _drawAudioService;
    private readonly ILogger<QuickDrawPageViewModel> _logger;
    private readonly ISecurityService _securityService;
    private readonly LinkageDrawCoordinator _linkageDrawCoordinator;
    private readonly CourseRosterMappingService? _courseRosterMapping;
    private readonly VerificationDrawCoordinator _verificationDrawCoordinator;
    private readonly IHistoryGroupCatalog _historyGroupCatalog;
    private readonly IPluginEventBus? _eventBus;
    private readonly IProfileCatalogManager? _profileCatalogManager;
    private readonly IVoiceAnnouncementService? _voiceAnnouncementService;
    private readonly NotificationService? _notificationService;
    private readonly IOrchestrationStore? _orchestrationStore;
    private readonly OrchestrationScheduler? _orchestrationScheduler;
    private bool _isDrawCommandRunning;
    private bool _isCoolingDown;
    private CancellationTokenSource? _previewCts;
    private int? _notificationAutoCloseTime;
    private int _drawBlockedNoticeRevision;
    private HistoryGroupScope _historyGroupScope;
    private string _recordGroup = string.Empty;

    [ObservableProperty] private string _selectedStudentListName = string.Empty;
    [ObservableProperty] private string _statusText = QuickDrawResources.M_Ready;
    [ObservableProperty] private bool _isResultVisible;
    [ObservableProperty] private int _previewAnimationRevision;
    [ObservableProperty] private int _resultAnimationRevision;
    [ObservableProperty] private int _notificationDisplayRevision;
    [ObservableProperty] private bool _isDrawing;
    [ObservableProperty] private string _drawBlockedNotice = string.Empty;
    [ObservableProperty] private Student? _lastDrawnStudent;

    public QuickDrawPageViewModel(
        MainConfigHandler configHandler,
        DrawEngine drawEngine,
        IProfileService profileService,
        IDrawTemporaryRecordService temporaryRecordService,
        IDrawCommitService drawCommitService,
        DrawAudioService drawAudioService,
        ILogger<QuickDrawPageViewModel> logger,
        ISecurityService securityService,
        LinkageDrawCoordinator linkageDrawCoordinator,
        VerificationDrawCoordinator verificationDrawCoordinator,
        IHistoryGroupCatalog historyGroupCatalog,
        IVoiceAnnouncementService? voiceAnnouncementService = null,
        NotificationService? notificationService = null,
        IOrchestrationStore? orchestrationStore = null,
        OrchestrationScheduler? orchestrationScheduler = null,
        IProfileCatalogManager? profileCatalogManager = null,
        CourseRosterMappingService? courseRosterMapping = null,
        IPluginEventBus? eventBus = null,
        SecRandom.Core.Services.FeatureConfiguration.FeatureRuntimeSnapshot? features = null)
        : base(configHandler)
    {
        _configHandler = configHandler;
        _features = features;
        _drawEngine = drawEngine;
        _profileService = profileService;
        _temporaryRecordService = temporaryRecordService;
        _drawCommitService = drawCommitService;
        _drawAudioService = drawAudioService;
        _logger = logger;
        _securityService = securityService;
        _linkageDrawCoordinator = linkageDrawCoordinator;
        _courseRosterMapping = courseRosterMapping;
        _verificationDrawCoordinator = verificationDrawCoordinator;
        _historyGroupCatalog = historyGroupCatalog;
        _eventBus = eventBus;
        _profileCatalogManager = profileCatalogManager;
        _voiceAnnouncementService = voiceAnnouncementService;
        _notificationService = notificationService;
        _orchestrationStore = orchestrationStore;
        _orchestrationScheduler = orchestrationScheduler;
        ResultItems.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ResultFontSize));
        Config.EffectiveQuickDrawSettings.PropertyChanged += SettingsOnPropertyChanged;
        Config.EffectiveDefaultDrawSettings.PropertyChanged += SettingsOnPropertyChanged;
        if (_courseRosterMapping is not null)
            _courseRosterMapping.SelectionChanged += CourseRosterSelectionChanged;
        RefreshHistoryGroupScope();
        RefreshStudentLists();
    }

    public ObservableCollection<string> StudentListNames { get; } = [];
    public ObservableCollection<QuickDrawResultItem> ResultItems { get; } = [];

    /// <summary>Students of the most recent draw, exposed so plugins can present the result themselves.</summary>
    public IReadOnlyList<Student> LastResultStudents => LastDrawnStudent is { } student ? [student] : [];

    /// <summary>
    ///     上一次结果的展示文本（按「显示格式」把编号和名称拼好），暴露给插件，
    ///     让插件牌面上的字和主程序内置结果卡完全一致。
    /// </summary>
    public IReadOnlyList<string> LastResultDisplayTitles =>
        LastResultStudents.Select(FormatStudent).ToArray();
    private readonly SecRandom.Core.Services.FeatureConfiguration.FeatureRuntimeSnapshot? _features;
    public bool IsQuickDrawAvailable => _features?.IsEnabled(SecRandom.Core.Services.FeatureConfiguration.StartupFeatureCatalog.QuickDraw) != false;
    public bool CanStartDraw => IsQuickDrawAvailable && (IsDrawing || (!_isDrawCommandRunning && !_isCoolingDown && GetEligibleCandidates().Any()));
    public bool IsDrawBlockedNoticeVisible => !string.IsNullOrWhiteSpace(DrawBlockedNotice);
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
    public bool IsHistoryGroupHintVisible => !string.IsNullOrEmpty(_historyGroupScope.Group);

    /// <summary>悬浮窗显示的记录组提示文本：解析后的组名，而不是配置里的原值。</summary>
    public string HistoryGroupHintText => _historyGroupScope.Group ?? string.Empty;

    /// <summary>配置里那个组已经不存在，本次闪抽按默认记录组计算。</summary>
    public bool IsHistoryGroupMissingHintVisible => _historyGroupScope.ConfiguredGroupMissing;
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

    partial void OnSelectedStudentListNameChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        _profileService.LoadStudentProfile(value);
        EnsureRestartTemporaryRecordsCleared(value);
        OnPropertyChanged(nameof(CanStartDraw));
    }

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
    public Task StartAuthorizedTriggeredDrawAsync(int count = 1)
    {
        if (!IsQuickDrawAvailable) return Task.CompletedTask;
        var showBuiltInNotificationAnimation = _notificationService?.UsesBuiltInNotificationService(
            NotificationSettingsType.QuickDraw) == true;
        return StartDrawCoreAsync(
            skipPreview: !showBuiltInNotificationAnimation,
            showBuiltInNotificationAnimation: showBuiltInNotificationAnimation,
            count: count);
    }

    private async Task StartDrawCoreAsync(
        bool skipPreview = false,
        bool showBuiltInNotificationAnimation = false,
        int count = 1)
    {
        if (IsDrawing || _isDrawCommandRunning)
            return;

        if (_isCoolingDown)
        {
            ShowCooldownNotice();
            return;
        }

        ClearNotificationPresentation();
        if (!TryLoadDefaultStudentList())
        {
            ShowDrawBlockedNotice(StatusText);
            return;
        }

        ResetForNewRoundIfExhausted();

        var candidates = GetEligibleCandidates().ToList();
        if (candidates.Count == 0)
        {
            StatusText = QuickDrawResources.M_NoMembers;
            ShowDrawBlockedNotice(StatusText);
            return;
        }

        // 浮窗长按快选最多一次 5 人；候选不足时按实际人数收窄，绝不向抽样层要超过池子大小的数量。
        count = Math.Clamp(count, 1, Math.Min(QuickDrawLongPressGesture.MaxCount, candidates.Count));
        ResultItems.Clear();
        IsResultVisible = false;
        // 关闭后抽取期间不显示"正在抽取"：动画已经在动，多一行字反而会在结果落定前跳一次版
        StatusText = Config.QuickDrawSettings.ShowDrawingStatus ? QuickDrawResources.M_Drawing : string.Empty;
        _notificationAutoCloseTime = null;
        SetDrawCommandRunning(true);
        var textLibraryId = SecRandom.Core.Services.Notification.TextLibraryBinding.Get(_profileService.CurrentStudentList);
        IReadOnlyList<FullscreenResultItem> fullscreenPool = [];
        // 全屏渠道要显示"还剩几人/共几人"，闪抽没有像点名页那样的 TotalCount/RemainingCount 属性，
        // 所以在这里按抽前的候选快照算一次：总数=名单里可抽的人，剩余=当前这次能抽到的人。
        var fullscreenTotalCount = (_profileService.CurrentStudentList?.Students ?? []).Count(student => student.IsCandidate);
        var fullscreenRemainingCount = candidates.Count;
        try
        {
            if (_notificationService is not null
                && _notificationService.UsesFullscreenNotificationService(NotificationSettingsType.QuickDraw))
            {
                fullscreenPool = FullscreenNotificationComposer.MapStudents(candidates);
                _notificationService.BeginFullscreenPresentation(
                    NotificationSettingsType.QuickDraw,
                    FullscreenNotificationComposer.CreateSeed(
                        NotificationSettingsType.QuickDraw,
                        fullscreenPool,
                        fullscreenTotalCount,
                        fullscreenRemainingCount,
                        SelectedStudentListName));
            }

            if (showBuiltInNotificationAnimation)
            {
                showBuiltInNotificationAnimation = await (_notificationService?.BeginBuiltInNotificationPresentationAsync(
                    NotificationSettingsType.QuickDraw) ?? Task.FromResult(false));
            }

            if (_notificationService is not null)
                await _notificationService.BeginClassIslandAnimationAsync(
                    NotificationSettingsType.QuickDraw,
                    SelectedStudentListName,
                    candidates,
                    count);

            skipPreview = !showBuiltInNotificationAnimation;
            var courseName = _linkageDrawCoordinator.GetCourseName();

            // 记录组与候选池在同一刻冻结（和点名页一致）：抽取中途改设置不会让这一轮读到另一个组的历史。
            var historyGroup = ResolveQuickDrawHistoryGroup();
            // 编排抽取不抽样：本轮的顺序事先排定，抽取只是按序取人。编排名单按当前学生名单匹配，
            // 与点名共用同一份排布（两边本来就是同一份学生名单与临时记录）。
            var orchestrationPlan = Config.EffectiveQuickDrawSettings.DrawMode == DrawMode.Orchestrated
                ? PrepareOrchestration(candidates)
                : null;
            if (orchestrationPlan is not null)
            {
                // An empty plan can mean either that this round is exhausted or that every member
                // is globally excluded. Advance only the former; the latter must stay visible.
                if (orchestrationPlan.Order.Count == 0)
                {
                    if (orchestrationPlan.CanAdvanceWhenEmpty)
                        AdvanceOrchestration(orchestrationPlan);
                    if (showBuiltInNotificationAnimation)
                        _notificationService?.CancelBuiltInNotificationPresentation(NotificationSettingsType.QuickDraw);
                    _notificationService?.CancelFullscreenPresentation(NotificationSettingsType.QuickDraw);
                    StatusText = QuickDrawResources.M_NoMembers;
                    ShowDrawBlockedNotice(StatusText);
                    return;
                }

                // Exclusion and deferral may leave fewer scheduled members than the requested count.
                // Keep proof, commit metadata, and presentation counts aligned with the actual prefix.
                count = Math.Min(count, orchestrationPlan.Order.Count);
            }
            var verificationDrawTask = orchestrationPlan is not null
                ? _verificationDrawCoordinator.DrawOrchestratedStudentsAsync(
                    orchestrationPlan.Order.Take(count).ToArray(),
                    orchestrationPlan.Round,
                    orchestrationPlan.RoundCount,
                    DrawProofExportContext.ForStudents(SelectedStudentListName, courseName: courseName),
                    courseName: courseName,
                    historyGroup: historyGroup,
                    cancellationToken: default,
                    channel: "quick-draw")
                : _verificationDrawCoordinator.DrawStudentsAsync(
                    count,
                    candidates,
                    DrawSettingsType.QuickDraw,
                    DrawProofExportContext.ForStudents(SelectedStudentListName, courseName: courseName),
                    courseName: courseName,
                    historyGroup: historyGroup,
                    cancellationToken: default);
            var previewTask = skipPreview
                ? Task.CompletedTask
                : ShowPreviewAsync(candidates, count, MusicSettings.AnimationMusic);
            List<Student> drawn;
            VerificationDrawOutcome<Student> drawOutcome;
            try
            {
                var drawCompletedFirst = await Task.WhenAny(verificationDrawTask, previewTask).ConfigureAwait(true) == verificationDrawTask;
                var completedOutcome = await verificationDrawTask.ConfigureAwait(true);
                if (completedOutcome is null)
                {
                    // The list still has members but every one of them is temporarily excluded (post-draw
                    // shield), so this is a state message rather than a failed draw.
                    StopPreview();
                    if (showBuiltInNotificationAnimation)
                        _notificationService?.CancelBuiltInNotificationPresentation(NotificationSettingsType.QuickDraw);
                    _notificationService?.CancelFullscreenPresentation(NotificationSettingsType.QuickDraw);
                    ResultItems.Clear();
                    LastDrawnStudent = null;
                    IsResultVisible = false;
                    StatusText = QuickDrawResources.M_NoMembers;
                    ShowDrawBlockedNotice(StatusText);
                    return;
                }

                drawOutcome = completedOutcome;
                drawn = drawOutcome.Winners.ToList();
                if (drawCompletedFirst && !previewTask.IsCompleted)
                    await _drawAudioService.StartAnimationMusicAsync(
                        DrawMusicAttachedSettingsResolver.GetAnimationMusic(drawn.FirstOrDefault(), MusicSettings.AnimationMusic),
                        MusicSettings.AnimationMusicVolume,
                        MusicSettings.AnimationMusicFadeIn,
                        MusicSettings.AnimationMusicLoop).ConfigureAwait(true);

                await previewTask.ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "可验证闪抽失败。");
                StopPreview();
                if (showBuiltInNotificationAnimation)
                    _notificationService?.CancelBuiltInNotificationPresentation(NotificationSettingsType.QuickDraw);
                _notificationService?.CancelFullscreenPresentation(NotificationSettingsType.QuickDraw);
                ResultItems.Clear();
                LastDrawnStudent = null;
                IsResultVisible = false;
                StatusText = QuickDrawResources.M_DrawFailed;
                ShowDrawBlockedNotice(StatusText);
                return;
            }

            var weights = orchestrationPlan is null
                ? BuildWeightSnapshot(drawn, drawOutcome.FrozenWeights)
                : drawn.ToDictionary(student => (Student)student, _ => 1d);
            var drawRoundId = _drawCommitService.CommitStudentDraw(new StudentDrawCommit(
                drawn,
                DateTime.Now,
                count,
                SelectedStudentListName,
                DrawMethod: (int)Config.EffectiveQuickDrawSettings.DrawType,
                Weights: weights,
                CourseName: courseName,
                HistoryGroup: historyGroup,
                RecordGroup: historyGroup ?? _recordGroup));
            _eventBus?.Publish(new HostEvents.DrawCompleted(
                DrawPresentationChannel.RollCall, drawn, [], SelectedStudentListName,
                string.Empty, drawRoundId, DateTime.Now, count)
            {
                DrawType = Config.EffectiveQuickDrawSettings.DrawType
            });
            try
            {
                _verificationDrawCoordinator.Publish(drawOutcome);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "闪抽已提交，但抽取证明发布失败，证明将保持待发布状态。ProofId={ProofId}",
                    drawOutcome.Proof.ProofId);
            }

            // 一轮抽完（本轮排布已全部出场）就推进到下一轮，并清掉本轮临时记录，否则下轮开局人人都是「已抽」。
            if (orchestrationPlan is not null && count >= orchestrationPlan.Order.Count)
                AdvanceOrchestration(orchestrationPlan);

            LastDrawnStudent = drawn[0];
            _notificationAutoCloseTime = showBuiltInNotificationAnimation
                ? ResolveNotificationAutoCloseTime()
                : null;
            ReplaceResults(drawn);
            IsResultVisible = true;
            StatusText = string.Format(QuickDrawResources.M_DrawnCountFormat, ResultItems.Count);
            await _drawAudioService.TransitionToResultMusicAsync(
                DrawMusicAttachedSettingsResolver.GetResultMusic(drawn.FirstOrDefault(), MusicSettings.ResultMusic),
                MusicSettings.ResultMusicVolume, MusicSettings.ResultMusicFadeIn, MusicSettings.ResultMusicFadeOut,
                MusicSettings.AnimationMusicFadeOut).ConfigureAwait(false);
            if (_notificationService is not null)
            {
                _notificationService.QueueStudents(
                    NotificationSettingsType.QuickDraw,
                    SelectedStudentListName,
                    drawn);

                // 闪抽用全屏渠道时不再借用浮窗的自动关闭时间：全屏窗口有自己的倒计时。
                if (_notificationService.UsesFullscreenNotificationService(NotificationSettingsType.QuickDraw))
                    _notificationService.CompleteFullscreenPresentation(
                        NotificationSettingsType.QuickDraw,
                        FullscreenNotificationComposer.CreateSnapshot(
                            NotificationSettingsType.QuickDraw,
                            FullscreenNotificationComposer.MapStudents(drawn),
                            fullscreenPool,
                            fullscreenTotalCount,
                            fullscreenRemainingCount,
                            courseName,
                            historyGroup,
                            SelectedStudentListName, textLibraryId));
            }

            var fullscreenVoiceActive = _notificationService?.UsesFullscreenNotificationService(NotificationSettingsType.QuickDraw) == true
                                        && Config.NotificationSettings.Fullscreen.ShowVoiceAnnouncement;
            if (!fullscreenVoiceActive && _voiceAnnouncementService is not null && VoiceAnnouncementSettings.VoiceAnnouncementEnabled)
                await _voiceAnnouncementService.SpeakStudentsAsync(drawn).ConfigureAwait(false);

            StartCooldown();
            ResetForNewRoundIfExhausted();
        }
        finally
        {
            SetDrawCommandRunning(false);
        }
    }

    [RelayCommand]
    private async Task ClearHistoryAsync()
    {
        if (!await _linkageDrawCoordinator.AuthorizeAsync(SecurityOperation.QuickDrawReset, () => Task.CompletedTask))
            return;
        ClearHistoryCore();
    }

    /// <summary>远程重置的非交互闸门：需要本机验证时返回拒绝。</summary>
    public RemoteDrawOutcome? EvaluateRemoteReset() =>
        ControlDrawGateRejections.From(_linkageDrawCoordinator.EvaluateGate(SecurityOperation.QuickDrawReset));

    /// <summary>
    ///     集控远程重置的**展示态**清理：快抽窗回到"还没抽过"的样子，不弹任何验证框。
    /// </summary>
    /// <remarks>
    ///     复用 <see cref="ClearHistoryCore" />（清结果列表、清 <c>LastDrawnStudent</c>、隐藏结果区、
    ///     恢复提示语），而不是只清临时记录——窗口里留着上一次抽到的人，看起来就是没重置。
    ///     快抽与点名共用同一份学生临时记录，所以远程重置学生会同时清这两个页面的展示态。
    /// </remarks>
    public void ResetRemotePresentation() => ClearHistoryCore();

    private void ClearHistoryCore()
    {
        _notificationAutoCloseTime = null;
        // 编排里「重置」也算一轮：即使没抽完，也按用户的语义进入下一轮。
        if (Config.EffectiveQuickDrawSettings.DrawMode == DrawMode.Orchestrated && _orchestrationStore is not null)
        {
            var profile = _orchestrationStore.FindActive(OrchestrationTarget.RollCall, SelectedStudentListName).FirstOrDefault();
            if (profile is not null)
                _orchestrationStore.SaveRuntime(AdvanceRuntime(profile, _orchestrationStore.GetRuntime(profile)));
        }

        _temporaryRecordService.ClearStudentScope(SelectedStudentListName, string.Empty, string.Empty);
        ResultItems.Clear();
        LastDrawnStudent = null;
        IsResultVisible = false;
        StatusText = QuickDrawResources.M_ResetDone;
        OnPropertyChanged(nameof(CanStartDraw));
    }

    private OrchestrationPlan? PrepareOrchestration(IReadOnlyList<Student> candidates)
    {
        if (_orchestrationStore is null || _orchestrationScheduler is null)
            return null;
        var profile = _orchestrationStore.FindActive(OrchestrationTarget.RollCall, SelectedStudentListName).FirstOrDefault();
        if (profile is null)
            return null;

        var runtime = _orchestrationStore.GetRuntime(profile);
        var drawn = new HashSet<Guid>();
        foreach (var key in _temporaryRecordService.GetStudentCounts(SelectedStudentListName, string.Empty, string.Empty).Keys)
        {
            if (Guid.TryParse(key, out var recordId))
                drawn.Add(recordId);
        }

        var round = profile.GetRound(runtime.Round);
        var order = _orchestrationScheduler.OrderRound(
            profile,
            round,
            candidates,
            drawn,
            new CryptoRandomSource(),
            _linkageDrawCoordinator.GetCourseName(),
            ResolveQuickDrawHistoryGroup());
        var nonExcludedIds = candidates
            .Select(student =>
            {
                ProfileRecordIdentity.EnsureRecordId(student);
                return student.RecordId;
            })
            .Where(recordId => profile.FindMember(recordId) is not { IsExcluded: true })
            .Distinct()
            .ToArray();
        var canAdvanceWhenEmpty = nonExcludedIds.Length > 0
            && (nonExcludedIds.All(drawn.Contains)
                || (profile.Rules.Defer && round.Skipped.Count > 0 && nonExcludedIds.All(round.Skipped.Contains)));
        return new OrchestrationPlan(profile, runtime.Round, profile.EffectiveRoundCount, order, canAdvanceWhenEmpty);
    }

    private void AdvanceOrchestration(OrchestrationPlan plan)
    {
        if (_orchestrationStore is null)
            return;

        _orchestrationStore.SaveRuntime(AdvanceRuntime(plan.Profile, _orchestrationStore.GetRuntime(plan.Profile)));
        // 下一轮所有人重新入池：不清掉本轮临时记录，下一轮开局就会人人被判为「已抽」。
        _temporaryRecordService.ClearStudentScope(SelectedStudentListName, string.Empty, string.Empty);
    }

    private static OrchestrationRuntime AdvanceRuntime(OrchestrationProfile profile, OrchestrationRuntime runtime)
    {
        runtime.Round = runtime.Round >= profile.EffectiveRoundCount ? 1 : runtime.Round + 1;
        runtime.UpdatedAt = DateTime.UtcNow;
        return runtime;
    }

    private sealed record OrchestrationPlan(
        OrchestrationProfile Profile,
        int Round,
        int RoundCount,
        IReadOnlyList<Student> Order,
        bool CanAdvanceWhenEmpty);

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

    public Task<bool> StartProtocolDrawAsync(bool protectLinkage = false) => !IsQuickDrawAvailable ? Task.FromResult(false) : _linkageDrawCoordinator.AuthorizeAsync(
        protectLinkage ? [SecurityOperation.QuickDrawStart, SecurityOperation.LinkageAction] : [SecurityOperation.QuickDrawStart],
        async () =>
        {
            LastDrawnStudent = null;
            await StartAuthorizedTriggeredDrawAsync();
        });

    public Task<bool> ResetProtocolDrawAsync(bool protectLinkage = false) => _linkageDrawCoordinator.AuthorizeAsync(
        protectLinkage ? [SecurityOperation.QuickDrawReset, SecurityOperation.LinkageAction] : [SecurityOperation.QuickDrawReset],
        () =>
        {
            ClearHistoryCore();
            return Task.CompletedTask;
        });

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
        bool allowInteractiveVerification = false)
    {
        if (!IsQuickDrawAvailable) return RemoteDrawOutcome.Invalid("feature_disabled");
        SecurityOperation[] operations = [SecurityOperation.QuickDrawStart, SecurityOperation.LinkageAction];
        var gate = _linkageDrawCoordinator.EvaluateGate(operations);
        if (gate == LinkageDrawGate.RequiresLocalVerification && allowInteractiveVerification)
            gate = LinkageDrawGate.Allowed;
        if (ControlDrawGateRejections.From(gate) is { } rejection)
            return rejection;

        if (IsDrawing)
            return RemoteDrawOutcome.Busy();

        LastDrawnStudent = null;
        var authorized = await _linkageDrawCoordinator.AuthorizeAsync(
            operations,
            async () => await StartAuthorizedTriggeredDrawAsync(),
            cancellationToken);

        if (!authorized)
            return RemoteDrawOutcome.Denied("local_verification_required");

        // 授权通过却没抽到人：名单空、候选池被重复限制掏空等。页面上已经写了原因，
        // 这里给控制台一个能分辨的细因，而不是笼统的"被拒绝"。
        return LastDrawnStudent is null
            ? RemoteDrawOutcome.Denied("no_candidate")
            : RemoteDrawOutcome.DrawnFrom(
                [ControlDrawnMembers.FromStudent(LastDrawnStudent)],
                SelectedStudentListName);
    }

    private void RefreshStudentLists()
    {
        StudentListNames.Clear();
        var names = _profileCatalogManager?.GetStudentListNames()
                    ?? (_profileService?.CurrentStudentList is { Name.Length: > 0 } current
                        ? [current.Name]
                        : []);

        foreach (var name in names)
            StudentListNames.Add(name);

        var mappedList = _courseRosterMapping?.ResolveStudentList(CourseDrawChannel.QuickDraw);
        var configuredList = Config.QuickDrawSettings.DefaultClass;
        var selected = !string.IsNullOrWhiteSpace(mappedList) && StudentListNames.Contains(mappedList)
            ? mappedList
            : configuredList;
        SelectedStudentListName = StudentListNames.Contains(selected) ? selected : string.Empty;
    }

    private bool TryLoadDefaultStudentList()
    {
        RefreshStudentLists();
        var mappedList = _courseRosterMapping?.ResolveStudentList(CourseDrawChannel.QuickDraw);
        var useMappedList = !string.IsNullOrWhiteSpace(mappedList) && StudentListNames.Contains(mappedList);
        var defaultClass = useMappedList ? mappedList! : Config.QuickDrawSettings.DefaultClass.Trim();
        if (!StudentListNames.Contains(defaultClass))
        {
            defaultClass = StudentListNames.FirstOrDefault() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(defaultClass))
            {
                StatusText = QuickDrawResources.M_DefaultListRequired;
                return false;
            }

            if (!useMappedList)
            {
                Config.QuickDrawSettings.DefaultClass = defaultClass;
                _configHandler.Save();
            }
        }

        if (SelectedStudentListName != defaultClass)
        {
            SelectedStudentListName = defaultClass;
        }
        else
        {
            // 选择属性未变化不代表共享档案就是该名单：点名页等其它会话可能已把共享档案切到别的名单，
            // 闪抽必须以解析出的默认名单为准，否则候选池会取自错误名单而证明文件名仍显示本名单。
            _profileService.LoadStudentProfile(defaultClass);
        }

        return true;
    }

    private void EnsureRestartTemporaryRecordsCleared(string listName)
    {
        if (Config.EffectiveRollCallSettings.ClearRecord == ClearRecordMode.Restarted)
            _temporaryRecordService.ClearStudentListOnce(listName);
    }

    private IEnumerable<Student> GetEligibleCandidates()
    {
        var threshold = DrawRepeatPolicy.ResolveThreshold(Config.EffectiveQuickDrawSettings.DrawMode, Config.EffectiveQuickDrawSettings.HalfRepeat);
        var counts = _temporaryRecordService.GetStudentCounts(SelectedStudentListName, string.Empty, string.Empty);
        return DrawCandidateFilter.FilterEligibleStudents(
            _profileService.CurrentStudentList?.Students ?? [],
            string.Empty,
            string.Empty,
            counts,
            threshold);
    }

    /// <summary>
    ///     名单里还有成员但当前轮次已无可抽成员时（NoRepeat/HalfRepeat 抽空），自动重置临时记录
    ///     并继续抽取，与点名/抽奖的抽空自动重置保持一致，避免闪抽停在「没有可抽取的成员」。
    /// </summary>
    private bool ResetForNewRoundIfExhausted()
    {
        var students = (_profileService.CurrentStudentList?.Students ?? [])
            .Where(student => student.IsCandidate)
            .ToList();
        if (students.Count == 0)
            return false;

        var threshold = DrawRepeatPolicy.ResolveThreshold(Config.EffectiveQuickDrawSettings.DrawMode, Config.EffectiveQuickDrawSettings.HalfRepeat);
        var counts = _temporaryRecordService.GetStudentCounts(SelectedStudentListName, string.Empty, string.Empty);
        if (DrawCandidateFilter.FilterEligibleStudents(students, string.Empty, string.Empty, counts, threshold).Any())
            return false;

        _temporaryRecordService.ResetStudentList(SelectedStudentListName);
        return true;
    }

    private async Task ShowPreviewAsync(IReadOnlyList<Student> candidates, int count, string animationMusic)
    {
        if (AnimationSettings.Animation == AnimationMode.NoAnimation)
            return;

        await _drawAudioService.StartAnimationMusicAsync(
            animationMusic,
            MusicSettings.AnimationMusicVolume,
            MusicSettings.AnimationMusicFadeIn, MusicSettings.AnimationMusicLoop).ConfigureAwait(true);

        var previewCts = new CancellationTokenSource();
        _previewCts = previewCts;
        var token = previewCts.Token;

        var manualStop = AnimationSettings.Animation == AnimationMode.ManualStop;
        var iterations = manualStop
            ? int.MaxValue
            : Math.Clamp(AnimationSettings.AutoplayCount, 1, 999);
        var delay = PreviewAnimationDuration;

        IsDrawing = true;
        try
        {
            for (var i = 0; i < iterations && !token.IsCancellationRequested; i++)
            {
                ReplaceResults(candidates.OrderBy(_ => Random.Shared.Next()).Take(count).ToList());
                IsResultVisible = true;
                TriggerPreviewAnimation();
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
                _previewCts = null;

            previewCts.Dispose();
            IsDrawing = false;
        }
    }

    private void StopPreview()
    {
        _previewCts?.Cancel();
        _ = _drawAudioService.StopAnimationMusicAsync(0, immediate: true);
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
        ResultItems.Clear();
        foreach (var student in students)
            ResultItems.Add(CreateResultItem(student));
    }

    private void TriggerResultAnimation()
    {
        ResultAnimationRevision++;
    }

    public void ShowNotificationResult(
        IReadOnlyCollection<string> items,
        int autoCloseTime,
        bool animate,
        bool preserveQuickDrawResult)
    {
        _notificationAutoCloseTime = Math.Clamp(autoCloseTime, 0, 60);
        NotificationAnimationEnabled = animate;
        if (!preserveQuickDrawResult || ResultItems.Count == 0)
        {
            ResultItems.Clear();
            foreach (var item in items.Where(item => !string.IsNullOrWhiteSpace(item)))
                ResultItems.Add(CreateNotificationResultItem(item));
        }

        if (ResultItems.Count == 0)
            return;

        IsResultVisible = true;
        OnPropertyChanged(nameof(ResultAutoCloseTime));
        NotificationDisplayRevision++;
    }

    public void ShowNotificationPreview(
        IReadOnlyCollection<string> items,
        bool preserveQuickDrawResult)
    {
        _notificationAutoCloseTime = null;
        if (!preserveQuickDrawResult || ResultItems.Count == 0)
        {
            ResultItems.Clear();
            foreach (var item in items.Where(item => !string.IsNullOrWhiteSpace(item)))
                ResultItems.Add(CreateNotificationResultItem(item));
        }

        if (ResultItems.Count == 0)
            return;

        IsResultVisible = true;
        OnPropertyChanged(nameof(ResultAutoCloseTime));
        TriggerPreviewAnimation();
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
                ShowNotificationPreview(frame.Select(FormatStudent).ToArray(), preserveQuickDrawResult: false);
                await Task.Delay(90, cancellationToken).ConfigureAwait(true);
            }

            ShowNotificationResult(
                results.Take(playbackCount).Select(CreatePlaybackStudent).Select(FormatStudent).ToArray(),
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
            ResultItems[index] = item with { TextBrush = ResolveNotificationTextBrush(item.AccentBrush) };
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
        DrawBlockedNotice = string.Empty;
        NotificationOpacity = null;
        NotificationTheme = null;
        NotificationInk = null;
        RefreshResultTextBrushes();
    }

    public void ResetForCourseLinkage()
    {
        ClearHistoryCore();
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

    private QuickDrawResultItem CreateResultItem(Student student)
    {
        var weight = BuildDisplayWeight(student);
        var accentBrush = ResolveAccentBrush();
        return new QuickDrawResultItem(
            FormatStudent(student),
            student.Tags,
            DisplaySettings.ShowTags && !string.IsNullOrWhiteSpace(student.Tags),
            DisplaySettings.DisplayStyle == DisplayStyleMode.Card,
            accentBrush,
            ResolveNotificationTextBrush(accentBrush),
            DisplaySettings.ShowWeightTransparency,
            $"权重 {weight:0.##}",
            BuildResultOpacity(weight),
            BuildImage(student),
            StudentImageSettings.StudentImage,
            StudentImageSettings.StudentImagePosition,
            AvatarInitialResolver.Resolve(student.Name, student.Id),
            StudentImageSettings.StudentImageSize);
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
            DisplaySettings.DisplayStyle == DisplayStyleMode.Card,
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

    private string FormatStudent(Student student)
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
        return _drawEngine.CalculateStudentWeight(
                (_profileService.CurrentStudentList?.Students ?? []).Where(s => s.IsCandidate).ToList(),
                courseName: _linkageDrawCoordinator.GetCourseName(),
                historyGroup: _historyGroupScope.Group)
            .FirstOrDefault(candidate => ReferenceEquals(candidate.Candidate, student))?.Weight ?? 1;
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
        IReadOnlyList<string>? groups = null;
        try
        {
            groups = _historyGroupCatalog.GetGroupNames(HistoryGroupKind.RollCall);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "读取历史记录组失败，本次闪抽按全部历史处理。");
        }

        _historyGroupScope = HistoryGroupScope.Resolve(Config.EffectiveQuickDrawSettings.HistoryGroup, groups);
        // 读取范围与写入归属刻意分开：闪抽不按组筛历史时（选择器不可见）仍要盖自己配置的默认记录组，
        // 否则闪抽、点名、抽奖的记录会一起挤进默认组。
        _recordGroup = _historyGroupScope.Group ?? HistoryGroupScope.ResolveRecordGroup(
            Config.EffectiveQuickDrawSettings.HistoryGroup, groups);
    }

    private void SettingsOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var isQuickDrawSettings = ReferenceEquals(sender, Config.EffectiveQuickDrawSettings);
        var isDefaultDrawSettings = ReferenceEquals(sender, Config.EffectiveDefaultDrawSettings);
        if (!isQuickDrawSettings && !isDefaultDrawSettings)
            return;

        if (isQuickDrawSettings && (string.IsNullOrEmpty(e.PropertyName)
                                    || e.PropertyName == nameof(QuickDrawSettingsConfig.HistoryGroup)))
        {
            RefreshHistoryGroupScope();
            OnPropertyChanged(nameof(IsHistoryGroupHintVisible));
            OnPropertyChanged(nameof(HistoryGroupHintText));
            OnPropertyChanged(nameof(IsHistoryGroupMissingHintVisible));
        }

        // DisplaySettings can come from either the quick-draw override or the default draw settings.
        // Rebuild the existing items so switching back to the default style removes the card immediately.
        if (ResultItems.Count > 0)
        {
            var isCardStyle = DisplaySettings.DisplayStyle == DisplayStyleMode.Card;
            for (var index = 0; index < ResultItems.Count; index++)
                ResultItems[index] = ResultItems[index] with { IsCardStyle = isCardStyle };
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
        OnPropertyChanged(nameof(CanStartDraw));
    });
}

public sealed record QuickDrawResultItem(
    string DisplayText,
    string Tags,
    bool IsTagsVisible,
    bool IsCardStyle,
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
    public bool IsPlaceholderVisible => IsImageEnabled && Image is null;
    public double InitialFontSize => ImageSize * 0.5;
    public Orientation ImageLayoutOrientation => ImagePosition is StudentImagePositionMode.Left or StudentImagePositionMode.Right
        ? Orientation.Horizontal
        : Orientation.Vertical;
    public bool IsImageBeforeText => IsImageEnabled && ImagePosition is StudentImagePositionMode.Left or StudentImagePositionMode.Top;
    public bool IsImageAfterText => IsImageEnabled && ImagePosition is StudentImagePositionMode.Right or StudentImagePositionMode.Bottom;
}
