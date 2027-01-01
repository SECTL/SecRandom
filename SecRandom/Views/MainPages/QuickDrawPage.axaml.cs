using System;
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
using SecRandom.Core.Abstraction.Services.Presentation;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Helpers;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Presentation;
using SecRandom.Helpers;
using SecRandom.Shared;
using SecRandom.Services.Notification;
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
    private Bitmap? _notificationBackgroundBitmap;
    private string? _loadedBackgroundImage;
    private Window? _notificationWindow;
    internal NotificationMonitor? TargetMonitor { get; set; }
    internal bool IsPositioning { get; set; }
    internal bool IsMirror { get; set; }
    private AdaptiveTheme? _mirrorTheme;
    private AdaptiveTheme? CurrentTheme => IsMirror ? _mirrorTheme : ViewModel.NotificationTheme;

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
        ApplyNotificationTheme(CurrentTheme);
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
        ApplyNotificationTheme(CurrentTheme);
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
        DrawAnimationHelper.Cancel(_resultPresenter);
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
            ApplyNotificationTheme(CurrentTheme);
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
        ApplyNotificationTheme(CurrentTheme);
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        // 采样失败时保留的是上一种应用主题的回退色。切换主题只更新回退，不重新采样。
        if (CurrentTheme is { SampledBackdrop: null })
        {
            var fallback = AdaptiveBackdropResolver.FromAppTheme(ActualThemeVariant == ThemeVariant.Dark);
            if (IsMirror) ApplyNotificationTheme(fallback);
            else ViewModel.ApplyNotificationTheme(fallback);
            return;
        }
        ApplyNotificationTheme(CurrentTheme);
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

        if (IsMirror) _mirrorTheme = theme;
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
        // 结果数据共享，每个窗口通过自己的资源决定字色，副屏不能改写共享的文字画刷。
        if (!IsMirror) ViewModel.ApplyNotificationInk(StatusTextBlock.Foreground);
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
        ImageCountdownText.Foreground = AutoCloseHintTextBlock.Foreground;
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

    internal void BeginNotification()
    {
        ++_autoCloseRevision;
        DrawAnimationHelper.Cancel(_resultPresenter);
        CancelAutoClose();
        CancelClickSequence();
    }

    private void ViewModel_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isUnloaded)
            return;

        if (e.PropertyName == nameof(QuickDrawPageViewModel.NotificationOpacity)
            || !IsMirror && e.PropertyName == nameof(QuickDrawPageViewModel.NotificationTheme))
            ApplyNotificationTheme(CurrentTheme);

        if (e.PropertyName == nameof(QuickDrawPageViewModel.IsDrawBlockedNoticeVisible)
            && !ViewModel.IsDrawBlockedNoticeVisible
            && !ViewModel.IsResultVisible
            && _notificationWindow is { IsVisible: true })
            SecRandom.App.HideQuickDrawNotificationWindow();

        if (e.PropertyName is not (nameof(QuickDrawPageViewModel.PreviewAnimationRevision)
            or nameof(QuickDrawPageViewModel.ResultAnimationRevision)
            or nameof(QuickDrawPageViewModel.NotificationDisplayRevision)))
            return;

        var revision = ++_autoCloseRevision;
        Dispatcher.UIThread.Post(async () => await RunResultAnimationAsync(e.PropertyName, revision), DispatcherPriority.Render);
    }

    private async Task RunResultAnimationAsync(string propertyName, int autoCloseRevision)
    {
        if (_isUnloaded || autoCloseRevision != _autoCloseRevision)
            return;

        try
        {
            CancelAutoClose();
            if (propertyName == nameof(QuickDrawPageViewModel.PreviewAnimationRevision))
            {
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
        // 每次展示只向插件发出一次请求，副屏按内置样式展示同一结果。
        if (IsMirror || ViewModel.IsImageOnly)
            return Task.FromResult(false);
        var students = ViewModel.LastResultStudents;
        return ResultPresentationBridge.TryPresentAsync(
            ResultPresentationBridge.BuildRequest(DrawPresentationChannel.QuickDraw, phase, students,
                listName: ViewModel.SelectedStudentListName, requestedCount: students.Count,
                pluginAnimationId: ViewModel.PluginAnimationId,
                displayTitles: ViewModel.LastResultDisplayTitles),
            _resultPresenter);
    }

    private async Task CloseAfterDelayAsync(int autoCloseRevision)
    {
        if (_isUnloaded || autoCloseRevision != _autoCloseRevision)
            return;
        var seconds = ViewModel.ResultAutoCloseTime;
        if (seconds <= 0)
            return;

        var settings = ViewModel.Config.NotificationSettings.Default;
        var style = (NotificationCountdownStyle)settings.CountdownStyle;
        if (style == NotificationCountdownStyle.Edge && !TryApplyEdgeCountdownAppearance(settings))
            style = NotificationCountdownStyle.Text;

        var cts = new CancellationTokenSource();
        _autoCloseCts = cts;
        try
        {
            await NotificationCountdown.RunAsync(seconds, style, progress => CountdownRing.Progress = progress,
                UpdateAutoCloseHint, cts.Token);
            if (!_isUnloaded && autoCloseRevision == _autoCloseRevision && ReferenceEquals(_autoCloseCts, cts)
                && TopLevel.GetTopLevel(this) is Window window)
                SecRandom.App.FinishQuickDrawNotification(window);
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
        HideCountdownRing();
        ImageCountdownText.IsVisible = false;
        AutoCloseHintTextBlock.Text = CommonResources.ResourceManager.GetString("C_QuickDrawManualCloseHint", CommonResources.Culture);
    }

    private bool TryApplyEdgeCountdownAppearance(NotificationChannelSettings settings)
    {
        try
        {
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

    private void UpdateAutoCloseHint(int seconds)
    {
        if (ViewModel.IsImageOnly)
        {
            ImageCountdownText.Text = string.Format(Langs.Fullscreen.Resources.Fullscreen_RemainingCountdown, seconds);
            ImageCountdownText.IsVisible = true;
            return;
        }

        AutoCloseHintTextBlock.Text = string.Format(
            CommonResources.ResourceManager.GetString("C_QuickDrawAutoCloseHint", CommonResources.Culture)
            ?? throw new InvalidOperationException("Quick draw auto-close localization is missing."), seconds);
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
