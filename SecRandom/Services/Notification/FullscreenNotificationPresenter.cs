using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Behaviors;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Services.Ipc;
using SecRandom.Services.Voice;
using SecRandom.Views;

namespace SecRandom.Services.Notification;

/// <summary>
///     全屏结果通知的会话与生命周期管理：开窗、播动画、倒计时、语音、关闭。
/// </summary>
/// <remarks>
///     <para>
///         调用方（<see cref="NotificationService" />）可以在任意线程调用 <see cref="Begin" /> /
///         <see cref="Complete" /> / <see cref="Cancel" />，本类内部切到 UI 线程；开窗失败只会记日志
///         并静默返回，绝不影响抽取流程。
///     </para>
///     <para>
///         同一会话每个目标屏幕一个窗口，任一窗口关闭时整组关闭。每次 <see cref="Begin" /> 先取消旧会话。窗口只在用户关闭、三连击、
///         ESC 或倒计时归零时关闭，<see cref="Complete" /> 播完动画后不会主动关窗。
///     </para>
///     <para>
///         动画时长按通道压缩：闪抽（QuickDraw）要尽快回到抽取，所以网格动画更短；点名与抽奖用完整
///         2500ms。打字机已按用户反馈移除逐字动画，时长为 0。<see cref="IntroAnimationPolicy.IsEnabled" /> 关闭或低配模式下强制 Direct，且该判定在开窗前
///         完成，避免出现"已开窗才决定不做动画"的空窗。
///     </para>
/// </remarks>
public sealed class FullscreenNotificationPresenter
{
    private const int FullDurationMilliseconds = 2500;
    private const int QuickGridMilliseconds = 1200;

    private readonly MainConfigHandler _configHandler;
    private readonly ILogger<FullscreenNotificationPresenter> _logger;
    private readonly List<FullscreenNotificationWindow> _windows = [];
    private CancellationTokenSource? _sessionCts;
    private NotificationSettingsType _kind;
    private volatile bool _hasActiveSession;

    /// <summary>
    ///     取消会话或提前关窗后，迟到的结果不能重新弹窗。
    /// </summary>
    private bool _sessionAbandoned;

    public FullscreenNotificationPresenter(
        MainConfigHandler config,
        ILogger<FullscreenNotificationPresenter> logger)
    {
        _configHandler = config;
        _logger = logger;
    }

    /// <summary>是否有全屏结果会话，包括等待提交、尚未开窗的会话。</summary>
    public bool HasActiveSession => _hasActiveSession;

    /// <summary>
    ///     开始全屏展示会话。仅图片墙和已选的高级动画需要在提交前开窗。
    /// </summary>
    public void Begin(NotificationSettingsType kind, FullscreenPresentationSeed seed)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Begin(kind, seed));
            return;
        }

        BeginCore(kind, seed);
    }

    /// <summary>
    ///     用提交后的快照渲染结果并播放动画；动画落定后开始自动关闭倒计时。可在任意线程调用。
    /// </summary>
    /// <param name="kind">抽取类型。</param>
    /// <param name="snapshot">提交后的结果快照。</param>
    /// <param name="autoCloseSecondsOverride">
    ///     仅供预览使用：覆盖倒计时秒数。正式链路传 <c>null</c>，倒计时取自通知渠道的"通知显示时长"，
    ///     全屏渠道不再拥有自己的时长设置。
    /// </param>
    public void Complete(
        NotificationSettingsType kind,
        FullscreenResultSnapshot snapshot,
        int? autoCloseSecondsOverride = null,
        bool animate = true)
    {
        if (snapshot is null)
            return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Complete(kind, snapshot, autoCloseSecondsOverride, animate));
            return;
        }

        try
        {
            if (_hasActiveSession && _kind != kind)
            {
                _logger.LogDebug("全屏通知：忽略 {Kind} 的结果，当前会话属于 {ActiveKind}。", kind, _kind);
                return;
            }

            if (_windows.Count == 0 && _sessionAbandoned)
            {
                _logger.LogDebug("全屏通知：{Kind} 会话已结束，忽略迟到的结果。", kind);
                return;
            }

            var cts = _sessionCts ??= new CancellationTokenSource();
            if (cts.IsCancellationRequested)
                return;

            _ = CompleteCoreAsync(kind, snapshot, autoCloseSecondsOverride, animate, cts.Token);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知：提交结果失败。");
        }
    }

    /// <summary>取消当前会话并关窗；没有会话时是 no-op。可在任意线程调用。</summary>
    public void Cancel(NotificationSettingsType kind)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Cancel(kind));
            return;
        }

        if (!_hasActiveSession || _kind != kind)
            return;

        try
        {
            _sessionAbandoned = true;
            ResetSession();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知：取消会话失败。");
        }
    }

    private void BeginCore(NotificationSettingsType kind, FullscreenPresentationSeed seed)
    {
        try
        {
            ResetSession();
            _sessionAbandoned = false;

            _kind = kind;
            _sessionCts = new CancellationTokenSource();
            _hasActiveSession = true;

            // 直接显示、完整文案和网格都要用提交后的结果，提前开窗只会遮住主界面。
            var settings = GetFullscreenSettings();
            if (seed.Content == ResultContent.Image ||
                (ResolveStyle(settings) == FullscreenAnimationStyle.Advanced && HasSelectedTheme(settings.AnimationThemeId)))
                OpenWindows(kind, seed);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知：打开全屏结果窗口失败。");
            ResetSession();
        }
    }

    private async Task CompleteCoreAsync(
        NotificationSettingsType kind,
        FullscreenResultSnapshot snapshot,
        int? autoCloseSecondsOverride,
        bool animate,
        CancellationToken cancellationToken)
    {
        try
        {
            var settings = GetFullscreenSettings();
            var style = animate ? ResolveStyle(settings) : FullscreenAnimationStyle.Direct;
            if (_windows.Count == 0)
            {
                if (_sessionAbandoned) return;
                // 调用方也可以直接提交快照。仅高级动画需要额外初始化主题候选池。
                var seed = style == FullscreenAnimationStyle.Advanced && snapshot.Content != ResultContent.Image &&
                           HasSelectedTheme(settings.AnimationThemeId)
                    ? new FullscreenPresentationSeed(kind, snapshot.FrozenPool, snapshot.TotalCount,
                        snapshot.RemainingCount, snapshot.ScopeName) { Content = snapshot.Content }
                    : null;
                OpenWindows(kind, seed);
            }

            if (cancellationToken.IsCancellationRequested) return;
            var windows = _windows.ToArray();
            var duration = ResolveDuration(style, kind);
            var voiceCue = BuildVoiceCue(settings, snapshot);
            // 每屏播放同一份已提交的快照。只让第一扇窗触发语音，所有屏幕就绪后一起倒计时。
            await Task.WhenAll(windows.Select((window, index) => window.PlayAsync(snapshot, style, duration,
                cancellationToken, index == 0 ? voiceCue : null)));

            if (cancellationToken.IsCancellationRequested) return;
            var seconds = autoCloseSecondsOverride ?? ResolveChannelDisplaySeconds(kind);
            foreach (var window in windows) window.StartCountdown(seconds);
        }
        catch (OperationCanceledException)
        {
            // 会话被取消（用户关闭/ESC/新一次抽取）：画面保持现状。
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知：播放结果失败。");
        }
    }

    private void OpenWindows(NotificationSettingsType kind, FullscreenPresentationSeed? seed)
    {
        try
        {
            _kind = kind;
            _hasActiveSession = true;
            var first = new FullscreenNotificationWindow(_configHandler, kind);
            _windows.Add(first);
            var monitors = FullscreenNotificationWindow.GetTargetScreens(first, _configHandler, kind);
            for (var index = 0; index < monitors.Length; index++)
            {
                var window = index == 0 ? first : new FullscreenNotificationWindow(_configHandler, kind);
                if (index != 0) _windows.Add(window);
                window.TargetMonitor = monitors[index];
                NotificationVisibility.Track(window);
                window.Closed += OnWindowClosed;
                if (seed is not null) window.BeginIdle(seed);
                window.Show();
                if (!_windows.Contains(window)) return;
            }
        }
        catch
        {
            ResetSession();
            throw;
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not FullscreenNotificationWindow window || !_windows.Remove(window)) return;
        window.Closed -= OnWindowClosed;
        _sessionAbandoned = true;
        ResetSession();
    }

    private void ResetSession()
    {
        var windows = _windows.ToArray();
        _windows.Clear();
        _hasActiveSession = false;
        var cts = _sessionCts;
        _sessionCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); }
            catch (Exception ex) { _logger.LogDebug(ex, "全屏通知：取消会话失败。"); }
            cts.Dispose();
        }

        foreach (var window in windows)
        {
            window.Closed -= OnWindowClosed;
            try
            {
                window.Cancel();
                if (!window.IsClosed) window.Close();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "全屏通知：关闭全屏结果窗口失败。");
            }
        }
    }

    private FullscreenNotificationSettings GetFullscreenSettings()
    {
        try
        {
            return _configHandler.Data.NotificationSettings.Fullscreen
                   ?? new FullscreenNotificationSettings();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知：读取全屏通知设置失败，使用默认值。");
            return new FullscreenNotificationSettings();
        }
    }

    /// <summary>
    ///     倒计时秒数取自通知渠道自己的"通知显示时长"（<see cref="NotificationChannelSettings.DisplayDuration" />），
    ///     和浮窗用的是同一个值；全屏渠道刻意不再拥有独立时长设置，避免两处时长互相打架。
    /// </summary>
    private int ResolveChannelDisplaySeconds(NotificationSettingsType kind)
    {
        try
        {
            var channel = _configHandler.Data.GetOverrideNotificationSettings(
                kind,
                OverridableNotificationSettingsType.Service);
            return Math.Clamp(channel.DisplayDuration, 0, 60);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "全屏通知：读取通知显示时长失败，回落 3 秒。");
            return 3;
        }
    }

    /// <summary>低配模式或全局关闭入场动画时强制 Direct（必须在开窗/播放前判定）。</summary>
    internal static FullscreenAnimationStyle ResolveStyle(FullscreenNotificationSettings settings)
    {
        if (!IntroAnimationPolicy.IsEnabled || IsLowSpecMode())
            return FullscreenAnimationStyle.Direct;

        return settings.AnimationStyle;
    }

    internal static bool HasSelectedTheme(string? id) =>
        !string.IsNullOrWhiteSpace(id) && !id.StartsWith("secrandom.", StringComparison.Ordinal);

    internal static int ResolveDuration(FullscreenAnimationStyle style, NotificationSettingsType kind)
    {
        var quick = kind == NotificationSettingsType.QuickDraw;
        return style switch
        {
            FullscreenAnimationStyle.Direct => 0,
            FullscreenAnimationStyle.Typewriter => 0,
            FullscreenAnimationStyle.Grid or FullscreenAnimationStyle.Advanced =>
                quick ? QuickGridMilliseconds : FullDurationMilliseconds,
            _ => 0
        };
    }

    /// <summary>
    ///     语音播报回调：交给窗口与动画器在各自的时间点触发，窗口侧保证只真的调用一次。
    ///     <see cref="VoiceAnnouncementService" /> 惰性解析，移动端 DI 缺失时静默跳过。
    /// </summary>
    private Action? BuildVoiceCue(FullscreenNotificationSettings settings, FullscreenResultSnapshot snapshot)
    {
        if (!settings.ShowVoiceAnnouncement)
            return null;

        var text = snapshot.VoiceText;
        if (string.IsNullOrWhiteSpace(text))
            return null;

        return () =>
        {
            try
            {
                var service = IAppHost.TryGetService<VoiceAnnouncementService>();
                if (service is null)
                    return;

                _ = service.SpeakAsync(text, waitForCompletion: false, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "全屏通知：语音播报失败。");
            }
        };
    }

    private static bool IsLowSpecMode()
    {
        try
        {
            return IAppHost.TryGetService<MainConfigHandler>()?.Data.General.PerformanceSettings.LowSpecMode == true;
        }
        catch
        {
            return false;
        }
    }
}
