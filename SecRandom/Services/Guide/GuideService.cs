using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.ComponentModel;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.Logging;
using SecRandom.Controls.Guide;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums.Guide;
using SecRandom.Core.Models.Guide;
using SecRandom.Core.Services;
using SecRandom.Core.Services.SimpleMode;
using SecRandom.Helpers;
using SecRandom.Models.Guide;

namespace SecRandom.Services.Guide;

/// <summary>
///     引导引擎：从资源 Uri 载入引导包 JSON，按「步骤 → 提示」顺序渲染气泡，
///     气泡内嵌引导员形象（黎悠）、进度指示与「跳过引导」入口。
///     所有公开方法都必须在 UI 线程调用。
/// </summary>
public partial class GuideService : ObservableObject, IGuideService
{
    /// <summary>内置引导包资源路径。加新引导包时在这里登记。</summary>
    private static readonly Uri[] GuidePackUris =
    [
        new("avares://SecRandom/Assets/Guides/secrandom.onboarding.json"),
        new("avares://SecRandom/Assets/Guides/secrandom.advanced.json")
    ];

    private const string AvatarResourceUri = "avares://SecRandom/Assets/Guides/liyou-avatar.png";

    private static readonly Dictionary<string, string> HostTypeMap = new()
    {
        ["MainWindow"] = "SecRandom.Views.MainView",
        ["SettingsView"] = "SecRandom.Views.SettingsView",
        ["FloatingWindow"] = "SecRandom.Views.FloatingWindow"
    };

    private readonly ILogger<GuideService> _logger;
    private readonly GuideStateConfig _state;
    private readonly Bitmap? _avatar;

    [ObservableProperty]
    private GuideStep? _currentStep;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGuideRunning))]
    private GuideLine? _currentLine;

    private GuideTopic? _currentTopic;
    private GuideLine[] _lines = [];
    private int _lineIndex = -1;
    private bool _isExecutingCommands;

    private TopLevel? _attachedTopLevel;
    private readonly List<(AdornerLayer Layer, Control Control)> _attachedAdorners = [];
    private Control? _currentCard;
    private GuideOverlay? _overlay;
    private Popup? _floatingPopup;
    private GuideSpotlight? _currentSpotlight;
    private Control? _anchoredTarget;
    private DispatcherTimer? _targetRetryTimer;
    private DispatcherTimer? _hostRetryTimer;
    private bool _manual;

    public event EventHandler? GuideStateChanged;
    internal event Action<string>? GuideStepCompleted;
    internal event Action? ProgressReset;

    public GuideService(ILogger<GuideService> logger)
    {
        _logger = logger;
        _avatar = LoadAvatar();
        LoadGuidePacks();

        var configService = IAppHost.GetService<ConfigServiceBase>();
        _state = configService.LoadConfig(new GuideStateConfig());
        MergeLessonProgress(_state);
        // 旧版布尔开关迁移：AutoPlayDisabled=true 的老配置归入「完全关闭教程」模式
        if (_state.AutoPlayDisabled && _state.DisplayMode == TutorialDisplayMode.Full)
            _state.DisplayMode = TutorialDisplayMode.Disabled;
    }

    public bool IsGuideRunning => CurrentStep is not null || CurrentLine is not null;

    /// <summary>当前引导挂载的宿主窗口；未播放时为 null</summary>
    public TopLevel? AttachedHost => _attachedTopLevel;

    private static Bitmap? LoadAvatar()
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri(AvatarResourceUri));
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    private void LoadGuidePacks()
    {
        var options = new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
        };

        foreach (var uri in GuidePackUris)
        {
            try
            {
                string json;
                using (var stream = AssetLoader.Open(uri))
                using (var reader = new StreamReader(stream))
                    json = reader.ReadToEnd();

                var pack = System.Text.Json.JsonSerializer.Deserialize<GuidePack>(options: options, json: json);
                if (pack is null || string.IsNullOrWhiteSpace(pack.Id))
                {
                    _logger.LogWarning("引导包 {Uri} 无效，已跳过", uri);
                    continue;
                }

                if (IGuideService.RegisteredGuidePacks.Any(x => x.Id == pack.Id))
                {
                    _logger.LogWarning("已存在相同 Id 的引导包 {Id}，已跳过 {Uri}", pack.Id, uri);
                    continue;
                }

                IGuideService.RegisteredGuidePacks.Add(pack);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "载入引导包 {Uri} 失败", uri);
            }
        }
    }

    private void SaveState() =>
        IAppHost.GetService<ConfigServiceBase>().SaveConfig(_state);

    /// <summary>教程显示模式：完全显示 / 仅显示内容（隐藏看板娘）/ 完全关闭教程。持久化。</summary>
    public TutorialDisplayMode DisplayMode
    {
        get => _state.DisplayMode;
        set
        {
            if (_state.DisplayMode == value)
                return;

            _state.DisplayMode = value;
            _state.AutoPlayDisabled = value == TutorialDisplayMode.Disabled;
            SaveState();
        }
    }

    /// <summary>是否全局禁用自动播放（由 <see cref="DisplayMode"/> 派生，供接口与埋点判断使用）。</summary>
    public bool IsAutoPlayDisabled
    {
        get => DisplayMode == TutorialDisplayMode.Disabled || SnoozedToday;
        set
        {
            if (!value) SnoozedToday = false;
            DisplayMode = value ? TutorialDisplayMode.Disabled : TutorialDisplayMode.Full;
        }
    }

    internal sealed record Lesson(string Path, string Title, string Description, string? SettingsGroup, bool IsSettings);

    internal IReadOnlyList<Lesson> GetLessons() =>
        IGuideService.RegisteredGuidePacks.SelectMany(pack => pack.Topics)
            .OrderBy(topic => topic.Order)
            .SelectMany(topic => topic.Steps.Where(step => step.ShowInCatalog && IsStepAvailable(step))
                .Select(step =>
                {
                    topic.Localizations.TryGetValue(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName,
                        out var copy);
                    var page = PagesRegistryService.SettingsItems.FirstOrDefault(item => item.Id == step.Page);
                    var group = PagesRegistryService.GroupItems.FirstOrDefault(item => item.Id == page?.GroupId)?.Name;
                    return new Lesson($"{topic.Id}/{step.Id}",
                        ResolveLocalizedText(copy?.Title, topic.Title),
                        ResolveLocalizedText(copy?.Text, topic.Description), group, step.Host == "SettingsView");
                }))
            .ToArray();

    /// <summary>从教程目录独立播放一个章节，允许重看已完成的章节。</summary>
    internal void PlayGuide(string stepPath)
    {
        var parsed = ParseStepPath(stepPath);
        if (parsed is not { } topicStep || !IsStepAvailable(topicStep.Step))
        {
            _logger.LogWarning("引导步骤 {Path} 当前不可用", stepPath);
            return;
        }

        StopGuide();
        _manual = true;
        var (topic, step) = topicStep;
        StartStep(topic, step);
    }

    /// <summary>
    ///     自动播放的内部实现，由 public 包装器 <see cref="BeginNotCompletedGuides" /> 在
    ///     全局禁用检查通过后调用。
    /// </summary>
    internal void PlayNotCompletedCore(params string[] paths)
    {
        if (IsGuideRunning)
            return;

        foreach (var path in paths)
        {
            if (ParseStepPath(path) is not { } entry || entry.Step.ManualOnly || !IsStepAvailable(entry.Step) ||
                GetLessonStatus($"{entry.Topic.Id}/{entry.Step.Id}") != "new")
                continue;

            StartStep(entry.Topic, entry.Step);
            break;
        }
    }

    /// <summary>
    ///     自动播放入口（public 包装器）：全局禁用开关在这里埋点——
    ///     开关打开时所有自动触发（业务代码、插件）都不会开播。
    /// </summary>
    public void BeginNotCompletedGuides(params string[] paths)
    {
        if (IsAutoPlayDisabled)
            return;

        PlayNotCompletedCore(paths);
    }

    /// <summary>
    ///     用户进入某个设置页时自动播放对应章节：只在该章节未完成时触发，
    ///     需先回答过欢迎引导（避免还没见过引导的用户被打扰），且受全局禁用开关控制。
    ///     欢迎询问只需回答一次，当日静音由 IsAutoPlayDisabled 单独判断。
    /// </summary>
    public void BeginGuideForSettingsPage(string pageId)
    {
        if (IsAutoPlayDisabled || IsGuideRunning || !GetIsGuideCompleted("welcome/ask"))
            return;

        var path = IGuideService.RegisteredGuidePacks.SelectMany(pack => pack.Topics)
            .SelectMany(topic => topic.Steps
                .Where(step => !step.ManualOnly && step.Host == "SettingsView" && step.Page == pageId && IsStepAvailable(step))
                .Select(step => $"{topic.Id}/{step.Id}"))
            .FirstOrDefault(candidate => GetLessonStatus(candidate) == "new");
        if (path is not null)
            BeginNotCompletedGuides(path);
    }

    public void StopGuide()
    {
        RememberPosition();
        _route.Clear();
        CleanupCurrentLine();
        SetGuideHost(null);
        _currentTopic = null;
        CurrentStep = null;
        CurrentLine = null;
        _lines = [];
        _lineIndex = -1;
        _manual = false;
        GuideStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SkipGuide()
    {
        if (CurrentStep is { } step && _currentTopic is { } topic)
            FinishProgress($"{topic.Id}/{step.Id}", skipped: step.ShowInCatalog);
        StopGuide();
    }

    public void PushEvent(string eventId)
    {
        if (_isExecutingCommands || string.IsNullOrWhiteSpace(eventId) || CurrentLine is not { } line)
            return;

        // 通用抽取课允许临时切到随机数。按实际成功的操作决定后续是否查看名单历史。
        if (line.WaitEvent == "tut.rollcall.start" && eventId is "tut.rollcall.start" or "tut.rollcall.numbers")
        {
            _numberDrawn = eventId == "tut.rollcall.numbers";
            // 从结果退回开始按钮后可以重选抽取方式，按本次结果重新计算剩余提示。
            _lines = CurrentStep!.Lines.Where(IsLineAvailable).ToArray();
            _lineIndex = Array.IndexOf(_lines, line);
        }
        else if (line.WaitEvent != eventId)
            return;

        _missedActions.Remove(CurrentStep!.Lines.IndexOf(line));
        AdvanceLine();
    }

    public void NotifyMainPageChanged(string pageId) => NotifyPageChanged("MainWindow", pageId);

    internal void NotifySettingsPageChanged(string pageId) => NotifyPageChanged("SettingsView", pageId);

    private void NotifyPageChanged(string host, string pageId)
    {
        // 自己的 Navigate 指令引起的切页不算「用户走神」
        if (_isExecutingCommands || CurrentStep is not { Page: { Length: > 0 } wanted } step ||
            step.Host != host)
            return;

        if (pageId != wanted)
        {
            _logger.LogInformation("用户导航到 {PageId}，当前引导绑定 {Wanted}，自动结束", pageId, wanted);
            StopGuide();
        }
    }

    public bool GetIsGuideCompleted(string stepPath) => _state.CompletedSteps.Contains(LessonPath(stepPath));

    public void SetIsGuideCompleted(string stepPath, bool completed)
    {
        stepPath = LessonPath(stepPath);
        ClearResumePosition(stepPath);
        _state.SkippedSteps.Remove(stepPath);
        if (completed)
        {
            if (!_state.CompletedSteps.Contains(stepPath))
                _state.CompletedSteps.Add(stepPath);
        }
        else
        {
            _state.CompletedSteps.Remove(stepPath);
        }

        SaveState();
    }

    public void ResetGuideProgress()
    {
        if (IsGuideRunning) StopGuide();
        _state.CompletedSteps.Clear();
        _state.ResumeLines.Clear();
        _state.ResumeRollCallAsNumbers = false;
        _state.SkippedSteps.Clear();
        _state.SnoozedOn = null;
        SaveState();
        ProgressReset?.Invoke();
        GuideStateChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- 步骤与提示推进 ----

    private void StartStep(GuideTopic topic, GuideStep step)
    {
        if (!IsStepAvailable(step))
        {
            StopGuide();
            return;
        }
        if (topic.Id == "rosterImport" && HasNoRosters() &&
            ParseStepPath("rosters/basics") is { } create && IsStepAvailable(create.Step))
        {
            _route.Insert(0, "rosterImport/basics");
            (topic, step) = create;
        }

        var keepHost = _attachedTopLevel is not null && CurrentStep?.Host == step.Host;
        CleanupCurrentLine(preserveOverlay: keepHost);
        if (!keepHost)
            SetGuideHost(null);
        _currentTopic = topic;
        CurrentStep = step;
        CurrentLine = null;
        _progressFinalized = false;
        _numberDrawn = topic.Id == "rollCall" && step.Id == "basics" &&
                       _state.ResumeRollCallAsNumbers && _state.ResumeLines.ContainsKey("rollCall/basics");
        _missedActions.Clear();
        _lines = step.Lines.Where(IsLineAvailable).ToArray();
        _lineIndex = ResumeIndex(topic, step);

        ExecuteCommands(step.Enter);
        if (!ReferenceEquals(CurrentStep, step))
            return;

        if (_lines.Length == 0)
        {
            StopGuide();
            return;
        }

        PrepareStepHost(step);
        if (!ReferenceEquals(CurrentStep, step)) return;

        // 宿主窗口可能在触发瞬间还没挂进可视树/生命周期（如启动画面关闭前后），
        // 与锚点控件选择器一样做短重试，窗口就绪后再播第一条
        var hostAttempts = 0;
        _hostRetryTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, (_, _) =>
        {
            if (CurrentStep != step)
                return;
            var topLevel = FindHost(step.Host);
            if (topLevel is not null && IsOnStepPage(step))
            {
                SetGuideHost(topLevel);
                if (topLevel is not Views.FloatingWindow floating || floating.PrepareForGuide())
                {
                    StartLine(_lines[_lineIndex]);
                    return;
                }
            }

            if (++hostAttempts >= 20)
            {
                _logger.LogWarning("等待引导宿主 {Host} 超时，已结束当前步骤", step.Host);
                StopGuide();
            }
        });
        _hostRetryTimer.Start();
    }

    private void PrepareStepHost(GuideStep step)
    {
        switch (step.Host)
        {
            case "MainWindow" when !IsOnStepPage(step) || (_manual && FindHost(step.Host) is null):
                App.ShowMainWindow(step.Page);
                break;
            case "SettingsView" when FindHost(step.Host) is not null:
                // Keep the current settings session, including its security preview state.
                if (!IsOnStepPage(step)) Views.SettingsView.Current?.SelectNavigationItemById(step.Page);
                break;
            case "SettingsView":
                App.ShowSettingsWindow(step.Page);
                break;
            case "FloatingWindow" when _manual && FindHost(step.Host) is null:
                App.ShowFloatingWindowForGuide();
                break;
        }
    }

    private static bool IsOnStepPage(GuideStep step) => string.IsNullOrEmpty(step.Page) ||
        step.Page == (step.Host == "SettingsView"
            ? Views.SettingsView.Current?.ViewModel.SelectedPageInfo?.Id
            : Views.MainView.Current?.ViewModel.SelectedPageInfo?.Id);

    /// <summary>按抽取结果与当前可用入口筛选提示。</summary>
    private bool IsLineAvailable(GuideLine line)
    {
        if (line.Condition == "listDraw" && _numberDrawn) return false;
        if (line.Condition == "fullMode" && IAppHost.TryGetService<IFeatureAvailabilityService>()?.IsSimpleModeEnabled == true)
            return false;
        if (!line.Anchor.StartsWith("nav:main.", StringComparison.Ordinal))
            return true;

        var pageId = line.Anchor["nav:".Length..];
        var simple = IAppHost.TryGetService<IFeatureAvailabilityService>()?.IsSimpleModeEnabled == true;
        return !simple || SimpleModePolicy.IsMainPageAllowed(pageId);
    }

    private static bool IsStepAvailable(GuideStep step)
    {
        var simple = IAppHost.TryGetService<IFeatureAvailabilityService>()?.IsSimpleModeEnabled == true;
        return step.Host switch
        {
            "SettingsView" => (!simple || SimpleModePolicy.IsSettingsPageAllowed(step.Page)) &&
                              PagesRegistryService.SettingsItems.Any(page => page.Id == step.Page),
            "MainWindow" => !simple || SimpleModePolicy.IsMainPageAllowed(step.Page),
            "FloatingWindow" when step.ShowInCatalog => !simple || App.FloatingWindowForNotice is not null,
            _ => true
        };
    }

    private void SetGuideHost(TopLevel? host)
    {
        if (ReferenceEquals(_attachedTopLevel, host))
            return;

        if (_attachedTopLevel is Window previousWindow)
            previousWindow.PropertyChanged -= HostOnPropertyChanged;
        if (_attachedTopLevel is Views.FloatingWindow previousFloating)
            previousFloating.FinishGuide();

        _attachedTopLevel = host;
        if (host is Window window)
            window.PropertyChanged += HostOnPropertyChanged;
    }

    private void StartLine(GuideLine line, bool executeEnter = true)
    {
        CleanupCurrentLine(preserveOverlay: true);

        if (_currentTopic is null || CurrentStep is null || _attachedTopLevel is null)
            return;

        CurrentLine = line;
        if (executeEnter)
            ExecuteCommands(line.Enter);
        if (!ReferenceEquals(CurrentLine, line))
            return;

        GuideStateChanged?.Invoke(this, EventArgs.Empty);
        if (!ReferenceEquals(CurrentLine, line))
            return;

        // 动手步骤留下的抽屉会遮住工具栏锚点：需要回主体的行先把它收起来。
        if (line.CloseDrawer && CurrentStep.Host == "SettingsView")
            Views.SettingsView.Current?.CloseDrawer();

        var anchor = line.Anchor;
        if (string.IsNullOrWhiteSpace(anchor))
        {
            RenderLine(line, null);
            return;
        }

        if (anchor.StartsWith("nav:", StringComparison.Ordinal))
        {
            if (CurrentStep.Host == "SettingsView")
                Views.SettingsView.Current?.OpenNavigationForGuide();
            else
                Views.MainView.Current?.OpenNavigationForGuide();
        }

        var target = ResolveAnchor(anchor);
        if (target is not null)
        {
            RenderLine(line, target);
            return;
        }

        // 锚点控件（如刚导航到的页面内容）可能还没挂到树上，短暂重试后再判断是否可显示。
        var attempts = 0;
        _targetRetryTimer?.Stop();
        _targetRetryTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(75), DispatcherPriority.Background, (_, _) =>
        {
            var found = ResolveAnchor(anchor);
            if (found is not null)
            {
                _targetRetryTimer?.Stop();
                _targetRetryTimer = null;
                if (CurrentLine == line)
                    RenderLine(line, found);
                return;
            }

            if (++attempts >= (line.OptionalAnchor ? 6 : 40))
            {
                _targetRetryTimer?.Stop();
                _targetRetryTimer = null;
                if (CurrentLine == line)
                {
                    if (line.SkipIfMissing && _lines.Length > 1)
                        RemoveMissingLine();
                    else if (line.OptionalAnchor)
                        RenderLine(line, null);
                    else
                    {
                        _logger.LogWarning("找不到引导锚点 {Anchor}，已结束当前引导", anchor);
                        StopGuide();
                    }
                }
            }
        });
        _targetRetryTimer.Start();
    }

    private void RenderLine(GuideLine line, Control? target)
    {
        if (_attachedTopLevel is not { } host)
            return;

        var root = host.Content as Control ?? host;
        // 可在本条提示内改选名单、范围或补全映射，暂时禁用时仍须保留操作说明。
        _anchoredTarget = target;
        var card = _currentCard = CreateTeachingCard(line);
        if (target is not null)
        {
            target.DetachedFromVisualTree += AnchorOnDetached;
            target.BringIntoView();
            ObserveAction(target, line);
        }

        if (line.Spotlight)
        {
            _currentSpotlight = new GuideSpotlight { Target = target, IsHitTestVisible = false };
            AttachAdorner(_currentSpotlight, root);
        }
        else if (line.Highlight && target is not null)
        {
            AttachAdorner(new GuideHighlight { IsHitTestVisible = false }, target);
        }

        var placementTarget = line.Point ? target : null;
        Control container;
        var alreadyAttached = false;
        if (host is Views.FloatingWindow floating)
            container = CreateFloatingPopup(floating, card, placementTarget ?? root);
        else if (_overlay is { } overlay)
        {
            overlay.ShowCard(card, placementTarget);
            container = overlay;
            alreadyAttached = true;
        }
        else
            container = _overlay = new GuideOverlay(card, placementTarget);

        if (!alreadyAttached && !AttachAdorner(container, root))
        {
            StopGuide();
            return;
        }

        if (host is Window window &&
            (host is not Views.FloatingWindow floatingHost || floatingHost.AllowsGuideActivation))
        {
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;
            window.Activate();
        }

        if (container is Popup popup)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_floatingPopup, popup) && popup.IsAttachedToVisualTree())
                {
                    popup.IsOpen = true;
                    AnimateCardEntrance(card);
                }
            }, DispatcherPriority.Background);
        }
        else if (!alreadyAttached)
            AnimateCardEntrance(card);
    }

    private static void AnimateCardEntrance(Control card)
    {
        if (UiMotion.IsReduced)
            return;
        var visual = Avalonia.Rendering.Composition.ElementComposition.GetElementVisual(card);
        if (visual is null)
            return;
        var animation = visual.Compositor.CreateScalarKeyFrameAnimation();
        animation.Duration = TimeSpan.FromMilliseconds(180);
        animation.InsertKeyFrame(0, 0);
        animation.InsertKeyFrame(1, 1);
        visual.StartAnimation(nameof(visual.Opacity), animation);
    }

    private Popup CreateFloatingPopup(Window floating, Control card, Control target)
    {
        var screen = floating.Screens.ScreenFromWindow(floating) ?? floating.Screens.Primary;
        var toRight = screen is null || floating.Position.X + floating.Bounds.Width * floating.RenderScaling / 2
            <= screen.WorkingArea.Center.X;
        if (screen is not null)
        {
            card.MaxWidth = Math.Min(card.MaxWidth, screen.WorkingArea.Width / screen.Scaling - 24);
            card.MaxHeight = screen.WorkingArea.Height / screen.Scaling - 24;
        }

        return _floatingPopup = new Popup
        {
            Child = card,
            PlacementTarget = target,
            Placement = toRight ? PlacementMode.Right : PlacementMode.Left,
            HorizontalOffset = toRight ? 12 : -12,
            PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.SlideX |
                                            PopupPositionerConstraintAdjustment.SlideY,
            IsLightDismissEnabled = false,
            TakesFocusFromNativeControl = false
        };
    }

    internal Border CreateTeachingCard(GuideLine line)
    {
        var card = new Border
        {
            MaxWidth = 500,
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Child = new ScrollViewer { Content = BuildTipContent(line) }
        };
        card.Bind(Border.BackgroundProperty, new DynamicResourceExtension("SolidBackgroundFillColorBaseBrush"));
        card.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("ControlElevationBorderBrush"));
        return card;
    }

    /// <summary>
    ///     构建气泡内容：左列是黎悠全身立绘（不裁切），右列是标题/进度 + 正文 + 命令按钮行
    ///     （末尾自动带「跳过引导」）。
    /// </summary>
    internal Control BuildTipContent(GuideLine line)
    {
        var localization = ResolveLineLocalization(line);
        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), MaxWidth = 420, ColumnSpacing = 12 };

        // 左列：立绘整张展示，按高度等比缩放，不做任何裁切；「仅显示内容」模式下隐藏
        if (_avatar is not null && DisplayMode != TutorialDisplayMode.ContentOnly)
        {
            var avatar = new Image
            {
                Source = _avatar,
                Height = 172,
                MaxWidth = 120,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapInterpolationMode(avatar, BitmapInterpolationMode.HighQuality);
            Grid.SetColumn(avatar, 0);
            root.Children.Add(avatar);
        }

        // 右列：文本区
        var content = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(content, 1);

        // 头部：标题 + 进度
        var header = new StackPanel { Spacing = 2 };
        var title = ResolveLocalizedText(localization?.Title, line.Title);
        if (!string.IsNullOrEmpty(title))
            header.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (CurrentStep is not null && _lineIndex >= 0 && _lines.Length > 1)
        {
            // 进度行：左侧「第几条 / 共几条」，右侧环形进度（单行提示无进度可言，不显示）
            var progressRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            progressRow.Children.Add(new TextBlock
            {
                Text = $"{_lineIndex + 1} / {_lines.Length}",
                FontSize = 11,
                Opacity = 0.65,
                VerticalAlignment = VerticalAlignment.Center
            });
            progressRow.Children.Add(CreateProgressRing((double)(_lineIndex + 1) / _lines.Length));
            header.Children.Add(progressRow);
        }
        content.Children.Add(header);

        var text = ResolveLocalizedText(localization?.Text, line.Text);
        if (line.WaitEvent.Length > 0 && _anchoredTarget is null && ReferenceEquals(CurrentLine, line))
            text += Environment.NewLine + TutorialText("C_Unavailable");
        if (!string.IsNullOrEmpty(text))
            content.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });

        // 按钮行：跳过在左（询问步骤不显示），命令在右
        var buttonRow = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        if (CurrentStep is not { HideSkip: true })
        {
            if (CurrentStep is { ShowInCatalog: true })
            {
                var pause = new Button { Content = TutorialText("C_Pause"), Padding = new Thickness(8, 4, 8, 4) };
                pause.Click += (_, _) => { if (ReferenceEquals(CurrentLine, line)) StopGuide(); };
                buttonRow.Children.Add(pause);
            }
            var skip = new Button
            {
                Content = Langs.Common.Resources.Guide_BarrierSkip,
                Padding = new Thickness(8, 4, 8, 4),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            skip.Click += (_, _) => { if (ReferenceEquals(CurrentLine, line)) SkipGuide(); };
            buttonRow.Children.Add(skip);
        }

        var commandButtons = line.Commands.Select((command, index) => (command, index))
            .Where(entry => CanShowCommand(entry.command)).ToArray();
        // 强调色按钮：优先用数据声明的 AccentCommand 序号，默认最后一个
        var accentPosition = line.AccentCommand >= 0
            ? Array.FindIndex(commandButtons, entry => entry.index == line.AccentCommand)
            : -1;
        if (accentPosition < 0)
            accentPosition = commandButtons.Length - 1;
        if (_lineIndex > 0 && !commandButtons.Any(entry => entry.command.Kind == GuideCommandKind.Previous))
        {
            var previous = new Button
            {
                Content = Langs.SettingsPages.Tutorial.Resources.C_Previous,
                Padding = new Thickness(12, 5, 12, 5)
            };
            previous.Click += (_, _) =>
            {
                if (ReferenceEquals(CurrentLine, line))
                    ExecuteCommand(new GuideCommand { Kind = GuideCommandKind.Previous });
            };
            buttonRow.Children.Add(previous);
        }
        for (var i = 0; i < commandButtons.Length; i++)
        {
            var (command, index) = commandButtons[i];
            var label = ResolveCommandLabel(localization, line, index);
            if (command.Kind == GuideCommandKind.Stop && _route.Any(ShouldOfferLesson))
                label = TutorialText("C_ContinueTask");
            // 防线：非末行的 next 必定只是前进一条，标签强制为「下一条」，
            // 避免引导包数据错标「完成」误导用户（真实完成只出现在末行）。
            // 等待事件的句子例外：那里的 next 是"跳过这次动手"，按数据给的标签显示。
            if (command.Kind == GuideCommandKind.Next && _lineIndex < _lines.Length - 1 &&
                string.IsNullOrEmpty(line.WaitEvent))
                label = Langs.SettingsPages.Tutorial.Resources.C_Next;
            var button = new Button
            {
                Content = label,
                Padding = new Thickness(12, 5, 12, 5)
            };
            if (i == accentPosition)
                button.Classes.Add("accent");
            button.Click += (_, _) => ExecuteLabeledCommand(line, index);
            buttonRow.Children.Add(button);
        }

        content.Children.Add(buttonRow);
        root.Children.Add(content);
        return root;
    }

    /// <summary>
    ///     环形进度指示器：淡色轨道圆 + 强调色进度弧（从顶部顺时针），
    ///     颜色绑定主题 SystemAccentColor，不做主题硬编码。
    /// </summary>
    internal static Control CreateProgressRing(double progress, double size = 14)
    {
        const double strokeThickness = 2.5;
        var panel = new Panel { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };

        var accentBrush = new SolidColorBrush();
        accentBrush.Bind(SolidColorBrush.ColorProperty, new DynamicResourceExtension("SystemAccentColor"));

        if (progress >= 1)
        {
            panel.Children.Add(new Ellipse
            {
                Width = size,
                Height = size,
                StrokeThickness = strokeThickness,
                Stroke = accentBrush
            });
            return panel;
        }

        panel.Children.Add(new Ellipse
        {
            Width = size,
            Height = size,
            StrokeThickness = strokeThickness,
            Stroke = accentBrush,
            Opacity = 0.25
        });

        if (progress <= 0)
            return panel;

        var radius = (size - strokeThickness) / 2;
        var center = size / 2;
        var angle = 360 * progress;
        var radians = (angle - 90) * Math.PI / 180;
        var start = new Point(center, center - radius);
        var end = new Point(center + radius * Math.Cos(radians), center + radius * Math.Sin(radians));
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(start, false);
            context.ArcTo(end, new Size(radius, radius), 0, angle > 180, SweepDirection.Clockwise);
            context.EndFigure(false);
        }

        panel.Children.Add(new Avalonia.Controls.Shapes.Path
        {
            Width = size,
            Height = size,
            StrokeThickness = strokeThickness,
            Stroke = accentBrush,
            Data = geometry
        });
        return panel;
    }

    private static GuideLineLocalization? ResolveLineLocalization(GuideLine line)
    {
        var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return line.Localizations is not null && line.Localizations.TryGetValue(language, out var localization)
            ? localization
            : null;
    }

    private static string ResolveLocalizedText(string? localized, string fallback) =>
        string.IsNullOrWhiteSpace(localized) ? fallback : localized;

    private static string ResolveCommandLabel(GuideLineLocalization? localization, GuideLine line, int commandIndex)
    {
        var localizedLabel = localization?.CommandLabels?.ElementAtOrDefault(commandIndex);
        return ResolveLocalizedText(localizedLabel, line.Commands[commandIndex].Label);
    }

    private bool CanShowCommand(GuideCommand command) => !string.IsNullOrEmpty(command.Label) &&
        (command.Kind != GuideCommandKind.Previous || _lineIndex > 0) &&
        (_route.Count == 0 || command.Kind is not (GuideCommandKind.Navigate or GuideCommandKind.Jump)) &&
        (command.Kind != GuideCommandKind.Jump || (ShouldOfferLesson(command.Target) && IsAvailablePath(command.Target))) &&
        (command.Kind != GuideCommandKind.Route || CanStartRoute(command.Target));

    /// <summary>
    ///     执行点击的命令及其后续的「续接命令」（不带 Label 的命令，如按钮跳转后衔接下一步骤）。
    /// </summary>
    private void ExecuteLabeledCommand(GuideLine line, int index)
    {
        if (!ReferenceEquals(CurrentLine, line) || index < 0 || index >= line.Commands.Count)
            return;

        _isExecutingCommands = true;
        try
        {
            ExecuteCommand(line.Commands[index]);
            for (var i = index + 1; i < line.Commands.Count && string.IsNullOrEmpty(line.Commands[i].Label); i++)
                ExecuteCommand(line.Commands[i]);
        }
        finally
        {
            _isExecutingCommands = false;
        }
    }

    private void HostOnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty && sender is Window { IsVisible: false })
            StopGuide();
    }

    private void AnchorOnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_currentCard is not { } card || CurrentLine is not { } line)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_currentCard, card))
                StartLine(line, executeEnter: false);
        }, DispatcherPriority.Background);
    }

    private void AdvanceLine()
    {
        if (_currentTopic is null || CurrentStep is null)
            return;

        if (_lineIndex + 1 < _lines.Length)
        {
            StartLine(_lines[++_lineIndex]);
            return;
        }

        // 步骤播完：标记完成并尝试下一步骤
        TryMarkCurrentStepCompleted();
        var stepIdx = _currentTopic.Steps.IndexOf(CurrentStep);
        if (ContinueRoute()) return;
        if (!_manual && _currentTopic.Steps.Count > stepIdx + 1)
            StartStep(_currentTopic, _currentTopic.Steps[++stepIdx]);
        else
            StopGuide();
    }

    private void TryMarkCurrentStepCompleted()
    {
        if (_currentTopic is null || CurrentStep is null)
            return;

        var path = $"{_currentTopic.Id}/{CurrentStep.Id}";
        FinishProgress(path, skipped: _missedActions.Count > 0);
    }

    // ---- 指令执行 ----

    private void ExecuteCommands(List<GuideCommand> commands)
    {
        var wasExecutingCommands = _isExecutingCommands;
        _isExecutingCommands = true;
        try
        {
            foreach (var command in commands)
                ExecuteCommand(command);
        }
        finally
        {
            _isExecutingCommands = wasExecutingCommands;
        }
    }

    private void ExecuteCommand(GuideCommand command)
    {
        switch (command.Kind)
        {
            case GuideCommandKind.None:
                break;

            case GuideCommandKind.Next:
                if (CurrentLine is { WaitEvent.Length: > 0 } skipped && CurrentStep is { } current)
                    _missedActions.Add(current.Lines.IndexOf(skipped));
                AdvanceLine();
                break;

            case GuideCommandKind.Previous when CurrentStep is not null && _lineIndex - 1 >= 0:
                StartLine(_lines[--_lineIndex]);
                break;

            case GuideCommandKind.Jump:
                if (ParseStepPath(command.Target) is { } parsed && IsStepAvailable(parsed.Step))
                {
                    if (CurrentLine is not null && CurrentStep is { } currentStep &&
                        currentStep.Lines.Skip(currentStep.Lines.IndexOf(CurrentLine)).Any(l => l.WaitEvent.Length > 0))
                        RememberPosition(); // 先去准备名单，不等于已经完成了抽取。
                    else
                        TryMarkCurrentStepCompleted();
                    StartStep(parsed.Topic, parsed.Step);
                }

                break;

            case GuideCommandKind.Stop:
                TryMarkCurrentStepCompleted();
                if (!ContinueRoute()) StopGuide();
                break;

            case GuideCommandKind.Snooze:
            case GuideCommandKind.Disable:
                TryMarkCurrentStepCompleted();
                if (command.Kind == GuideCommandKind.Snooze) SnoozedToday = true;
                else DisplayMode = TutorialDisplayMode.Disabled;
                StopGuide();
                break;

            case GuideCommandKind.Route:
                if (!CanStartRoute(command.Target)) break;
                TryMarkCurrentStepCompleted();
                StartRoute(command.Target);
                break;

            case GuideCommandKind.Navigate:
                if (command.Page.StartsWith("settings.", StringComparison.Ordinal))
                    App.ShowSettingsWindow(command.Page);
                else if (Views.MainView.Current is { } mainView)
                    mainView.SelectNavigationItemById(command.Page);
                else
                    App.ShowMainWindow(command.Page);
                break;

            case GuideCommandKind.Open:
                IAppHost.TryGetService<global::SecRandom.Services.Desktop.IExternalLauncher>()?
                    .TryOpenUri(command.Uri);
                break;

            default:
                _logger.LogDebug("忽略引导指令 {Kind}", command.Kind);
                break;
        }
    }

    // ---- 目标查找 ----

    private TopLevel? FindHost(string? hostName)
    {
        if (string.IsNullOrWhiteSpace(hostName))
            return _attachedTopLevel;

        var typeName = HostTypeMap.TryGetValue(hostName, out var mapped) ? mapped : hostName;

        var windows = (App.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows ?? [];

        foreach (var window in windows)
        {
            if (!window.IsVisible)
                continue;
            if (window.GetType().FullName == typeName)
                return window;

            var visual = window.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(x => x.IsEffectivelyVisible && x.GetType().FullName == typeName);
            if (visual is not null)
                return window;
        }

        // 兜底：主界面走 MainView.Current（它挂在主窗口上），悬浮窗走 App 的只读访问器。
        // 某些启动时序下 lifetime.Windows 可能还没把目标窗口登记进来。
        if (hostName == "MainWindow" && Views.MainView.Current is { } mainView &&
            TopLevel.GetTopLevel(mainView) is Window { IsVisible: true } mainTopLevel)
            return mainTopLevel;
        if (hostName == "SettingsView" && Views.SettingsView.Current is { } settingsView &&
            TopLevel.GetTopLevel(settingsView) is Window { IsVisible: true } settingsTopLevel)
            return settingsTopLevel;

        if (typeName == HostTypeMap["FloatingWindow"] &&
            App.FloatingWindowForNotice is { IsVisible: true } floating)
            return floating;

        return null;
    }

    private Control? ResolveAnchor(string anchor)
    {
        if (_attachedTopLevel is null || string.IsNullOrWhiteSpace(anchor))
            return null;

        if (anchor.StartsWith("nav:", StringComparison.Ordinal))
            return _attachedTopLevel.GetVisualDescendants().OfType<FANavigationViewItem>()
                .FirstOrDefault(item => item.IsEffectivelyVisible &&
                    item.Tag is SecRandom.Core.Attributes.PageInfo info && info.Id == anchor[4..] &&
                    item.Bounds.Width > 0 && item.Bounds.Height > 0);

        if (anchor.StartsWith('#'))
            return FindDescendantByName(_attachedTopLevel, anchor[1..]);

        return _attachedTopLevel.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(x => x.IsEffectivelyVisible && x.Classes.Contains(anchor));
    }

    private static Control? FindDescendantByName(Visual root, string name)
    {
        foreach (var child in root.GetVisualChildren())
        {
            if (child is Control { Name: var n } control && n == name)
            {
                foreach (var expander in control.GetVisualAncestors().OfType<FASettingsExpander>())
                    expander.IsExpanded = true;
                if (control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0)
                    return control;
            }

            var result = FindDescendantByName(child, name);
            if (result is not null)
                return result;
        }

        return null;
    }

    private static (GuideTopic Topic, GuideStep Step)? ParseStepPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var parts = LessonPath(path).Split('/', 2);
        var topic = IGuideService.RegisteredGuidePacks
            .SelectMany(x => x.Topics)
            .FirstOrDefault(x => x.Id == parts[0]);
        if (topic is null)
            return null;

        var step = parts.Length < 2 ? topic.Steps.FirstOrDefault() : topic.Steps.FirstOrDefault(x => x.Id == parts[1]);
        return step is null ? null : (topic, step);
    }

    // ---- Adorner 管理 ----

    private bool AttachAdorner(Control adorner, Control adorned)
    {
        var layer = AdornerLayer.GetAdornerLayer(adorned);
        if (layer is null)
            return false;

        AdornerLayer.SetIsClipEnabled(adorner, false);
        layer.Children.Add(adorner);
        AdornerLayer.SetAdornedElement(adorner, adorned);
        _attachedAdorners.Add((layer, adorner));
        return true;
    }

    private void CleanupCurrentLine(bool preserveOverlay = false)
    {
        _detachAction?.Invoke();
        _detachAction = null;
        _targetRetryTimer?.Stop();
        _targetRetryTimer = null;
        _hostRetryTimer?.Stop();
        _hostRetryTimer = null;

        if (_floatingPopup is not null)
        {
            _floatingPopup.IsOpen = false;
            _floatingPopup.PlacementTarget = null;
            _floatingPopup = null;
        }
        _currentCard = null;

        if (_currentSpotlight is not null)
        {
            _currentSpotlight.Target = null;
            _currentSpotlight = null;
        }

        if (_anchoredTarget is not null)
        {
            _anchoredTarget.DetachedFromVisualTree -= AnchorOnDetached;
            _anchoredTarget = null;
        }

        for (var index = _attachedAdorners.Count - 1; index >= 0; index--)
        {
            var (layer, adorner) = _attachedAdorners[index];
            if (preserveOverlay && ReferenceEquals(adorner, _overlay))
                continue;
            layer.Children.Remove(adorner);
            _attachedAdorners.RemoveAt(index);
        }
        if (!preserveOverlay)
            _overlay = null;
    }
}
