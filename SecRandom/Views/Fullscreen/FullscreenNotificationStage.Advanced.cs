using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Behaviors;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Platforms.Abstractions;
using SecRandom.Services.Notification;
using FullscreenResources = SecRandom.Langs.Fullscreen.Resources;

namespace SecRandom.Views.Fullscreen;

public partial class FullscreenNotificationStage : IFullscreenAnimationHost
{
    void IFullscreenAnimationHost.Attach(IFullscreenAnimationSurface surface) => RootPanel.Children.Add((Control)surface);
    void IFullscreenAnimationHost.Detach(IFullscreenAnimationSurface surface) => RootPanel.Children.Remove((Control)surface);

    private CancellationTokenSource? _advancedLifetime;
    private Task? _opening;
    private IFullscreenAnimationSession? _animation;
    private FullscreenResultSnapshot? _revealed;
    internal double PreviewScale { get; set; } = 1;

    // 窗口打开即准备画布，抽取和提交均不等待 WebView。
    internal void BeginAdvanced()
    {
        if (_opening is not null || _seed is not { } seed || seed.Content == ResultContent.Image ||
            GetFullscreenSettings().AnimationStyle != FullscreenAnimationStyle.Advanced ||
            !IntroAnimationPolicy.IsEnabled || _configHandler.Data.General.PerformanceSettings.LowSpecMode ||
            _lifetimeCts is null || IsClosed) return;
        var id = GetFullscreenSettings().AnimationThemeId;
        if (!FullscreenNotificationPresenter.HasSelectedTheme(id)) return;
        _advancedLifetime = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        _opening = OpenAdvancedAsync(seed, id, _advancedLifetime.Token);
    }

    private async Task OpenAdvancedAsync(FullscreenPresentationSeed seed, string id, CancellationToken lifetime)
    {
        try
        {
            if (IAppHost.TryGetService<IFullscreenAnimationRuntime>() is not { } runtime ||
                IAppHost.TryGetService<FullscreenThemeService>() is not { } themes) return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            var remaining = RemainingText.Text ?? "";
            var label = BuildKindLabel(seed.Kind);
            var scene = await Task.Run(() => themes.CreateScene(id, seed, label,
                FullscreenResources.Fullscreen_CloseHint, remaining), timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            void OnFrame(byte[] bytes)
            {
                if (!lifetime.IsCancellationRequested) PresentFrame(bytes);
            }
            if (_window is null)
            {
                var (width, height) = GetStageSize();
                scene = scene with { Preview = new FullscreenAnimationPreview((int)width, (int)height, OnFrame, PreviewScale) };
            }
            else if (seed.Content.HasFlag(ResultContent.Image))
                scene = scene with { CaptureFinalFrame = OnFrame };
            var parent = TopLevel.GetTopLevel(this)?.TryGetPlatformHandle() is { } handle
                ? new PlatformWindowHandle(handle.Handle, handle.HandleDescriptor) : default;
            var session = await runtime.OpenAsync(parent, scene, () => _window?.OnAnimationEscape(),
                () => _window?.OnAnimationPress(), () => { if (!lifetime.IsCancellationRequested) AdvancedFailed(); },
                timeout.Token, this);
            if (lifetime.IsCancellationRequested || IsClosed)
            {
                session.Dispose();
                return;
            }
            _animation = session;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { _logger.LogWarning(ex, "无法加载全屏动画，使用原生结果"); }
    }

    private async Task<bool> RevealAdvancedAsync(FullscreenResultSnapshot snapshot, int duration, CancellationToken token)
    {
        BeginAdvanced();
        _seed = null;
        var opening = _opening;
        if (opening is null) return false;
        try
        {
            await opening.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (_animation is not { } session || snapshot.Results.Count == 0) return false;
            var results = FullscreenThemeService.DisplayTexts(snapshot.Results);
            if (results.Any(string.IsNullOrWhiteSpace)) return false;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(duration + 1500));
            await session.RevealAsync(results, duration, RemainingText.Text ?? "", timeout.Token);
            token.ThrowIfCancellationRequested();
            if (_animation != session) return false;
            if (ThemeFrame.Source is not null)
            {
                // 预览和带头像的结果在客户端保留最后一帧，立即释放 WebView 和 Worker。
                if (snapshot.ShowResultAvatar) ShowThemeAvatars(snapshot);
                return true;
            }
            if (_window is null || snapshot.ShowResultAvatar) return false;
            // 画布停在主题的最后一帧，关闭手势和计时仍由全屏窗口管理。
            _revealed = snapshot;
            return true;
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "全屏动画播放失败，直接显示已提交结果");
            return false;
        }
        finally
        {
            if (_opening == opening && _revealed is null)
                ReleaseSession();
        }
    }

    private void PresentFrame(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var bitmap = new Bitmap(stream);
        var previous = ThemeFrame.Source as Bitmap;
        ThemeFrame.Source = bitmap;
        previous?.Dispose();
        if (ThemeFrame.IsVisible) return;
        ThemeFrame.IsVisible = true;
        KindText.IsVisible = ScopeText.IsVisible = false;
        RemainingText.Foreground = CloseHintText.Foreground = CountdownText.Foreground = Brushes.White;
        CountdownBadge.Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0));
    }

    private void ShowThemeAvatars(FullscreenResultSnapshot snapshot)
    {
        var (width, height) = GetStageSize();
        var count = Math.Min(snapshot.Results.Count, MaxAvatars);
        var size = Math.Min(height * .09, width * .58 / count - ThemeAvatars.Spacing);
        ThemeAvatars.Margin = new Thickness(0, height * .025, 0, 0);
        foreach (var item in snapshot.Results.Take(count))
        {
            var avatar = CreateAvatar(item, Math.Max(1, size));
            avatar.Margin = default;
            ThemeAvatars.Children.Add(avatar);
        }
        ThemeAvatars.IsVisible = true;
    }

    internal void ResizeAdvanced()
    {
        try { _animation?.Resize(); }
        catch (Exception) { AdvancedFailed(); }
    }

    private async Task UpdateAdvancedCountdownAsync(int seconds, NotificationCountdownStyle style)
    {
        if (_animation is not { } session || _revealed is null) return;
        // 画布只负责提示，关窗始终由舞台的计时器负责。
        var format = style == NotificationCountdownStyle.Text ? FullscreenResources.Fullscreen_RemainingCountdown : string.Empty;
        try { await session.SetCountdownAsync(style == NotificationCountdownStyle.Hidden ? 0 : seconds, format); }
        catch (Exception) { if (_animation == session) AdvancedFailed(); }
    }

    private void AdvancedFailed()
    {
        var snapshot = _revealed;
        StopAdvanced();
        if (snapshot is not null && !IsClosed) TryShowStaticSafe(snapshot);
    }

    internal void StopAdvanced()
    {
        _revealed = null;
        ReleaseSession();
        ThemeAvatars.Children.Clear();
        if (ThemeFrame.IsVisible && !IsClosed)
        {
            // 已收到预览帧后仍可能播放失败。恢复原生标题及背景对应的文字颜色。
            KindText.IsVisible = true;
            ScopeText.IsVisible = !string.IsNullOrWhiteSpace(ScopeText.Text);
            ApplyThemePalette();
            CountdownText.Foreground = new SolidColorBrush(_accentColor);
        }
        ThemeAvatars.IsVisible = ThemeFrame.IsVisible = false;
        (ThemeFrame.Source as Bitmap)?.Dispose();
        ThemeFrame.Source = null;
    }

    private void ReleaseSession()
    {
        _advancedLifetime?.Cancel();
        _advancedLifetime?.Dispose();
        _advancedLifetime = null;
        _opening = null;
        _animation?.Dispose();
        _animation = null;
    }
}
