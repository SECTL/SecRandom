using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Behaviors;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Helpers;
using SecRandom.Services.Notification;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;
using FullscreenResources = SecRandom.Langs.Fullscreen.Resources;

namespace SecRandom.Views.Fullscreen;

/// <summary>全屏窗口与设置页共用的展示区域。预览只接收示例快照，不创建窗口。</summary>
public partial class FullscreenNotificationStage : UserControl, IDisposable
{
    private const int CountdownFrameMilliseconds = 16;

    /// <summary>结果画面上最多显示几个头像；再多就只是一排缩略图，不如留给结果文字。</summary>
    private const int MaxAvatars = 8;

    /// <summary>
    ///     结果文字列宽占舞台宽度的比例。
    ///     焦点：打字机每显示一个字都要求文本框尺寸恒定（否则居中容器每帧重新测量，已有文字会被推着走），
    ///     所以这里给文字一个**从第一帧到最后一帧都不变**的宽度；同时不再写死 1600 的上限，
    ///     否则 2K/4K 屏上正文会被挤在中间一条、两侧空白比正文还宽。
    /// </summary>
    private const double ResultTextColumnWidthRatio = 0.94;

    /// <summary>内容层左右各 40 的内边距，共 80：结果列宽必须扣掉它，否则文字会压到边缘。</summary>
    private const double ResultTextColumnHorizontalMargin = 80;

    /// <summary>结果列宽的下限：窗口再窄也不把每一行挤成两三个字。</summary>
    private const double ResultTextColumnMinWidth = 240;

    /// <summary>舞台尺寸还取不到时的兜底列宽（1920 宽屏幕按上面的比例算出来的值）。</summary>
    private const double ResultTextColumnFallbackWidth = 1760;

    /// <summary>
    ///     自定义图片背景上固定盖一层压暗，保证文字可读；其余背景模式不压暗。
    ///     遮罩浓度刻意不做成设置项——主题/纯色/渐变本来就是用户选的配色，再压一层只会让它们变脏。
    /// </summary>
    private const double ImageOverlayOpacity = 0.35;

    /// <summary>深色主题下的正文色（近白）。</summary>
    private static readonly Color DarkThemeBodyColor = Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF);

    /// <summary>浅色主题下的正文色（近黑），否则浅底白字整屏不可读。</summary>
    private static readonly Color LightThemeBodyColor = Color.FromArgb(0xF2, 0x1A, 0x1D, 0x22);

    private FullscreenImageWall? _imageWall;
    private readonly MainConfigHandler _configHandler;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private readonly ScaleTransform _topEdgeScale = new(1, 1);
    private readonly ScaleTransform _bottomEdgeScale = new(1, 1);
    private readonly ScaleTransform _leftEdgeScale = new(1, 1);
    private readonly ScaleTransform _rightEdgeScale = new(1, 1);

    private CancellationTokenSource? _lifetimeCts = new();
    private CancellationTokenSource? _playCts;
    private CancellationTokenSource? _countdownCts;
    private FullscreenPresentationSeed? _seed;
    private Bitmap? _backgroundBitmap;
    private Color _accentColor;
    private Color _bodyColor = DarkThemeBodyColor;
    private double _bodyFontSize = 64;

    /// <summary>当前背景是否是浅色（决定正文用深色还是浅色）。由背景模式与主题共同推出，不是"主题是否浅色"。</summary>
    private bool _lightBackground;

    /// <summary>当前背景是不是自定义图片：只有图片需要遮罩与暗角压边，纯色/渐变/主题底不压。</summary>
    private bool _backgroundUsesImage;
    private bool _isClosed;
    private int _voiceCueInvoked;
    private readonly FullscreenNotificationWindow? _window;
    private readonly List<Bitmap> _avatars = [];

    internal FullscreenNotificationStage(MainConfigHandler configHandler, FullscreenNotificationWindow? window = null)
    {
        _window = window;
        _configHandler = configHandler;
        _logger = IAppHost.TryGetService<ILogger<FullscreenNotificationWindow>>()
                  ?? NullLogger<FullscreenNotificationWindow>.Instance;

        InitializeComponent();

        // 强调色默认跟随主题；每次播放前还会按最新设置重新解析一次。
        _accentColor = ThemeAccentColor.Resolve();

        CloseHintText.Text = FullscreenResources.Fullscreen_CloseHint;

        EdgeTop.RenderTransform = _topEdgeScale;
        EdgeTop.RenderTransformOrigin = new RelativePoint(0, 0.5, RelativeUnit.Relative);
        EdgeBottom.RenderTransform = _bottomEdgeScale;
        EdgeBottom.RenderTransformOrigin = new RelativePoint(1, 0.5, RelativeUnit.Relative);
        EdgeLeft.RenderTransform = _leftEdgeScale;
        EdgeLeft.RenderTransformOrigin = new RelativePoint(0.5, 0, RelativeUnit.Relative);
        EdgeRight.RenderTransform = _rightEdgeScale;
        EdgeRight.RenderTransformOrigin = new RelativePoint(0.5, 1, RelativeUnit.Relative);

        SizeChanged += (_, _) => ResizeAdvanced();
        if (_window is null) ShowStage();
    }

    internal void ShowStage() => RootBorder.Opacity = 1;

    /// <summary>会话是否已经结束（关闭后不再接受任何播放请求）。</summary>
    public bool IsClosed
    {
        get
        {
            lock (_gate)
            {
                return _isClosed;
            }
        }
    }

    /// <summary>
    ///     用冻结的候选池准备图片墙或高级动画。文字和网格在结果提交后呈现。
    /// </summary>
    public void BeginIdle(FullscreenPresentationSeed seed)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => BeginIdle(seed));
            return;
        }

        if (IsClosed)
            return;

        try
        {
            CancelPlayback();
            CancelCountdown();
            StopAdvanced();
            HideCountdownChrome();
            _seed = seed;

            var settings = GetFullscreenSettings();
            _accentColor = ResolveAccent(settings);
            _bodyFontSize = ComputeBodyFontSize(null, settings);

            ResetStage();
            ApplyAppearance(settings);
            UpdateHeader(
                seed.ScopeName,
                BuildKindLabel(seed.Kind),
                BuildRemainingText(seed.Kind, seed.RemainingCount, seed.TotalCount, settings.ShowRemainingCount));

            if (seed.Content == ResultContent.Image)
            {
                var lowSpec = _configHandler.Data.General.PerformanceSettings.LowSpecMode;
                var animate = !lowSpec && IntroAnimationPolicy.IsEnabled
                              && settings.AnimationStyle != FullscreenAnimationStyle.Direct;
                BeginImageWall(seed.FrozenPool, animate);
                return;
            }

            if (_window?.IsVisible == true) BeginAdvanced();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知窗口：准备展示素材失败。");
        }
    }

    /// <summary>
    ///     播放一次结果展示，返回时动画已经落定（取消时保留当前画面并立即返回）。
    /// </summary>
    public async Task PlayAsync(
        FullscreenResultSnapshot snapshot,
        FullscreenAnimationStyle style,
        int durationMs,
        CancellationToken cancellationToken,
        Action? voiceCue = null)
    {
        if (snapshot is null || IsClosed)
            return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            await Dispatcher.UIThread.InvokeAsync(() => PlayAsync(snapshot, style, durationMs, cancellationToken, voiceCue));
            return;
        }

        CancellationTokenSource cts;
        lock (_gate)
        {
            _playCts?.Cancel();
            _playCts?.Dispose();
            cts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _lifetimeCts is { IsCancellationRequested: false } lifetime ? lifetime.Token : CancellationToken.None);
            _playCts = cts;
        }

        var cue = BindVoiceCue(voiceCue);
        try
        {
            if (cts.IsCancellationRequested)
                return;

            CancelCountdown();

            var settings = GetFullscreenSettings();
            _accentColor = ResolveAccent(settings);

            if (_revealed is not null || style != FullscreenAnimationStyle.Advanced || snapshot.Content == ResultContent.Image)
                StopAdvanced();

            if (snapshot.Content == ResultContent.Image)
            {
                var lowSpec = _configHandler.Data.General.PerformanceSettings.LowSpecMode;
                var animate = style != FullscreenAnimationStyle.Direct && !lowSpec && IntroAnimationPolicy.IsEnabled;
                if (_imageWall is null || _seed is null)
                {
                    ResetStage();
                    ApplyAppearance(settings);
                    BeginImageWall(snapshot.FrozenPool, animate);
                }
                _seed = null;
                UpdateHeader(snapshot.ScopeName ?? snapshot.CourseName, BuildKindLabel(snapshot.Kind),
                    BuildRemainingText(snapshot.Kind, snapshot.RemainingCount, snapshot.TotalCount, settings.ShowRemainingCount));
                await _imageWall!.RevealAsync(snapshot, animate, lowSpec, cts.Token);
                if (!cts.IsCancellationRequested) cue();
                return;
            }

            // 只有打字机需要模板的"前段/后段"；直接显示与网格都只看结果本身（用户反馈）。
            var lines = FullscreenTextAnimation.BuildLines(snapshot);
            var resultOnlyLines = FullscreenTextAnimation.BuildLines(snapshot, includeTemplate: false);
            var shownLines = style == FullscreenAnimationStyle.Typewriter ? lines : resultOnlyLines;
            _bodyFontSize = ComputeBodyFontSize(shownLines, settings);

            ResetStage();
            ApplyAppearance(settings);
            UpdateHeader(
                snapshot.ScopeName ?? snapshot.CourseName,
                BuildKindLabel(snapshot.Kind),
                BuildRemainingText(snapshot.Kind, snapshot.RemainingCount, snapshot.TotalCount, settings.ShowRemainingCount));

            switch (style)
            {
                case FullscreenAnimationStyle.Advanced:
                    var revealed = await RevealAdvancedAsync(snapshot, durationMs, cts.Token);
                    if (!cts.IsCancellationRequested)
                    {
                        if (!revealed)
                        {
                            StopAdvanced();
                            ShowStatic(resultOnlyLines, snapshot);
                        }
                        cue();
                    }
                    break;

                case FullscreenAnimationStyle.Grid:
                    if (snapshot.FrozenPool is { Count: > 1 })
                    {
                        var (width, height) = GetStageSize();
                        AnimationHost.IsVisible = true;
                        await FullscreenGridAnimation.PlayAsync(
                            AnimationHost,
                            snapshot.FrozenPool,
                            snapshot.Results,
                            width * 0.9,
                            height * 0.82,
                            _accentColor,
                            _bodyColor,
                            _lightBackground,
                            durationMs,
                            cue,
                            cts.Token);
                        if (cts.IsCancellationRequested)
                            return;

                        // 网格停在中奖卡片上就是最终画面，不再切回结果文案。
                        if (AnimationHost.Children.Count == 0)
                            ShowStatic(resultOnlyLines, snapshot);

                        // 幂等 cue：网格动画正常时已在定格帧播报，这里只兜底提前结束的情况。
                        cue();
                        break;
                    }

                    ShowStatic(resultOnlyLines, snapshot);
                    cue();
                    break;

                case FullscreenAnimationStyle.Typewriter:
                    // 打字机已按用户反馈移除逐字动画：直接呈现最终文案（含模板前/后段）。
                    ShowStatic(lines, snapshot);
                    cue();
                    break;

                case FullscreenAnimationStyle.Direct:
                default:
                    ShowStatic(resultOnlyLines, snapshot);
                    cue();
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            // 取消时保留当前画面。
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知窗口：播放结果动画失败，回落为静态结果。");
            StopAdvanced();
            if (snapshot.Content != ResultContent.Image) TryShowStaticSafe(snapshot);
            cue();
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_playCts, cts))
                    _playCts = null;
            }

            cts.Dispose();
        }
    }

    /// <summary>取消当前动画与倒计时，但保留窗口和当前画面。</summary>
    public void Cancel()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Cancel);
            return;
        }

        CancelPlayback();
        CancelCountdown();
        _imageWall?.StopRolling();
        StopAdvanced();
        HideCountdownChrome();
    }

    /// <summary>
    ///     动画落定后开始倒计时：右上角读秒 + 四边进度条随剩余时间收缩，归零时先回调再关窗。
    /// </summary>
    /// <param name="seconds">剩余秒数；0 或负数表示不自动关闭。</param>
    /// <param name="onElapsed">归零回调（可以为 null）。</param>
    public void StartCountdown(int seconds, Action? onElapsed = null)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => StartCountdown(seconds, onElapsed));
            return;
        }

        if (IsClosed)
            return;

        CancelCountdown();
        _ = UpdateAdvancedCountdownAsync(seconds);
        if (seconds <= 0)
        {
            HideCountdownChrome();
            return;
        }

        var totalMilliseconds = seconds * 1000.0;
        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            _countdownCts = cts;
        }

        CountdownBadge.IsVisible = true;
        SetEdgesVisible(true);
        UpdateCountdownVisual(totalMilliseconds, totalMilliseconds);
        _ = RunCountdownAsync(totalMilliseconds, onElapsed, cts.Token);
    }

    private async Task RunCountdownAsync(double totalMilliseconds, Action? onElapsed, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var remaining = totalMilliseconds - stopwatch.Elapsed.TotalMilliseconds;
                if (remaining <= 0)
                    break;

                UpdateCountdownVisual(remaining, totalMilliseconds);
                await Task.Delay(CountdownFrameMilliseconds, cancellationToken);
            }

            UpdateCountdownVisual(0, totalMilliseconds);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            onElapsed?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知窗口：倒计时归零回调失败。");
        }

        if (_window is not null) Dispatcher.UIThread.Post(_window.CloseSafely);
        else HideCountdownChrome();
    }

    private void UpdateCountdownVisual(double remainingMilliseconds, double totalMilliseconds)
    {
        var seconds = (int)Math.Ceiling(Math.Max(0, remainingMilliseconds) / 1000.0);
        CountdownText.Text = string.Format(
            CultureInfo.CurrentCulture,
            FullscreenResources.Fullscreen_RemainingCountdown,
            seconds);

        var progress = totalMilliseconds <= 0
            ? 1
            : Math.Clamp(remainingMilliseconds / totalMilliseconds, 0, 1);

        _topEdgeScale.ScaleX = progress;
        _bottomEdgeScale.ScaleX = progress;
        _leftEdgeScale.ScaleY = progress;
        _rightEdgeScale.ScaleY = progress;
    }

    private FullscreenNotificationSettings GetFullscreenSettings()
    {
        try
        {
            return _configHandler.Data.NotificationSettings.Fullscreen ?? new FullscreenNotificationSettings();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知窗口：读取全屏通知设置失败，使用默认值。");
            return new FullscreenNotificationSettings();
        }
    }

    /// <summary>
    ///     解析本次展示的强调色：跟随主题时直接取主题强调色；自定义时用设置值，空/坏值回落主题色。
    /// </summary>
    private static Color ResolveAccent(FullscreenNotificationSettings settings)
    {
        if (settings.UseThemeAccentColor)
            return ThemeAccentColor.Resolve();

        var configured = settings.AccentColor;
        if (!string.IsNullOrWhiteSpace(configured)
            && Color.TryParse(configured.Trim(), out var accent))
        {
            return accent;
        }

        return ThemeAccentColor.Resolve();
    }

    private void BeginImageWall(IReadOnlyList<FullscreenResultItem> pool, bool animate)
    {
        _imageWall = new FullscreenImageWall();
        // A pure-image result owns the whole canvas. Adding it above the chrome also keeps
        // kind labels, countdown text and close hints out of the image-only presentation.
        RootPanel.Children.Add(_imageWall);
        _imageWall.Begin(pool, animate);
    }

    private void ResetStage()
    {
        if (_imageWall is not null)
        {
            RootPanel.Children.Remove(_imageWall);
            _imageWall.Dispose();
        }
        _imageWall = null;
        AnimationHost.IsVisible = false;
        AnimationHost.Children.Clear();
        ResultHost.IsVisible = false;
        ResultHost.Children.Clear();
        DisposeAvatars();
    }

    private void DisposeAvatars()
    {
        foreach (var bitmap in _avatars) bitmap.Dispose();
        _avatars.Clear();
    }

    /// <summary>应用背景、遮罩、强调色、文字配色与四边进度条外观。任何资源缺失都静默回落。</summary>
    private void ApplyAppearance(FullscreenNotificationSettings settings)
    {
        // 文字/遮罩配色跟着「背景」的明暗走，而不是跟着应用主题走：用户选了浅色纯色底时，
        // 哪怕应用是深色主题也必须换成深色文字，否则整屏白字糊在浅底上。
        var appearance = settings.ResolveBackgroundAppearance();
        _backgroundUsesImage = appearance.UsesImage;
        _lightBackground = ResolveLightBackground(appearance);
        _bodyColor = _lightBackground ? LightThemeBodyColor : DarkThemeBodyColor;

        ApplyBackground(settings, appearance);
        ApplyThemePalette();

        // 图片使用单独的固定遮罩。
        OverlayBorder.Opacity = appearance.UsesImage ? ImageOverlayOpacity : 0.0;

        CountdownText.Foreground = new SolidColorBrush(_accentColor);

        // 强调色可能随主题或设置变化，每次都重建（只有四个画刷）。
        ApplyEdgeBrushes();
    }

    /// <summary>
    ///     跟随主题的文字与遮罩配色。
    /// </summary>
    /// <remarks>
    ///     浅色主题下必须把正文换成近黑、把黑色遮罩换成白色遮罩，
    ///     否则"浅底白字"整屏不可读——这是跟随主题后最容易翻车的一处。
    /// </remarks>
    private void ApplyThemePalette()
    {
        var light = _lightBackground;

        ScopeText.Foreground = CreateTextBrush(light, 0xCC);
        KindText.Foreground = CreateTextBrush(light, 0x99);
        RemainingText.Foreground = CreateTextBrush(light, 0xCC);
        CloseHintText.Foreground = CreateTextBrush(light, 0x66);

        CountdownBadge.Background = new SolidColorBrush(light
            ? Color.FromArgb(0x1F, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x66, 0x00, 0x00, 0x00));

        // 遮罩与暗角只服务自定义图片：浅色主题下的白色暗角会在上下边缘糊成两条发白的带子，
        // 主题/纯色/渐变底本来就是用户选的配色，任何压边都会让底色"不纯"，所以直接不显示。
        // 图片模式的压边永远是深色：白字压在亮照片上会糊成一片，深色遮罩才是可读的保证。
        OverlayBorder.Background = new SolidColorBrush(Colors.Black);
        VignetteBorder.Background = CreateVignetteBrush(
            Color.FromArgb(0xCC, 0x00, 0x00, 0x00),
            Color.FromArgb(0xDD, 0x00, 0x00, 0x00));
        VignetteBorder.IsVisible = _backgroundUsesImage;
    }

    private static SolidColorBrush CreateTextBrush(bool light, byte alpha)
        => light
            ? new SolidColorBrush(Color.FromArgb(alpha, 0x1A, 0x1D, 0x22))
            : new SolidColorBrush(Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF));

    private static LinearGradientBrush CreateVignetteBrush(Color topEdge, Color bottomEdge)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative)
        };
        brush.GradientStops.Add(new GradientStop(topEdge, 0));
        brush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.28));
        brush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.72));
        brush.GradientStops.Add(new GradientStop(bottomEdge, 1));
        return brush;
    }

    private void ApplyBackground(
        FullscreenNotificationSettings settings,
        FullscreenBackgroundAppearance appearance)
    {
        if (_backgroundBitmap is not null)
        {
            BackgroundImage.Source = null;
            _backgroundBitmap.Dispose();
            _backgroundBitmap = null;
        }

        BackgroundImage.IsVisible = false;
        BackgroundImage.Opacity = 0;

        switch (appearance.Mode)
        {
            case FullscreenBackgroundMode.Theme:
                FallbackBackground.Background = new SolidColorBrush(
                    ResolveThemeSurfaceColor(), Math.Clamp(settings.ThemeBackgroundOpacity, 0, 100) / 100.0);
                break;

            case FullscreenBackgroundMode.Solid:
                FallbackBackground.Background = new SolidColorBrush(
                    appearance.SolidColor ?? FullscreenNotificationSettings.DefaultBackgroundColor);
                break;

            case FullscreenBackgroundMode.Gradient:
                FallbackBackground.Background = BuildAngleGradient(
                    appearance.GradientStart ?? FullscreenNotificationSettings.DefaultBackgroundGradientStart,
                    appearance.GradientEnd ?? FullscreenNotificationSettings.DefaultBackgroundGradientEnd,
                    appearance.GradientAngle);
                break;

            default:
                // 图片下始终保留主题底色，图片缺失时也能正常显示。
                FallbackBackground.Background = new SolidColorBrush(ResolveThemeSurfaceColor());
                break;
        }

        if (!appearance.UsesImage)
            return;

        var path = ResolveBackgroundPath(settings.BackgroundImage);
        if (path is null)
            return;

        try
        {
            // 背景图缺失是合法配置状态（用户可能刚删掉文件），静默回落到主题渐变。
            if (!File.Exists(path))
                return;

            var bitmap = new Bitmap(path);
            _backgroundBitmap = bitmap;
            BackgroundImage.Source = bitmap;
            BackgroundImage.Opacity = settings.EffectiveBackgroundOpacity / 100.0;
            BackgroundImage.IsVisible = true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知窗口：加载背景图失败，回落到主题渐变。");
            BackgroundImage.Source = null;
            BackgroundImage.IsVisible = false;
            _backgroundBitmap?.Dispose();
            _backgroundBitmap = null;
        }
    }

    /// <summary>
    ///     背景是不是浅色：纯色看它的亮度、渐变看两端平均亮度、图片模式不可知就按主题走。
    /// </summary>
    /// <remarks>
    ///     这段时间最容易被忽略的一处：用户把纯色底设成浅灰后，若还按"深色主题"画白字，整屏就不可读。
    /// </remarks>
    private bool ResolveLightBackground(FullscreenBackgroundAppearance appearance)
    {
        static double Luminance(Color color) => (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;

        return appearance.Mode switch
        {
            FullscreenBackgroundMode.Solid when appearance.SolidColor is { } solid =>
                Luminance(solid) > 0.55,
            FullscreenBackgroundMode.Gradient when appearance.GradientStart is { } start
                                                    && appearance.GradientEnd is { } end =>
                (Luminance(start) + Luminance(end)) / 2 > 0.55,
            // 主题模式与图片模式：主题按实际铺上去的底色判断；图片内容不可预知，但上层永远压着
            // 一层深色遮罩（见 ApplyThemePalette），所以正文固定用浅色。
            FullscreenBackgroundMode.Image => false,
            _ => Luminance(ResolveThemeSurfaceColor()) > 0.55
        };
    }

    /// <summary>
    ///     按角度拼一个线性渐变：0° 从左往右、顺时针转。
    /// </summary>
    /// <remarks>
    ///     角度换算成相对坐标的两个端点，画出来的方向才跟用户在设置里看到的一致；
    ///     直接用 90° 当"从上到下"，在宽屏上斜角会明显偏。
    /// </remarks>
    private static LinearGradientBrush BuildAngleGradient(Color start, Color end, int angle)
    {
        var radians = angle * Math.PI / 180;
        var dx = Math.Cos(radians) / 2;
        var dy = Math.Sin(radians) / 2;

        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5 - dx, 0.5 - dy, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5 + dx, 0.5 + dy, RelativeUnit.Relative)
        };
        brush.GradientStops.Add(new GradientStop(start, 0));
        brush.GradientStops.Add(new GradientStop(end, 1));
        return brush;
    }

    /// <summary>
    ///     解析应用主题的纯色背景：优先取 FluentAvalonia 的主题底色资源，取不到就按明暗主题回默认值。
    /// </summary>
    /// <remarks>
    ///     必须只接受不透明纯色：主题资源里也有半透明/画刷型条目，透出来会让整屏和桌面混色，同样是"不纯"。
    /// </remarks>
    private Color ResolveThemeSurfaceColor() => NotificationBackgroundBrushes.ResolveThemeSurfaceColor(ActualThemeVariant);

    private string? ResolveBackgroundPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        try
        {
            var trimmed = value.Trim();
            if (Path.IsPathRooted(trimmed))
                return trimmed;

            // 兼容只存文件名的旧配置：设置页负责导入到 data/images/fullscreen。
            return Utils.GetPath("images", "fullscreen", trimmed);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知窗口：背景图路径无效。");
            return null;
        }
    }

    /// <summary>四边渐变进度条：强调色从一端渐隐到另一端。</summary>
    private void ApplyEdgeBrushes()
    {
        var accent = _accentColor;
        var soft = Color.FromArgb(0x26, accent.R, accent.G, accent.B);

        EdgeTop.Background = CreateEdgeBrush(accent, soft, horizontal: true);
        EdgeBottom.Background = CreateEdgeBrush(soft, accent, horizontal: true);
        EdgeLeft.Background = CreateEdgeBrush(accent, soft, horizontal: false);
        EdgeRight.Background = CreateEdgeBrush(soft, accent, horizontal: false);
    }

    private static LinearGradientBrush CreateEdgeBrush(Color start, Color end, bool horizontal)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = horizontal
                ? new RelativePoint(0, 0, RelativeUnit.Relative)
                : new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = horizontal
                ? new RelativePoint(1, 0, RelativeUnit.Relative)
                : new RelativePoint(0, 1, RelativeUnit.Relative)
        };
        brush.GradientStops.Add(new GradientStop(start, 0));
        brush.GradientStops.Add(new GradientStop(end, 1));
        return brush;
    }

    private void SetEdgesVisible(bool visible)
    {
        EdgeTop.IsVisible = visible;
        EdgeBottom.IsVisible = visible;
        EdgeLeft.IsVisible = visible;
        EdgeRight.IsVisible = visible;

        if (visible)
        {
            _topEdgeScale.ScaleX = 1;
            _bottomEdgeScale.ScaleX = 1;
            _leftEdgeScale.ScaleY = 1;
            _rightEdgeScale.ScaleY = 1;
        }
    }

    private void HideCountdownChrome()
    {
        CountdownBadge.IsVisible = false;
        SetEdgesVisible(false);
    }

    private void UpdateHeader(string? scope, string kindLabel, string remainingText)
    {
        KindText.IsVisible = true;
        ScopeText.Text = string.IsNullOrWhiteSpace(scope) ? string.Empty : scope;
        ScopeText.IsVisible = !string.IsNullOrWhiteSpace(scope);
        KindText.Text = kindLabel;
        RemainingText.Text = remainingText;
    }

    /// <summary>
    /// 左上角只写抽取类型（点名结果 / 闪抽结果 / 抽奖结果）。
    /// 总条数与抽中时刻都不在这里重复：左下角的"剩余 x · 共 y"已经有总数，多写一遍只会互相打架。
    /// </summary>
    private static string BuildKindLabel(NotificationSettingsType kind)
    {
        return kind switch
        {
            NotificationSettingsType.RollCall => FullscreenResources.Fullscreen_KindRollCall,
            NotificationSettingsType.Lottery => FullscreenResources.Fullscreen_KindLottery,
            _ => FullscreenResources.Fullscreen_KindQuickDraw
        };
    }

    private static string BuildRemainingText(
        NotificationSettingsType kind,
        int remainingCount,
        int totalCount,
        bool showRemainingCount)
    {
        if (!showRemainingCount)
            return string.Empty;

        var remaining = Math.Max(0, remainingCount);
        if (kind == NotificationSettingsType.Lottery)
        {
            return totalCount > 0
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    FullscreenResources.Fullscreen_RemainingPrizesWithTotal,
                    remaining,
                    totalCount)
                : string.Format(
                    CultureInfo.CurrentCulture,
                    FullscreenResources.Fullscreen_RemainingPrizes,
                    remaining);
        }

        return totalCount > 0
            ? string.Format(
                CultureInfo.CurrentCulture,
                FullscreenResources.Fullscreen_RemainingPeopleWithTotal,
                remaining,
                totalCount)
            : string.Format(
                CultureInfo.CurrentCulture,
                FullscreenResources.Fullscreen_RemainingPeople,
                remaining);
    }

    private void ShowStatic(
        IReadOnlyList<FullscreenResultLine> lines,
        FullscreenResultSnapshot? snapshot = null)
    {
        ResultHost.IsVisible = true;
        FullscreenTextAnimation.FillStatic(
            ResultHost,
            lines,
            _bodyFontSize,
            _bodyColor,
            _accentColor,
            snapshot is null ? null : BuildAvatarControls(snapshot),
            ResolveResultColumnWidth());
    }

    /// <summary>
    ///     每条结果的头像控件（用户 m03502：头像在名称左侧；m03587：整段文字连续排布，头像内联在名字前面）。
    ///     配了图片的成员显示照片，没配图片的成员显示姓名首字的圆形占位；未勾选头像时返回 null。
    /// </summary>
    private IReadOnlyList<Control?>? BuildAvatarControls(FullscreenResultSnapshot snapshot)
    {
        if (!snapshot.ShowResultAvatar || snapshot.Results.Count == 0)
            return null;

        var size = Math.Clamp(_bodyFontSize * 1.15, 48, 160);
        var controls = new List<Control?>(Math.Min(snapshot.Results.Count, MaxAvatars));
        for (var index = 0; index < snapshot.Results.Count && index < MaxAvatars; index++)
            controls.Add(CreateAvatar(snapshot.Results[index], size));

        return controls;
    }

    /// <summary>单条结果的圆形头像：有照片用照片，没照片用姓名首字。</summary>
    private Border CreateAvatar(FullscreenResultItem item, double size)
    {
        Bitmap? bitmap = null;
        try
        {
            if (item.ImagePath?.StartsWith("avares://SecRandom/Assets/ResultSamples/", StringComparison.Ordinal) == true)
            {
                using var stream = AssetLoader.Open(new Uri(item.ImagePath));
                bitmap = Bitmap.DecodeToWidth(stream, 320);
            }
            else if (DataPathReference.Resolve(item.ImagePath, Utils.DataRoot) is { } path && File.Exists(path))
                bitmap = new Bitmap(path);
        }
        catch (Exception) { /* 缺失或损坏的头像改用首字。 */ }

        var border = new Border
        {
            Width = size,
            Height = size,
            Margin = new Thickness(0, 0, size * 0.3, 0),
            CornerRadius = new CornerRadius(size / 2),
            BorderThickness = new Thickness(3),
            BorderBrush = new SolidColorBrush(_accentColor),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (bitmap is not null)
        {
            _avatars.Add(bitmap);
            border.Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill };
            return border;
        }

        border.Background = new SolidColorBrush(Color.FromArgb(
            _lightBackground ? (byte)0x1A : (byte)0x33,
            _accentColor.R,
            _accentColor.G,
            _accentColor.B));
        border.Child = new TextBlock
        {
            Text = TakeInitial(item.DisplayText),
            FontSize = size * 0.42,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(_accentColor),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center
        };
        return border;
    }

    /// <summary>取展示文本的首字（"01  张三" 这类带序号的文本要跳过序号）。</summary>
    private static string TakeInitial(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "?";

        var value = text;
        var separator = value.LastIndexOf("  ", StringComparison.Ordinal);
        if (separator >= 0 && separator + 2 < value.Length)
            value = value[(separator + 2)..];

        var enumerator = StringInfo.GetTextElementEnumerator(value.Trim());
        return enumerator.MoveNext() ? enumerator.GetTextElement() : "?";
    }

    /// <summary>播放异常时的兜底渲染：只显示结果本身，绝不抛异常。</summary>
    private void TryShowStaticSafe(FullscreenResultSnapshot snapshot)
    {
        try
        {
            AnimationHost.IsVisible = false;
            AnimationHost.Children.Clear();
            ShowStatic(FullscreenTextAnimation.BuildLines(snapshot, includeTemplate: false), snapshot);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知窗口：静态结果兜底渲染失败。");
        }
    }

    /// <summary>
    ///     结果正文的字号：设置里的"字体大小"是上限，多结果/长文本按可用空间向下收缩，
    ///     所以调大只会让画面更醒目，永远不会把结果撑出屏幕。
    /// </summary>
    private double ComputeBodyFontSize(
        IReadOnlyList<FullscreenResultLine>? lines,
        FullscreenNotificationSettings? settings = null)
    {
        var (width, height) = GetStageSize();
        var configured = settings?.EffectiveResultFontSize ?? FullscreenNotificationSettings.DefaultResultFontSize;
        if (lines is null || lines.Count == 0)
            return Math.Clamp(Math.Min(configured, height * 0.055), 28, FullscreenNotificationSettings.MaxResultFontSize);

        var maxUnits = lines.Max(line =>
            (line.Prefix?.Length ?? 0) + (line.Result?.Length ?? 0) + (line.Suffix?.Length ?? 0) + 2);
        var byWidth = width / (Math.Max(1, maxUnits) * 0.62);
        var byHeight = height / (Math.Max(1, lines.Count) * 2.4);
        var auto = Math.Clamp(Math.Min(byWidth, byHeight), 28, FullscreenNotificationSettings.MaxResultFontSize);
        return Math.Clamp(Math.Min(configured, auto), 28, FullscreenNotificationSettings.MaxResultFontSize);
    }

    private (double Width, double Height) GetStageSize()
    {
        // 直接显示可能在首次布局前执行，窗口已定位到目标屏，内嵌预览则已指定等比尺寸。
        static double Resolve(double configured, double actual, double fallback) =>
            double.IsFinite(configured) && configured > 1 ? configured :
            double.IsFinite(actual) && actual > 1 ? actual : fallback;
        return (Resolve(_window?.Width ?? Width, Bounds.Width, 1920),
            Resolve(_window?.Height ?? Height, Bounds.Height, 1080));
    }

    /// <summary>
    ///     结果文字的固定列宽：舞台宽度扣掉内容层左右内边距，再按比例夹到 [240, 舞台宽 94%]。
    /// </summary>
    /// <remarks>
    ///     打字机与直接显示共用同一个宽度，换行结果才会和动画结束时完全一致；
    ///     同时它让文本框尺寸在整段动画里恒定，父级不再每帧测量/居中（卡顿的主因）。
    ///     不再设绝对值上限：大屏本来就该用满宽度，写死 1600 等于强行给两侧加一条空白。
    /// </remarks>
    private double ResolveResultColumnWidth()
    {
        var (width, _) = GetStageSize();
        var available = width - ResultTextColumnHorizontalMargin;
        if (!double.IsFinite(available) || available <= 0)
            return ResultTextColumnFallbackWidth;

        var max = Math.Max(ResultTextColumnMinWidth, width * ResultTextColumnWidthRatio);
        return Math.Clamp(available, ResultTextColumnMinWidth, max);
    }

    /// <summary>把"说一次语音"包成幂等回调：动画器和窗口都可以触发，但只真的说一次。</summary>
    private Action BindVoiceCue(Action? voiceCue)
    {
        Interlocked.Exchange(ref _voiceCueInvoked, 0);
        return () =>
        {
            if (Interlocked.Exchange(ref _voiceCueInvoked, 1) != 0)
                return;

            try
            {
                voiceCue?.Invoke();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "全屏通知窗口：语音播报回调失败。");
            }
        };
    }

    private void CancelPlayback()
    {
        lock (_gate)
        {
            _playCts?.Cancel();
            _playCts?.Dispose();
            _playCts = null;
        }
    }

    private void CancelCountdown()
    {
        lock (_gate)
        {
            _countdownCts?.Cancel();
            _countdownCts?.Dispose();
            _countdownCts = null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_isClosed) return;
            _isClosed = true;
            _lifetimeCts?.Cancel();
        }

        try
        {
            StopAdvanced();
            _imageWall?.Dispose();
            _imageWall = null;
            DisposeAvatars();
            CancelPlayback();
            CancelCountdown();

            _backgroundBitmap?.Dispose();
            _backgroundBitmap = null;
            BackgroundImage.Source = null;

            _lifetimeCts?.Dispose();
            _lifetimeCts = null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知窗口：清理资源失败。");
        }
    }
}
