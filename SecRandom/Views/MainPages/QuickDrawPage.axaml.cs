using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Behaviors;
using SecRandom.Core.Abstraction.Services.Presentation;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Helpers;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Presentation;
using SecRandom.Helpers;
using SecRandom.Shared;
using SecRandom.ViewModels.MainPages;
using CommonResources = SecRandom.Langs.Common.Resources;

namespace SecRandom.Views.MainPages;

public partial class QuickDrawPage : UserControl
{
    private bool _isUnloaded;
    private readonly INotifyPropertyChanged _floatingSettings;
    private readonly INotifyPropertyChanged _notificationSettings;
    private readonly INotifyPropertyChanged _performanceSettings;
    private int _autoCloseRevision;
    private CancellationTokenSource? _autoCloseCts;
    private readonly ItemsControl? _resultPresenter;
    private CancellationTokenSource? _clickSequenceCts;
    private int _clickCount;
    private int _remainingAutoCloseSeconds;
    private Bitmap? _notificationBackgroundBitmap;
    private string? _loadedBackgroundImage;
    private Window? _notificationWindow;

    /// <summary>本次自动关闭是否走四周描边；描边创建失败时回退到原有的文字倒计时。</summary>
    private bool _usesEdgeCountdown;

    public QuickDrawPage()
    {
        ViewModel = IAppHost.GetService<QuickDrawPageViewModel>();
        DataContext = ViewModel;
        InitializeComponent();
        DrawBlockedNoticePopup.PlacementTarget = RootBorder;
        _resultPresenter = this.FindControl<ItemsControl>("ResultPresenter");
        ViewModel.PropertyChanged += ViewModel_OnPropertyChanged;
        _floatingSettings = ViewModel.Config.EffectiveFloatingWindowSettings;
        _notificationSettings = ViewModel.Config.NotificationSettings.Default;
        _performanceSettings = ViewModel.Config.General.PerformanceSettings;
        _floatingSettings.PropertyChanged += FloatingWindowSettings_OnPropertyChanged;
        _notificationSettings.PropertyChanged += NotificationSettings_OnPropertyChanged;
        _performanceSettings.PropertyChanged += NotificationSettings_OnPropertyChanged;
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        ApplyNotificationTheme(ViewModel.NotificationTheme);
        Loaded += OnLoaded;
        Unloaded += (_, _) => ReleaseWindowResources();
    }

    public QuickDrawPageViewModel ViewModel { get; }

    /// <summary>
    /// 结果区完成一次排版（预览/揭晓/通知）后触发，宿主窗口据此按最新尺寸重新居中。
    /// 事件本身不含尺寸：窗口尺寸由宿主读取，避免页面耦合窗口实现。
    /// </summary>
    public event EventHandler? ResultLayoutChanged;

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window window
            || ReferenceEquals(_notificationWindow, window))
            return;

        _notificationWindow = window;
        ApplyNotificationTheme(ViewModel.NotificationTheme);
    }

    public void StartDraw()
    {
        if (ViewModel.StartDrawCommand.CanExecute(null))
            ViewModel.StartDrawCommand.Execute(null);
    }

    // 预览可能在首帧 Loaded 前就被取消，此时不会收到 Unloaded。
    internal void ReleaseWindowResources()
    {
        if (_isUnloaded)
            return;
        _isUnloaded = true;
        Loaded -= OnLoaded;
        CancelAutoClose();
        CancelClickSequence();
        ViewModel.PropertyChanged -= ViewModel_OnPropertyChanged;
        _floatingSettings.PropertyChanged -= FloatingWindowSettings_OnPropertyChanged;
        _notificationSettings.PropertyChanged -= NotificationSettings_OnPropertyChanged;
        _performanceSettings.PropertyChanged -= NotificationSettings_OnPropertyChanged;
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        _notificationWindow = null;
        NotificationBackgroundBorder.Background = null;
        _notificationBackgroundBitmap?.Dispose();
        _notificationBackgroundBitmap = null;
    }

    private void FloatingWindowSettings_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FloatingWindowSettingsConfig.FloatingWindowOpacity) && ViewModel.NotificationOpacity is null)
            ApplyNotificationTheme(ViewModel.NotificationTheme);
    }

    private void UpdateFloatingWindowOpacity()
    {
        var opacity = System.Math.Clamp(
            ViewModel.NotificationOpacity ?? ViewModel.Config.EffectiveFloatingWindowSettings.FloatingWindowOpacity,
            20,
            100) / 100.0;
        RootBorder.Opacity = opacity;
        NotificationBackgroundBorder.Opacity = opacity * Math.Clamp(
            ViewModel.Config.NotificationSettings.Default.BackgroundOpacity, 0, 100) / 100.0;
    }

    private void NotificationSettings_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NotificationChannelSettings.Transparency) && ViewModel.NotificationOpacity is not null)
        {
            ViewModel.NotificationOpacity = Math.Clamp(ViewModel.Config.NotificationSettings.Default.Transparency, 20, 100);
            return;
        }
        ApplyNotificationTheme(ViewModel.NotificationTheme);
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        // 采样失败时保留的是上一种应用主题的回退色。切换主题只更新回退，不重新采样。
        if (ViewModel.NotificationTheme is { SampledBackdrop: null })
        {
            ViewModel.ApplyNotificationTheme(AdaptiveBackdropResolver.FromAppTheme(ActualThemeVariant == ThemeVariant.Dark));
            return;
        }
        ApplyNotificationTheme(ViewModel.NotificationTheme);
    }

    /// <summary>
    ///     把通知窗口的 Fluent 画笔替换成按桌面亮度算出的自适应配色；null 表示恢复应用主题。
    /// </summary>
    /// <remarks>
    ///     卡片和头像从 RootBorder 取动态资源，状态文字和结果项使用同一套本地画刷。
    /// </remarks>
    public void ApplyNotificationTheme(AdaptiveTheme? theme)
    {
        if (RootBorder is null)
            return;

        var settings = ViewModel.Config.NotificationSettings.Default;
        var hasImage = TryLoadNotificationBackgroundImage(settings.BackgroundStyle == WindowBackgroundStyle.Image);
        UpdateFloatingWindowOpacity();
        if (!settings.AdaptiveForeground || UiRenderQuality.IsLowSpecMode)
            theme = null;

        var palette = theme ?? AdaptiveBackdropResolver.FromAppTheme(ActualThemeVariant == ThemeVariant.Dark);
        var brush = NotificationBackgroundBrushes.Create(settings,
            theme?.Surface ?? NotificationBackgroundBrushes.ResolveThemeSurfaceColor(ActualThemeVariant));
        if (hasImage)
        {
            // 图片上方始终有深色遮罩，文字和描边也应跟随遮罩。
            palette = AdaptiveBackdropResolver.FromAppTheme(true);
        }
        else if (settings.BackgroundStyle is WindowBackgroundStyle.Solid or WindowBackgroundStyle.Gradient
                 || settings.BackgroundStyle == WindowBackgroundStyle.Theme && theme?.SampledBackdrop is not null)
        {
            var (start, end) = settings.BackgroundStyle switch
            {
                WindowBackgroundStyle.Solid => (settings.BackgroundColor, settings.BackgroundColor),
                WindowBackgroundStyle.Gradient => (settings.BackgroundGradientStart, settings.BackgroundGradientEnd),
                _ => (palette.Surface, palette.Surface)
            };
            var ink = AdaptiveBackdropResolver.SelectForeground(start, end, brush.Opacity,
                RootBorder.Opacity, theme?.SampledBackdrop);
            // 保留外层的实际画刷。内层结果卡片必须和文字配套，避免深底黑字或浅底白字。
            if (ink != palette.Foreground || settings.BackgroundStyle != WindowBackgroundStyle.Theme)
                palette = AdaptiveBackdropResolver.FromAppTheme(ink == Colors.White);
        }

        RootBorder.Margin = new Thickness(6);
        CountdownRing.Margin = new Thickness(6);
        RootBorder.Background = hasImage ? CreateImageOverlayBrush()
            : settings.BackgroundStyle == WindowBackgroundStyle.Image ? new SolidColorBrush(palette.Surface) : brush;
        RootBorder.BorderBrush = new SolidColorBrush(palette.Stroke);
        RootBorder.Resources = hasImage ? CreateNotificationImageResources() : new ResourceDictionary
        {
            ["SolidBackgroundFillColorBaseBrush"] = brush,
            ["ControlElevationBorderBrush"] = new SolidColorBrush(palette.Stroke),
            ["TextFillColorPrimaryBrush"] = new SolidColorBrush(palette.Foreground),
            ["TextFillColorSecondaryBrush"] = new SolidColorBrush(palette.SecondaryForeground),
            ["TextFillColorTertiaryBrush"] = new SolidColorBrush(palette.SecondaryForeground),
            ["CardBackgroundFillColorDefaultBrush"] = new SolidColorBrush(palette.CardSurface),
            ["ControlFillColorSecondaryBrush"] = new SolidColorBrush(palette.AvatarSurface)
        };

        SetNotificationTextBrushes(palette.Foreground, palette.SecondaryForeground);
        ViewModel.ApplyNotificationInk(StatusTextBlock.Foreground);
    }

    private static SolidColorBrush CreateImageOverlayBrush()
        => new(Color.FromArgb(0x99, 0, 0, 0));

    private static ResourceDictionary CreateNotificationImageResources()
    {
        var white = new SolidColorBrush(Colors.White);
        var secondary = new SolidColorBrush(Color.FromArgb(0xCC, 255, 255, 255));
        var darkCard = new SolidColorBrush(Color.FromArgb(0xAA, 0, 0, 0));
        var darkAvatar = new SolidColorBrush(Color.FromArgb(0xBB, 0, 0, 0));
        return new ResourceDictionary
        {
            ["SolidBackgroundFillColorBaseBrush"] = darkCard,
            ["ControlElevationBorderBrush"] = secondary,
            ["TextFillColorPrimaryBrush"] = white,
            ["TextFillColorSecondaryBrush"] = secondary,
            ["TextFillColorTertiaryBrush"] = secondary,
            ["CardBackgroundFillColorDefaultBrush"] = darkCard,
            ["ControlFillColorSecondaryBrush"] = darkAvatar
        };
    }

    private void SetNotificationTextBrushes(Color foreground, Color secondary)
    {
        StatusTextBlock.Foreground = new SolidColorBrush(foreground);
        AutoCloseHintTextBlock.Foreground = new SolidColorBrush(secondary);
        HistoryGroupHintTextBlock.Foreground = new SolidColorBrush(secondary);
        HistoryGroupMissingHintTextBlock.Foreground = new SolidColorBrush(secondary);
    }

    private bool TryLoadNotificationBackgroundImage(bool allowBackgroundImage)
    {
        var fileName = allowBackgroundImage
            ? ViewModel.Config.NotificationSettings.Default.BackgroundImage
            : string.Empty;
        if (_loadedBackgroundImage == fileName
            && (_notificationBackgroundBitmap is not null || string.IsNullOrWhiteSpace(fileName)))
            return _notificationBackgroundBitmap is not null;
        _loadedBackgroundImage = fileName;
        Bitmap? bitmap = null;
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            try
            {
                var path = ResolveNotificationBackgroundPath(fileName);
                if (path is not null && File.Exists(path))
                {
                    using var stream = SharedFileReader.OpenRead(path);
                    bitmap = new Bitmap(stream);
                }
            }
            catch
            {
                bitmap = null;
            }
        }

        var previous = _notificationBackgroundBitmap;
        _notificationBackgroundBitmap = bitmap;
        NotificationBackgroundBorder.Background = bitmap is null ? null
            : new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
        NotificationBackgroundBorder.IsVisible = bitmap is not null;
        UpdateFloatingWindowOpacity();
        previous?.Dispose();
        return bitmap is not null;
    }

    private static string? ResolveNotificationBackgroundPath(string fileName)
    {
        var directory = Path.GetFullPath(Utils.GetPath("images", "notification"));
        var path = Path.GetFullPath(Path.Combine(directory, fileName.Trim()));
        return path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? path
            : null;
    }

    private PointerPressedEventArgs? _quickDrawPressEvent;
    private Point _quickDrawDragStartPoint;
    private bool _quickDrawIsDragging;

    private void RootBorder_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.Pointer.IsPrimary || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || TopLevel.GetTopLevel(this) is not Window)
            return;

        _quickDrawIsDragging = false;
        _quickDrawDragStartPoint = e.GetPosition(this);
        _quickDrawPressEvent = e;
    }

    private void RootBorder_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_quickDrawIsDragging)
            return;
        if (_quickDrawPressEvent is null || e.Pointer != _quickDrawPressEvent.Pointer)
            return;
        if (TopLevel.GetTopLevel(this) is not Window window)
            return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        var delta = e.GetPosition(this) - _quickDrawDragStartPoint;
        if (Math.Abs(delta.X) < 4 && Math.Abs(delta.Y) < 4)
            return;

        _quickDrawIsDragging = true;
        window.BeginMoveDrag(_quickDrawPressEvent);
    }

    private void RootBorder_OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left
            || _quickDrawPressEvent is null
            || e.Pointer != _quickDrawPressEvent.Pointer)
            return;

        if (!_quickDrawIsDragging)
            RegisterClick();

        _quickDrawIsDragging = false;
        _quickDrawPressEvent = null;
    }

    private void ViewModel_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isUnloaded)
            return;

        if (e.PropertyName is nameof(QuickDrawPageViewModel.NotificationOpacity) or nameof(QuickDrawPageViewModel.NotificationTheme))
            ApplyNotificationTheme(ViewModel.NotificationTheme);

        if (e.PropertyName == nameof(QuickDrawPageViewModel.IsDrawBlockedNoticeVisible)
            && !ViewModel.IsDrawBlockedNoticeVisible
            && !ViewModel.IsResultVisible
            && _notificationWindow is { IsVisible: true })
            SecRandom.App.HideQuickDrawNotificationWindow();

        Dispatcher.UIThread.Post(async () => await RunResultAnimationAsync(e.PropertyName), DispatcherPriority.Render);
    }

    private async Task RunResultAnimationAsync(string? propertyName)
    {
        if (_isUnloaded)
            return;

        try
        {
            if (propertyName == nameof(QuickDrawPageViewModel.PreviewAnimationRevision))
            {
                CancelAutoClose();
                _autoCloseRevision++;
                await WaitForResultPresenterLayoutAsync();
                ResultPresentationBridge.RestoreHostResult(_resultPresenter);
                if (await TryPresentAsync(DrawPresentationPhase.Preview))
                    return;
                await DrawAnimationHelper.PreviewAsync(
                    _resultPresenter,
                    ViewModel.AnimationStyle,
                    ViewModel.PreviewAnimationDuration);
            }
            else if (propertyName == nameof(QuickDrawPageViewModel.ResultAnimationRevision))
            {
                var autoCloseRevision = ++_autoCloseRevision;
                CancelAutoClose();
                await WaitForResultPresenterLayoutAsync();
                if (_isUnloaded || autoCloseRevision != _autoCloseRevision)
                    return;
                if (await TryPresentAsync(DrawPresentationPhase.Reveal))
                {
                    await CloseAfterDelayAsync(autoCloseRevision);
                    return;
                }

                await DrawAnimationHelper.RevealAsync(
                    _resultPresenter,
                    ViewModel.AnimationEnabled,
                    ViewModel.AnimationStyle,
                    ViewModel.AnimationDuration);
                if (_isUnloaded || autoCloseRevision != _autoCloseRevision)
                    return;
                await CloseAfterDelayAsync(autoCloseRevision);
            }
            else if (propertyName == nameof(QuickDrawPageViewModel.NotificationDisplayRevision))
            {
                var autoCloseRevision = ++_autoCloseRevision;
                CancelAutoClose();
                await WaitForResultPresenterLayoutAsync();
                if (_isUnloaded || autoCloseRevision != _autoCloseRevision)
                    return;
                if (ViewModel.ShouldPresentNotificationResult
                    && await TryPresentAsync(DrawPresentationPhase.Reveal))
                {
                    await CloseAfterDelayAsync(autoCloseRevision);
                    return;
                }
                if (ViewModel.NotificationAnimationEnabled)
                    await DrawAnimationHelper.RevealAsync(
                        _resultPresenter,
                        true,
                        ViewModel.AnimationStyle,
                        ViewModel.AnimationDuration);
                if (_isUnloaded || autoCloseRevision != _autoCloseRevision)
                    return;
                await CloseAfterDelayAsync(autoCloseRevision);
            }
        }
        catch
        {
        }
        finally
        {
            RaiseResultLayoutChanged();
        }
    }

    private void RaiseResultLayoutChanged()
    {
        ResultLayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    private Task<bool> TryPresentAsync(DrawPresentationPhase phase)
    {
        // 纯图没有插件可用的文本标题，旧插件会退回显示姓名。
        if (ViewModel.IsImageOnly)
            return Task.FromResult(false);
        var students = ViewModel.LastResultStudents;
        return ResultPresentationBridge.TryPresentAsync(
            ResultPresentationBridge.BuildRequest(DrawPresentationChannel.QuickDraw, phase, students,
                listName: ViewModel.SelectedStudentListName, requestedCount: students.Count,
                pluginAnimationId: ViewModel.PluginAnimationId,
                displayTitles: ViewModel.LastResultDisplayTitles),
            _resultPresenter);
    }

    private static async Task WaitForResultPresenterLayoutAsync()
    {
        for (var i = 0; i < 2; i++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render).GetTask();
            await Task.Delay(AnimationFramePolicy.FrameIntervalMs);
        }
    }

    private async Task CloseAfterDelayAsync(int autoCloseRevision)
    {
        var seconds = ViewModel.ResultAutoCloseTime;
        _remainingAutoCloseSeconds = seconds;
        _usesEdgeCountdown = seconds > 0 && TryApplyEdgeCountdownAppearance();
        UpdateAutoCloseHint();
        if (seconds == 0)
            return;

        var cts = new CancellationTokenSource();
        _autoCloseCts = cts;
        var total = TimeSpan.FromSeconds(seconds);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            if (_usesEdgeCountdown)
            {
                // 描边按真实剩余时间逐帧收缩，而不是每秒跳一格：窗口缩小时也不会突然加快。
                while (true)
                {
                    var remaining = total - stopwatch.Elapsed;
                    if (remaining <= TimeSpan.Zero)
                        break;

                    CountdownRing.Progress = remaining / total;
                    await Task.Delay(AnimationFramePolicy.FrameIntervalMs, cts.Token);
                }

                _remainingAutoCloseSeconds = 0;
            }
            else
            {
                while (_remainingAutoCloseSeconds > 0)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), cts.Token);
                    _remainingAutoCloseSeconds--;
                    UpdateAutoCloseHint();
                }
            }

            if (!_isUnloaded && autoCloseRevision == _autoCloseRevision && ReferenceEquals(_autoCloseCts, cts))
                (TopLevel.GetTopLevel(this) as Window)?.Close();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            // 只有仍然是「当前这次自动关闭」时才收掉描边：更晚的一次已经接管时不能把它的描边藏掉。
            if (ReferenceEquals(_autoCloseCts, cts))
            {
                _autoCloseCts = null;
                HideCountdownRing();
            }

            cts.Dispose();
        }
    }

    private void CancelAutoClose()
    {
        _autoCloseCts?.Cancel();
        _autoCloseCts = null;
        _remainingAutoCloseSeconds = 0;
        _usesEdgeCountdown = false;
        HideCountdownRing();
        UpdateAutoCloseHint();
    }

    /// <summary>按配置决定这次自动关闭画不画四周描边；任何失败都退回文字倒计时。</summary>
    private bool TryApplyEdgeCountdownAppearance()
    {
        try
        {
            var settings = ViewModel.Config.NotificationSettings.Default;
            if (!settings.UsesEdgeCountdown)
                return false;

            CountdownRing.SetPalette(
                settings.CountdownColorMode == (int)NotificationCountdownColorMode.Gradient,
                settings.ResolvedCountdownStart,
                settings.ResolvedCountdownEnd);
            CountdownRing.Progress = 1;
            CountdownRing.IsVisible = true;
            return true;
        }
        catch
        {
            HideCountdownRing();
            return false;
        }
    }

    private void HideCountdownRing()
    {
        CountdownRing.IsVisible = false;
        CountdownRing.Progress = 1;
    }

    private void UpdateAutoCloseHint()
    {
        // 描边已经在表达剩余时间，这一行只留「三连击关闭」的静态说明，避免两个倒计时同时读秒。
        if (_usesEdgeCountdown && _remainingAutoCloseSeconds > 0)
        {
            AutoCloseHintTextBlock.Text =
                CommonResources.ResourceManager.GetString("C_QuickDrawManualCloseHint", CommonResources.Culture)
                ?? throw new InvalidOperationException("Quick draw manual-close localization is missing.");
            return;
        }

        AutoCloseHintTextBlock.Text = _remainingAutoCloseSeconds > 0
            ? string.Format(
                CommonResources.ResourceManager.GetString("C_QuickDrawAutoCloseHint", CommonResources.Culture)
                ?? throw new InvalidOperationException("Quick draw auto-close localization is missing."),
                _remainingAutoCloseSeconds)
            : CommonResources.ResourceManager.GetString("C_QuickDrawManualCloseHint", CommonResources.Culture)
              ?? throw new InvalidOperationException("Quick draw manual-close localization is missing.");
    }

    private void RegisterClick()
    {
        var clickCount = ++_clickCount;
        if (clickCount == 1)
        {
            RestartClickSequenceTimeout();
            return;
        }

        if (clickCount == 3)
        {
            CancelClickSequence();
            (TopLevel.GetTopLevel(this) as Window)?.Close();
        }
    }

    private void RestartClickSequenceTimeout()
    {
        _clickSequenceCts?.Cancel();
        var cts = new CancellationTokenSource();
        _clickSequenceCts = cts;
        _ = ResetClickSequenceAfterDelayAsync(cts);
    }

    private async Task ResetClickSequenceAfterDelayAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), cts.Token);
            if (ReferenceEquals(_clickSequenceCts, cts))
                _clickCount = 0;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_clickSequenceCts, cts))
                _clickSequenceCts = null;
            cts.Dispose();
        }
    }

    private void CancelClickSequence()
    {
        _clickSequenceCts?.Cancel();
        _clickSequenceCts = null;
        _clickCount = 0;
    }
}
