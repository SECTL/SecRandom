using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Services.Config;
using SecRandom.Helpers;
using SecRandom.Platforms.Abstractions;
using SecRandom.Services.Notification;
using SecRandom.Views.Fullscreen;
using FullscreenResources = SecRandom.Langs.Fullscreen.Resources;

namespace SecRandom.Views;

/// <summary>
///     全屏结果通知窗口：直接继承 <see cref="Window" />，不走 MVE/ViewEngine 宿主。
/// </summary>
/// <remarks>
///     <para>
///         这是一个"纯展示"窗口：所有内容都由 <c>FullscreenNotificationPresenter</c> 通过
///         <see cref="BeginIdle" /> / <see cref="PlayAsync" /> / <see cref="StartCountdown" /> 驱动，
///         窗口不查询候选池、不回读任何 ViewModel。
///     </para>
///     <para>
///         关闭手势只有三种：ESC、500ms 内三连击、倒计时归零；一律只 <see cref="Window.Close" />，
///         绝不在窗口内调用 <c>Shutdown</c>。安全验证弹窗会挂在 OverlayLayer 上，因此弹窗存在时
///         ESC 让位给弹窗，避免把正在验证的 root window 关掉（方案 R1）。
///     </para>
///     <para>
///         根 <c>RootBorder.Opacity</c> 只用于进场淡入，设置里的不透明度只作用于各自的背景层。
///     </para>
/// </remarks>
public partial class FullscreenNotificationWindow : Window
{
    private const int ClickSequenceWindowMilliseconds = 500;
    private const int TopmostReassertDelayMilliseconds = 160;
    private readonly MainConfigHandler _configHandler;
    private readonly NotificationSettingsType _kind;
    private readonly ILogger _logger;
    private bool _applyingGeometry;
    private int _clickCount;
    private long _firstClickTimestamp;
    private readonly FullscreenNotificationStage _stage;

    public FullscreenNotificationWindow(MainConfigHandler configHandler, NotificationSettingsType kind)
    {
        _configHandler = configHandler;
        _kind = kind;
        _logger = IAppHost.TryGetService<ILogger<FullscreenNotificationWindow>>()
                  ?? NullLogger<FullscreenNotificationWindow>.Instance;

        InitializeComponent();

        // 透明无边框全屏的窗口属性必须在构造期设置（FloatingWindow 先例）。
        WindowDecorations = WindowDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.Manual;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        // 降级渲染质量的插值设置（低配机减少整屏位图开销）。
        UiRenderQuality.Apply(this);

        Title = FullscreenResources.Fullscreen_Title;
        _stage = new FullscreenNotificationStage(configHandler, this);
        Content = _stage;
        NameScope.SetNameScope(this, NameScope.GetNameScope(_stage));
        Opened += OnWindowOpened;
        Closing += (_, _) => _stage.StopAdvanced();
        ScalingChanged += OnScalingChanged;
        Closed += (_, _) => _stage.Dispose();
        KeyDown += OnWindowKeyDown;
        _stage.PointerPressed += OnRootPointerPressed;
    }

    public bool IsClosed => _stage.IsClosed;
    public void BeginIdle(FullscreenPresentationSeed seed) => _stage.BeginIdle(seed);
    public Task PlayAsync(FullscreenResultSnapshot snapshot, FullscreenAnimationStyle style, int durationMs,
        CancellationToken cancellationToken, Action? voiceCue = null) =>
        _stage.PlayAsync(snapshot, style, durationMs, cancellationToken, voiceCue);
    public void Cancel() => _stage.Cancel();
    public void StartCountdown(int seconds, Action? onElapsed = null) => _stage.StartCountdown(seconds, onElapsed);

    internal void OnAnimationEscape()
    {
        if (!HasOverlayDialog()) CloseSafely();
    }

    internal void OnAnimationPress()
    {
        if (!HasOverlayDialog()) RegisterClick();
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        try
        {
            // 部分桌面环境在窗口首次显示时会丢掉构造期设置的置顶标志，显示后再断言一次。
            Topmost = true;
            PositionOnTargetScreen();
            _stage.BeginAdvanced();
            Dispatcher.UIThread.Post(() =>
            {
                PositionOnTargetScreen();
                _stage.ShowStage();
                ReassertTopmost();
            }, DispatcherPriority.Render);

            // 再补一次：某些后端要等窗口真正落到目标屏、尺寸生效后置顶才会稳定生效。
            DispatcherTimer.RunOnce(() =>
            {
                try
                {
                    PositionOnTargetScreen();
                    ReassertTopmost();
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "全屏通知窗口：延迟断言置顶失败。");
                }
            }, TimeSpan.FromMilliseconds(TopmostReassertDelayMilliseconds));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知窗口：定位到目标显示器失败。");
        }
    }

    private void OnScalingChanged(object? sender, EventArgs e)
    {
        try
        {
            Dispatcher.UIThread.Post(() =>
            {
                PositionOnTargetScreen();
                _stage.ResizeAdvanced();
            }, DispatcherPriority.Render);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知窗口：显示器缩放变化处理失败。");
        }
    }

    /// <summary>按目标显示器铺满整屏（含任务栏区域）。</summary>
    /// <remarks>
    ///     几何始终是 <c>Normal</c> + 显式整屏 bounds（任务栏区域也在内），并额外向平台请求原生置顶。
    ///     不再依赖 <see cref="WindowState.FullScreen" />：真全屏会让窗口进入独占显示状态、尺寸不再受
    ///     这里的几何控制，在部分后端还会闪黑，反而不如"整屏 + 置顶"稳定。
    /// </remarks>
    private void PositionOnTargetScreen()
    {
        if (IsClosed || _applyingGeometry)
            return;

        _applyingGeometry = true;
        try
        {
            // Linux/Wayland 不允许程序化定位，退化为最大化。
            if (!App.SupportsProgrammaticWindowPositioning)
            {
                WindowState = WindowState.Maximized;
                RequestNativeTopmost();
                return;
            }

            var target = GetTargetScreen(this, _configHandler, _kind);
            if (target is null)
                return;

            var bounds = target.Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0)
                return;

            var scale = GetRenderScale(this, target);

            WindowState = WindowState.Normal;
            Width = bounds.Width / scale;
            Height = bounds.Height / scale;
            Position = bounds.Position;
            Topmost = true;

            // 双保险：几何只负责"盖住任务栏所在的像素"，置顶则保证任务栏这个置顶窗口不压在画面之上。
            RequestNativeTopmost();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知窗口：计算整屏几何失败。");
        }
        finally
        {
            _applyingGeometry = false;
        }
    }

    /// <summary>
    ///     向平台窗口服务请求原生置顶（Windows 走 <c>HWND_TOPMOST</c> 的 <c>SetWindowPos</c>）。
    /// </summary>
    /// <remarks>
    ///     Avalonia 的 <see cref="Window.Topmost" /> 只写窗口管理器标志；Windows 任务栏自身也是置顶窗口，
    ///     必须再把它提到置顶组最前面才能真的盖住。平台不支持时静默忽略，绝不影响展示。
    /// </remarks>
    private void RequestNativeTopmost()
    {
        try
        {
            if (IsClosed || !IsVisible)
                return;

            var handle = TryGetPlatformHandle();
            if (handle is null || handle.Handle == nint.Zero)
                return;

            var service = IAppHost.TryGetService<IWindowFeatureService>();
            if (service is null)
                return;

            service.Apply(
                new PlatformWindowHandle(handle.Handle, handle.HandleDescriptor),
                new WindowFeatureRequest(WindowFeatures.Topmost, true));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "全屏通知窗口：请求原生置顶失败，继续使用 Avalonia 置顶。");
        }
    }

    /// <summary>
    ///     重新断言一次置顶（置顶标志置反再置回 + 原生置顶 + 激活），并避开安全验证弹窗。
    /// </summary>
    private void ReassertTopmost()
    {
        if (IsClosed || !IsVisible)
            return;

        try
        {
            Topmost = false;
            Topmost = true;
            RequestNativeTopmost();

            // 有安全验证弹窗时不能激活自己：会把正在验证的对话框挤到后面（方案 R1）。
            if (!HasOverlayDialog())
                Activate();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "全屏通知窗口：重新断言置顶失败。");
        }
    }

    internal static double GetRenderScale(TopLevel top, Screen screen)
    {
        try
        {
            var scaling = screen.Scaling;
            if (double.IsFinite(scaling) && scaling > 0)
                return scaling;
        }
        catch
        {
            // 部分后端在窗口尚未落到该屏时读不到缩放，退回窗口缩放。
        }

        try
        {
            var scaling = top.RenderScaling;
            if (double.IsFinite(scaling) && scaling > 0)
                return scaling;
        }
        catch
        {
            // 同上。
        }

        return 1;
    }

    internal static Screen? GetTargetScreen(TopLevel top, MainConfigHandler config, NotificationSettingsType kind)
    {
        try
        {
            var screens = top.Screens;
            if (screens?.All is not { Count: > 0 } all) return null;
            var identifier = config.Data.GetOverrideNotificationSettings(kind,
                OverridableNotificationSettingsType.NotificationWindow).EnabledMonitor;
            if (!string.IsNullOrWhiteSpace(identifier))
            {
                var target = all.FirstOrDefault(screen =>
                    NotificationMonitorIdentifier.Matches(screen.DisplayName, screen.Bounds, identifier));
                if (target is not null) return target;
            }
            return screens.Primary ?? all[0];
        }
        catch (Exception ex)
        {
            IAppHost.TryGetService<ILogger<FullscreenNotificationWindow>>()?.LogDebug(ex, "无法获取全屏通知显示器");
            return null;
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        // 安全验证弹窗挂在 OverlayLayer 上时，ESC 属于弹窗，不能关掉它的 root window。
        if (HasOverlayDialog())
            return;

        e.Handled = true;
        CloseSafely();
    }

    private bool HasOverlayDialog()
    {
        try
        {
            var overlay = OverlayLayer.GetOverlayLayer(this);
            return overlay is not null && overlay.Children.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    private void OnRootPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        try
        {
            var point = e.GetCurrentPoint(this);
            if (point.Properties.IsRightButtonPressed)
                return;

            RegisterClick();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知窗口：处理关闭手势失败。");
        }
    }

    /// <summary>500ms 内三连击关闭（QuickDrawPage 先例）。</summary>
    private void RegisterClick()
    {
        var now = Stopwatch.GetTimestamp();
        var elapsedMilliseconds = _clickCount == 0
            ? double.MaxValue
            : (now - _firstClickTimestamp) * 1000.0 / Stopwatch.Frequency;

        if (_clickCount == 0 || elapsedMilliseconds > ClickSequenceWindowMilliseconds)
        {
            _clickCount = 1;
            _firstClickTimestamp = now;
            return;
        }

        _clickCount++;
        if (_clickCount < 3)
            return;

        _clickCount = 0;
        CloseSafely();
    }

    internal void CloseSafely()
    {
        try
        {
            if (IsClosed)
                return;

            Close();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知窗口：关闭失败。");
        }
    }
}
