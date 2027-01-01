using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Models;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Services.Desktop;
using SecRandom.Services.Linkage;
using SecRandom.Services.Notification;
using SecRandom.Services.Plugins;
using SecRandom.ViewModels;
using SecRandom.ViewModels.MainPages;
using SecRandom.Views;
using SecRandom.Views.SettingsPages.Personalized;

namespace SecRandom.Mobile.Tests;

public sealed class FloatingWindowStartupTests
{
    [AvaloniaTheory]
    [InlineData(false, true, 1)]
    [InlineData(false, false, 2)]
    [InlineData(true, true, 1)]
    [InlineData(true, false, 0)]
    public void FirstLayoutPlacesTheToolbarOnThePrimaryRightEdge(bool bothSides, bool autoDock, int placement)
    {
        using var scope = new WindowScope();
        FloatingWindow? primary = null;
        FloatingWindow? secondary = null;
        try
        {
            var config = scope.Config;
            config.FloatingWindowSettings.FloatingWindowPlacement = placement;
            config.FloatingWindowSettings.ShowOnBothSides = bothSides;
            config.FloatingWindowSettings.StickToEdge = autoDock;
            primary = new FloatingWindow { CanClose = true };
            Assert.False(primary.IsOnLeftSide);
            if (bothSides)
            {
                primary.SetEdgePinned(true, onLeft: false);
                secondary = new FloatingWindow(isSecondary: true) { CanClose = true };
                secondary.SetEdgePinned(true, onLeft: true);
            }
            primary.Show();
            secondary?.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.True(primary.HasCompletedStartupPositioning);
            Assert.Equal(1, primary.Opacity);
            var area = primary.Screens.Primary!.WorkingArea;
            var width = (int)Math.Ceiling(primary.Bounds.Width * primary.RenderScaling);
            Assert.True(width > 1);
            Assert.Equal(area.Right, primary.Position.X + width);
            Assert.Equal(area.Center.Y, primary.AnchorCenterY);
            Assert.Equal(new PixelPoint(config.FloatPosition.X, config.FloatPosition.Y), primary.Position);
            if (secondary is not null)
            {
                Assert.Equal(area.X, secondary.Position.X);
                Assert.Equal(area.Center.Y, secondary.AnchorCenterY);
            }
        }
        finally
        {
            secondary?.Close();
            primary?.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(MouseButton.Left, 1)]
    [InlineData(MouseButton.Right, 0)]
    public async Task QuickDrawReleaseRestartsAutoCollapseWhenDelayElapsedDuringPress(MouseButton mouseButton, int attempts)
    {
        using var scope = new WindowScope();
        var (window, center, handle) = scope.ShowQuickDrawToolbar();
        window.MouseDown(center, mouseButton, RawInputModifiers.None);
        // Cross the original one-second deadline without reaching the three-second picker threshold.
        await Task.Delay(1200, TestContext.Current.CancellationToken);
        Assert.True(window.IsQuickPickActive);
        Assert.False(handle.IsVisible);
        window.MouseUp(center, mouseButton, RawInputModifiers.None);
        Assert.False(window.IsQuickPickActive);
        Assert.Equal(attempts, scope.Gate.Attempts);
        Assert.False(handle.IsVisible);
        await WaitForCollapseAsync(window, handle);
    }

    [AvaloniaFact]
    public async Task RepeatedQuickDrawTapsAfterExpandingTheHandleRestartTheDelay()
    {
        using var scope = new WindowScope();
        var (window, _, handle) = scope.ShowQuickDrawToolbar();
        await WaitForCollapseAsync(window, handle);
        Click(handle);
        var expanded = window.FindControl<StackPanel>("ExpandedContent")!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        while (!expanded.IsVisible || expanded.Opacity < 1) await Task.Delay(25, timeout.Token);
        var button = QuickDrawButton(window);
        Click(button);
        await Task.Delay(650, TestContext.Current.CancellationToken);
        Click(button);
        Assert.Equal(2, scope.Gate.Attempts);
        await Task.Delay(650, TestContext.Current.CancellationToken);
        Assert.True(expanded.IsVisible);
        await WaitForCollapseAsync(window, handle);

        void Click(Button target)
        {
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var center = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
            window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
        }
    }

    [AvaloniaFact]
    public async Task QuickDrawClickWithLongPressDisabledGetsTheFullDelay()
    {
        using var scope = new WindowScope();
        var (window, center, handle) = scope.ShowQuickDrawToolbar(longPress: false);
        window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        await Task.Delay(1400, TestContext.Current.CancellationToken);
        Assert.False(handle.IsVisible);
        window.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
        Assert.Equal(1, scope.Gate.Attempts);
        await Task.Delay(700, TestContext.Current.CancellationToken);
        Assert.False(handle.IsVisible);
        await WaitForCollapseAsync(window, handle);
    }

    [AvaloniaFact]
    public async Task LosingMouseCaptureWhileHoldingQuickDrawResumesCollapseWithoutDrawing()
    {
        using var scope = new WindowScope();
        var (window, center, handle) = scope.ShowQuickDrawToolbar();
        var button = QuickDrawButton(window);
        using var mouse = new Avalonia.Input.Pointer(41, PointerType.Mouse, true);
        mouse.Capture(button);
        button.RaiseEvent(new PointerPressedEventArgs(button, mouse, window, center, 1,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None, 1));
        Assert.True(window.IsQuickPickActive);
        mouse.Capture(null);
        Assert.False(window.IsQuickPickActive);
        await WaitForCollapseAsync(window, handle);
        Assert.Equal(0, scope.Gate.Attempts);
    }

    [AvaloniaFact]
    public async Task TouchQuickDrawKeepsTheGuideExpandedUntilItFinishes()
    {
        using var scope = new WindowScope();
        var (window, center, handle) = scope.ShowQuickDrawToolbar();
        Assert.True(window.PrepareForGuide());
        var button = QuickDrawButton(window);
        using var finger = new Avalonia.Input.Pointer(42, PointerType.Touch, true);
        button.RaiseEvent(new PointerPressedEventArgs(button, finger, window, center, 1,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None, 1));
        button.RaiseEvent(new PointerReleasedEventArgs(button, finger, window, center, 2,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
            KeyModifiers.None, MouseButton.Left));
        Assert.Equal(1, scope.Gate.Attempts);
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Assert.False(handle.IsVisible);
        window.FinishGuide();
        Assert.False(window.IsQuickPickActive);
        Assert.Null(finger.Captured);
        await WaitForCollapseAsync(window, handle);
    }

    private static Button QuickDrawButton(FloatingWindow window) =>
        window.FindControl<WrapPanel>("ButtonsPanel")!.Children.OfType<Button>().Single(b => b.Name == "QuickDrawButton");

    [AvaloniaFact]
    public async Task LongPressRestoresTheRightEdgeBeforeCollapsing()
    {
        using var scope = new WindowScope();
        scope.Config.FloatingWindowSettings.FloatingWindowPlacement = 1;
        var (window, center, handle) = scope.ShowQuickDrawToolbar(holdMilliseconds: 200);
        var origin = window.Position;
        var picker = window.FindControl<Canvas>("QuickPickLayer")!;
        window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        while (!picker.IsVisible || picker.Opacity < 1) await Task.Delay(25, timeout.Token);
        window.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(origin, window.Position);
        Assert.False(window.IsQuickPickActive);
        Assert.Equal(1, scope.Gate.Attempts);
        await WaitForCollapseAsync(window, handle);
    }

    [AvaloniaFact]
    public async Task DraggingQuickDrawOffTheEdgeCancelsTheTapAndAutoCollapse()
    {
        using var scope = new WindowScope();
        var (window, center, handle) = scope.ShowQuickDrawToolbar();
        var origin = window.Position;
        window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(center.WithX(center.X - 120), RawInputModifiers.LeftMouseButton);
        window.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
        Assert.True(window.Position.X < origin.X - 36);
        Assert.Equal(0, scope.Gate.Attempts);
        var away = window.Position;
        window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
        Assert.Equal(1, scope.Gate.Attempts);
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Assert.Equal(away, window.Position);
        Assert.False(handle.IsVisible);
    }

    [AvaloniaFact]
    public async Task ZeroDelayCancelsPendingCollapseUntilReenabled()
    {
        using var scope = new WindowScope();
        var (window, center, handle) = scope.ShowQuickDrawToolbar();
        window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
        scope.Config.FloatingWindowSettings.StickToEdgeRecoverSeconds = 0;
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Assert.False(handle.IsVisible);
        scope.Config.FloatingWindowSettings.StickToEdgeRecoverSeconds = 1;
        await WaitForCollapseAsync(window, handle);
    }

    private static async Task WaitForCollapseAsync(FloatingWindow window, Button handle)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        while (!handle.IsVisible || handle.Opacity < 1) await Task.Delay(25, timeout.Token);
        Assert.False(window.FindControl<StackPanel>("ExpandedContent")!.IsVisible);
    }

    [AvaloniaFact]
    public void ThemeSelectorUpdatesBothToolbarsAndRestoresAppThemeTracking()
    {
        using var scope = new WindowScope();
        var app = Application.Current!;
        var originalTheme = app.RequestedThemeVariant;
        var settings = scope.Config.FloatingWindowSettings;
        settings.ShowOnBothSides = true;
        settings.StickToEdge = false;
        settings.FloatingWindowTheme = 2;
        FloatingWindow? primary = null;
        FloatingWindow? secondary = null;
        Window? host = null;
        try
        {
            app.RequestedThemeVariant = ThemeVariant.Light;
            primary = new FloatingWindow { CanClose = true };
            secondary = new FloatingWindow(isSecondary: true) { CanClose = true };
            var page = new FloatingWindowSettingsPage();
            host = new Window { Content = page, Width = 800, Height = 640 };
            primary.Show();
            secondary.Show();
            host.Show();
            Dispatcher.UIThread.RunJobs();

            var selector = Assert.IsType<ComboBox>(page.FindControl<FASettingsExpander>("S_Display_Theme")!.Footer);
            Assert.Equal(2, selector.SelectedIndex);
            Assert.Equal(ThemeVariant.Dark, primary.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Dark, secondary.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Light, host.ActualThemeVariant);
            var surface = primary.FindControl<Border>("WindowBorder")!;
            var dark = Assert.IsAssignableFrom<ISolidColorBrush>(surface.Background).Color;
            var picker = primary.FindControl<Border>("QuickPickPickerSurface")!;
            var dock = primary.FindControl<Button>("DockButton")!;
            Assert.Equal(dark, Assert.IsAssignableFrom<ISolidColorBrush>(picker.Background).Color);
            Assert.Equal(ThemeVariant.Dark, dock.ActualThemeVariant);
            var buttons = primary.FindControl<WrapPanel>("ButtonsPanel")!;
            var button = buttons.Children[0];
            int? savedTheme = null;
            scope.Handler.Saved += (_, _) => savedTheme = settings.FloatingWindowTheme;

            selector.SelectedIndex = 1;
            Assert.Equal(1, savedTheme);
            app.RequestedThemeVariant = ThemeVariant.Dark;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, settings.FloatingWindowTheme);
            Assert.Equal(ThemeVariant.Light, primary.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Light, secondary.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Dark, host.ActualThemeVariant);
            var light = Assert.IsAssignableFrom<ISolidColorBrush>(surface.Background).Color;
            Assert.NotEqual(dark, light);
            Assert.Equal(light, Assert.IsAssignableFrom<ISolidColorBrush>(picker.Background).Color);
            Assert.Equal(ThemeVariant.Light, dock.ActualThemeVariant);
            Assert.Same(button, buttons.Children[0]);

            selector.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(ThemeVariant.Dark, primary.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Dark, secondary.ActualThemeVariant);
            app.RequestedThemeVariant = ThemeVariant.Light;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(ThemeVariant.Light, primary.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Light, secondary.ActualThemeVariant);
        }
        finally
        {
            host?.Close();
            secondary?.Close();
            primary?.Close();
            app.RequestedThemeVariant = originalTheme;
        }
    }

    [AvaloniaFact]
    public void SavedPositionStaysInPlaceWhenShownAgain()
    {
        using var scope = new WindowScope();
        scope.Config.FloatPosition = new() { X = 100, Y = 320 };
        var window = new FloatingWindow { CanClose = true };
        try
        {
            Assert.True(window.IsOnLeftSide);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new PixelPoint(100, 320), window.Position);
            Assert.Equal(1, window.Opacity);
            window.Position = new PixelPoint(300, 400);
            window.Hide();
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new PixelPoint(300, 400), window.Position);
        }
        finally
        {
            window.Close();
        }
    }

    private sealed class WindowScope : IDisposable
    {
        private readonly IHost? _previous = IAppHost.Host;
        private readonly IHost _host = new HostBuilder().ConfigureServices(services => services
            .AddSingleton<ConfigServiceBase, MemoryConfig>()
            .AddSingleton<MainConfigHandler>()
            .AddSingleton<ViewModelBase>()
            .AddSingleton(new FeatureRuntimeSnapshot([StartupFeatureCatalog.QuickDraw]))
            .AddSingleton<IFeatureAvailabilityService, Features>()
            .AddSingleton<IFloatingWindowButtonRegistry, FloatingWindowButtonRegistry>()
            .AddSingleton<DesktopIntegrationService>()
            .AddSingleton<CourseLinkageService>()
            .AddSingleton<LockedDrawGate>()
            .AddSingleton(provider => new QuickDrawPageViewModel(
                provider.GetRequiredService<MainConfigHandler>(), null!, null!, null!,
                NullLogger<QuickDrawPageViewModel>.Instance, null!,
                new LinkageDrawCoordinator(provider.GetRequiredService<CourseLinkageService>(), null!,
                    provider.GetRequiredService<LockedDrawGate>()), null!))).Build();

        private FloatingWindow? _toolbar;

        public WindowScope() => IAppHost.Host = _host;
        public MainConfigHandler Handler => _host.Services.GetRequiredService<MainConfigHandler>();
        public MainConfigModel Config => Handler.Data;
        public LockedDrawGate Gate => _host.Services.GetRequiredService<LockedDrawGate>();

        public (FloatingWindow Window, Point Center, Button Handle) ShowQuickDrawToolbar(
            bool longPress = true, int holdMilliseconds = 3000)
        {
            var settings = Config.FloatingWindowSettings;
            settings.StickToEdge = true;
            settings.StickToEdgeRecoverSeconds = 1;
            settings.EnableQuickDrawLongPress = longPress;
            settings.LongPressDuration = holdMilliseconds;
            _toolbar = new FloatingWindow { CanClose = true };
            _toolbar.Show();
            Dispatcher.UIThread.RunJobs();
            _toolbar.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var button = QuickDrawButton(_toolbar);
            var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), _toolbar)!.Value;
            return (_toolbar, center, _toolbar.FindControl<Button>("DockButton")!);
        }

        public void Dispose()
        {
            if (_toolbar is not null)
            {
                DesktopDrawNotice.Current?.Close();
                _toolbar.Close();
            }
            IAppHost.Host = _previous;
            _host.Dispose();
        }
    }

    // Count real toolbar requests without drawing from a roster or writing history.
    private sealed class LockedDrawGate : IControlDrawGate
    {
        public int Attempts { get; private set; }
        public bool IsDrawLocked
        {
            get
            {
                Attempts++;
                return true;
            }
        }
    }

    private sealed class MemoryConfig : ConfigServiceBase
    {
        public override bool IsConfigExists<T>(T fallback) => true;
        public override T LoadConfig<T>(T fallback) => fallback;
        public override void SaveConfig<T>(T config) { }
        public override void DeleteConfig<T>(T config) { }
    }

    private sealed class Features : IFeatureAvailabilityService
    {
        public bool IsSimpleModeEnabled => false;
        public bool IsLotteryEnabled => false;
        public event EventHandler? Changed { add { } remove { } }
        public void Refresh() { }
    }
}
