using System.Collections.Concurrent;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models;
using SecRandom.Core.Controls;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Presentation;
using SecRandom.Platforms;
using SecRandom.Platforms.Abstractions;
using SecRandom.Services.Draw;
using SecRandom.Shared;
using SecRandom.Shared.Models.Profile;
using SecRandom.ViewModels.MainPages;
using SecRandom.Views.MainPages;

namespace SecRandom.Mobile.Tests;

public sealed class QuickDrawNotificationThemeTests
{
    [AvaloniaFact]
    public async Task PreviewAndRevealShareOneSampleButTheNextNotificationResamples()
    {
        using var session = new NotificationSession();
        using var desktop = new TestDesktop { Brightness = 1 };
        var settings = session.Model.Config.NotificationSettings.Default;
        settings.Transparency = 100;
        await App.ShowQuickDrawNotificationPreviewWindowAsync(settings);
        var window = Assert.IsType<Window>(TopLevel.GetTopLevel(session.Page));
        window.Opacity = 1;
        var previews = desktop.Samples;
        Assert.True(previews > 0);
        session.ShowResult();
        session.AssertTextColor(Colors.Black);

        desktop.Brightness = 0;
        var revision = session.Model.NotificationDisplayRevision;
        App.ShowQuickDrawNotificationWindow(["揭晓"], 30, false, true, settings, showPreview: false);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.True(session.Model.NotificationDisplayRevision > revision);
        Assert.Equal(previews, desktop.Samples);
        session.AssertTextColor(Colors.Black);

        window.Position = new PixelPoint(10, 20);
        var moved = window.Position;
        await App.ShowQuickDrawNotificationPreviewWindowAsync(settings);
        Assert.Same(window, TopLevel.GetTopLevel(session.Page));
        Assert.True(desktop.Samples > previews);
        var excluded = Assert.Single(desktop.Requests.ElementAt(previews).Exclusions!);
        Assert.Equal(moved, new PixelPoint(excluded.X, excluded.Y));
        session.AssertTextColor(Colors.White);
    }

    [AvaloniaFact]
    public async Task ReusedPopupClearsPreviousIndicatorsAndClosesWithHiddenCountdown()
    {
        using var session = new NotificationSession();
        using var desktop = new TestDesktop { Brightness = 1 };
        var settings = session.Model.Config.NotificationSettings.Default;
        await App.ShowQuickDrawNotificationPreviewWindowAsync(settings);
        var window = Assert.IsType<Window>(TopLevel.GetTopLevel(session.Page));
        var ring = session.Page.FindControl<EdgeCountdownRing>("CountdownRing")!;
        var hint = session.Page.FindControl<TextBlock>("AutoCloseHintTextBlock")!;
        var imageHint = session.Page.FindControl<TextBlock>("ImageCountdownText")!;
        session.ShowResult();
        Dispatcher.UIThread.RunJobs();
        Assert.True(ring.IsEffectivelyVisible);
        Assert.Equal(Langs.Common.Resources.C_QuickDrawManualCloseHint, hint.Text);

        settings.CountdownStyle = (int)NotificationCountdownStyle.Text;
        session.ShowResult();
        Dispatcher.UIThread.RunJobs();
        Assert.False(ring.IsVisible);
        Assert.Equal(string.Format(Langs.Common.Resources.C_QuickDrawAutoCloseHint, 30), hint.Text);
        session.Model.ShowNotificationResult([], 10, false, false,
            presentation: [new FullscreenResultItem("sample")], content: ResultContent.Image);
        Dispatcher.UIThread.RunJobs();
        Assert.True(imageHint.IsEffectivelyVisible);
        Assert.False(hint.IsEffectivelyVisible);
        Assert.Equal(string.Format(Langs.Fullscreen.Resources.Fullscreen_RemainingCountdown, 10), imageHint.Text);

        settings.CountdownStyle = (int)NotificationCountdownStyle.Hidden;
        session.Model.ShowNotificationResult(["最后一轮"], 1, false, false);
        Dispatcher.UIThread.RunJobs();
        Assert.False(imageHint.IsVisible);
        Assert.False(ring.IsVisible);
        Assert.Equal(Langs.Common.Resources.C_QuickDrawManualCloseHint, hint.Text);
        await Task.Delay(150);
        Assert.True(window.IsVisible);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (window.IsVisible) await Task.Delay(25, timeout.Token);
    }

    [AvaloniaFact]
    public async Task AutoCloseHidesAndReusesTheWindowWithANewSampleUntilExplicitCancellation()
    {
        using var session = new NotificationSession();
        using var desktop = new TestDesktop { Brightness = 1 };
        var settings = session.Model.Config.NotificationSettings.Default;
        settings.Transparency = 100;
        await App.ShowQuickDrawNotificationPreviewWindowAsync(settings);
        var window = Assert.IsType<Window>(TopLevel.GetTopLevel(session.Page));
        var closed = false;
        window.Closed += (_, _) => closed = true;
        var samples = desktop.Samples;
        session.Model.ShowNotificationResult(["第一轮"], 1, false, false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (window.IsVisible) await Task.Delay(25, timeout.Token);
        Assert.False(closed);

        desktop.Brightness = 0;
        await App.ShowQuickDrawNotificationPreviewWindowAsync(settings);
        Assert.Same(window, TopLevel.GetTopLevel(session.Page));
        Assert.True(window.IsVisible);
        Assert.True(desktop.Samples > samples);
        session.ShowResult();
        session.AssertTextColor(Colors.White);
        App.HideQuickDrawNotificationWindow();
        Assert.True(closed);
    }

    [AvaloniaFact]
    public async Task FallbackTracksTheApplicationThemeForAnOpenNotification()
    {
        using var session = new NotificationSession();
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
        await App.ShowQuickDrawNotificationPreviewWindowAsync(session.Model.Config.NotificationSettings.Default);
        session.ShowResult();
        session.AssertTextColor(Colors.Black);
        Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
        session.AssertTextColor(Colors.White);
    }

    [AvaloniaFact]
    public async Task ChangingOpacityRecolorsTheCurrentResultWithoutResampling()
    {
        using var session = new NotificationSession();
        using var desktop = new TestDesktop { Brightness = 0.35 };
        var settings = session.Model.Config.NotificationSettings.Default;
        settings.Transparency = 100;
        await App.ShowQuickDrawNotificationPreviewWindowAsync(settings);
        var samples = desktop.Samples;
        session.ShowResult();
        session.AssertTextColor(Colors.White);
        settings.ThemeBackgroundOpacity = 0;
        session.AssertTextColor(Colors.Black);
        settings.ThemeBackgroundOpacity = 100;
        session.AssertTextColor(Colors.White);
        settings.BackgroundStyle = WindowBackgroundStyle.Gradient;
        settings.BackgroundGradientStart = settings.BackgroundGradientEnd = Color.FromArgb(32, 0, 0, 0);
        session.AssertTextColor(Colors.Black);
        settings.BackgroundGradientStart = settings.BackgroundGradientEnd = Colors.Black;
        session.AssertTextColor(Colors.White);
        settings.Transparency = 20;
        Assert.Equal(0.2, session.Page.FindControl<Border>("RootBorder")!.Opacity);
        Assert.Equal(samples, desktop.Samples);
    }

    [AvaloniaFact]
    public async Task LowSpecModeAndDisabledSettingStopSamplingAndRestoreTheAppPalette()
    {
        using var session = new NotificationSession();
        using var desktop = new TestDesktop { Brightness = 0 };
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
        var settings = session.Model.Config.NotificationSettings.Default;
        var performance = session.Model.Config.General.PerformanceSettings;
        await App.ShowQuickDrawNotificationPreviewWindowAsync(settings);
        session.ShowResult();
        session.AssertTextColor(Colors.White);
        var samples = desktop.Samples;
        performance.LowSpecMode = true;
        Assert.True(settings.AdaptiveForeground);
        session.AssertTextColor(Colors.Black);
        performance.LowSpecMode = false;
        session.AssertTextColor(Colors.White);
        settings.AdaptiveForeground = false;
        session.AssertTextColor(Colors.Black);
        var legacyOverride = session.Model.Config.NotificationSettings.QuickDraw;
        legacyOverride.OverrideNotificationWindowSettings = true;
        legacyOverride.AdaptiveForeground = true;
        await App.ShowQuickDrawNotificationPreviewWindowAsync(legacyOverride);
        performance.LowSpecMode = true;
        settings.AdaptiveForeground = true;
        await App.ShowQuickDrawNotificationPreviewWindowAsync(settings);
        Assert.Equal(samples, desktop.Samples);
    }

    [AvaloniaTheory]
    [InlineData(WindowBackgroundStyle.Solid)]
    [InlineData(WindowBackgroundStyle.Gradient)]
    public async Task RepeatedThemeKeepsTheInkOfTheCustomBackground(WindowBackgroundStyle style)
    {
        using var session = new NotificationSession();
        var settings = session.Model.Config.NotificationSettings.Default;
        settings.BackgroundStyle = style;
        settings.BackgroundColor = settings.BackgroundGradientStart = settings.BackgroundGradientEnd = Colors.Black;
        await App.ShowQuickDrawNotificationPreviewWindowAsync(settings);
        session.Model.ApplyNotificationTheme(AdaptiveBackdropResolver.FromAppTheme(false));
        session.ShowResult();
        session.AssertTextColor(Colors.White);
        session.Model.ApplyNotificationTheme(AdaptiveBackdropResolver.FromAppTheme(false));
        session.AssertTextColor(Colors.White);

        settings.BackgroundColor = settings.BackgroundGradientStart = settings.BackgroundGradientEnd = Colors.Red;
        session.AssertTextColor(Colors.Black);
    }

    private sealed class TestDesktop : IPlatformServiceRoot, IScreenLuminanceSampler, IDisposable
    {
        private static readonly FieldInfo Current = typeof(PlatformStartupContext).GetField("_current",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        private readonly object? _previous = Current.GetValue(null);
        private readonly PlatformServiceRootStub _stub = PlatformServiceRootStub.Instance;
        public TestDesktop() => Current.SetValue(null, this);
        public void Dispose() => Current.SetValue(null, _previous);
        public PlatformKind Kind => _stub.Kind;
        public PlatformCapabilities Capabilities => _stub.Capabilities;
        public IWindowFeatureService WindowFeatures => _stub.WindowFeatures;
        public IRemovableStorageCatalog RemovableStorage => _stub.RemovableStorage;
        public IRemovableStorageBindingMarker RemovableStorageBindingMarker => _stub.RemovableStorageBindingMarker;
        public IPlatformCameraDeviceCatalog CameraDevices => _stub.CameraDevices;
        public IPlatformApplicationIconExtractor ApplicationIcons => _stub.ApplicationIcons;
        public IScreenLuminanceSampler ScreenLuminance => this;
        public bool IsSupported => true;
        public double Brightness { get; set; }
        public ConcurrentQueue<ScreenLuminanceRequest> Requests { get; } = new();
        public int Samples => Requests.Count;

        public ScreenLuminanceSample Sample(ScreenLuminanceRequest request)
        {
            Requests.Enqueue(request);
            return new(Brightness, Brightness, Brightness, 1024);
        }
    }

    private sealed class NotificationSession : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "SecRandom.Notification", Guid.NewGuid().ToString("N"));
        private readonly IHost? _host = IAppHost.Host;
        private readonly ThemeVariant? _theme = Application.Current!.RequestedThemeVariant;
        private readonly DrawAudioService _audio = new(null!, NullLogger<DrawAudioService>.Instance);
        private readonly ServiceProvider _services;
        public QuickDrawPageViewModel Model { get; }
        public QuickDrawPage Page => _services.GetRequiredService<QuickDrawPage>();

        public NotificationSession()
        {
            GetUtilsMethod("ConfigureDataRoot").Invoke(null, [_root]);
            var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(new MainConfigModel()));
            Model = new QuickDrawPageViewModel(handler, null!, null!, _audio,
                NullLogger<QuickDrawPageViewModel>.Instance, null!, null!, null!);
            _services = new ServiceCollection().AddSingleton(handler).AddSingleton(Model).AddSingleton<QuickDrawPage>().BuildServiceProvider();
            IAppHost.Host = new TestHost(_services);
        }

        public void ShowResult() => Model.ShowNotificationResult(["测试结果"], 30, false, false);

        public void AssertTextColor(Color expected)
        {
            Dispatcher.UIThread.RunJobs();
            var text = Assert.Single(Page.GetVisualDescendants().OfType<TextBlock>(),
                block => block.IsEffectivelyVisible && block.Text == "测试结果");
            Assert.Equal(expected, Assert.IsAssignableFrom<ISolidColorBrush>(text.Foreground).Color);
            Assert.Equal(expected, Assert.IsAssignableFrom<ISolidColorBrush>(Page.FindControl<TextBlock>("StatusTextBlock")!.Foreground).Color);
            var card = text.GetVisualAncestors().OfType<Border>().First();
            var surface = Assert.IsAssignableFrom<ISolidColorBrush>(card.Background).Color;
            Assert.Equal(expected, AdaptiveBackdropResolver.SelectForeground(AdaptiveBackdropResolver.RelativeLuminance(surface)));
        }

        public void Dispose()
        {
            App.HideQuickDrawNotificationWindow();
            IAppHost.Host = _host;
            Application.Current!.RequestedThemeVariant = _theme;
            _services.Dispose();
            Model.Dispose();
            _audio.Dispose();
            GetUtilsMethod("ResetDataRootForTests").Invoke(null, null);
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }

    [AvaloniaFact]
    public void MouseDragDoesNotCountTowardThreeClicksToClose()
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), "SecRandom.QuickDrawClicks", Guid.NewGuid().ToString("N"));
        var previousHost = IAppHost.Host;
        Window? window = null;
        GetUtilsMethod("ConfigureDataRoot").Invoke(null, [dataRoot]);
        using var audio = new DrawAudioService(null!, NullLogger<DrawAudioService>.Instance);
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(new MainConfigModel()));
        using var viewModel = new QuickDrawPageViewModel(handler, null!, null!, audio,
            NullLogger<QuickDrawPageViewModel>.Instance, null!, null!, null!);
        using var provider = new ServiceCollection().AddSingleton(viewModel).BuildServiceProvider();
        try
        {
            IAppHost.Host = new TestHost(provider);
            window = new Window { Content = new QuickDrawPage(), Width = 460, Height = 320 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            window.MouseDown(new Point(100, 100), MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(new Point(120, 100), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(120, 100), MouseButton.Left, RawInputModifiers.None);
            Assert.True(window.IsVisible);

            for (var i = 0; i < 3; i++)
            {
                window.MouseDown(new Point(100, 100), MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(new Point(102, 101), RawInputModifiers.LeftMouseButton);
                window.MouseUp(new Point(102, 101), MouseButton.Left, RawInputModifiers.None);
                Assert.Equal(i < 2, window.IsVisible);
            }
        }
        finally
        {
            if (window?.IsVisible == true)
                window.Close();
            IAppHost.Host = previousHost;
            GetUtilsMethod("ResetDataRootForTests").Invoke(null, null);
            if (Directory.Exists(dataRoot))
                Directory.Delete(dataRoot, recursive: true);
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void FirstStudentFrameUsesTheSameThemeAsItsBackground(bool darkApp)
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), "SecRandom.NotificationFirstFrame", Guid.NewGuid().ToString("N"));
        var previousTheme = Application.Current!.RequestedThemeVariant;
        var previousHost = IAppHost.Host;
        Window? window = null;
        GetUtilsMethod("ConfigureDataRoot").Invoke(null, [dataRoot]);
        using var audio = new DrawAudioService(null!, NullLogger<DrawAudioService>.Instance);
        var config = new MainConfigModel();
        config.Appearance.Theme = darkApp ? ThemeMode.Dark : ThemeMode.Light;
        config.QuickDrawSettings.DefaultClass = string.Empty;
        config.QuickDrawSettings.AlgorithmId = "builtin.random";
        config.DefaultDrawSettings.AnimationColorTheme = AnimationColorThemeMode.None;
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(config));
        using var viewModel = new QuickDrawPageViewModel(handler, null!, null!, audio,
            NullLogger<QuickDrawPageViewModel>.Instance, null!, null!, null!);
        using var provider = new ServiceCollection().AddSingleton(viewModel).BuildServiceProvider();
        try
        {
            Application.Current.RequestedThemeVariant = darkApp ? ThemeVariant.Dark : ThemeVariant.Light;
            IAppHost.Host = new TestHost(provider);
            var page = new QuickDrawPage();
            window = new Window { Content = page, Width = 460, Height = 320, Opacity = 0 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            // Production prepares the theme before starting preview and revealing the window.
            var theme = AdaptiveBackdropResolver.FromAppTheme(!darkApp);
            viewModel.ApplyNotificationTheme(theme);
            var replace = typeof(QuickDrawPageViewModel).GetMethod("ReplaceResults", BindingFlags.Instance | BindingFlags.NonPublic)!;
            replace.Invoke(viewModel, new object[] { new Student[] { new() { Id = "13", Name = "首帧学生" } } });
            viewModel.IsResultVisible = true;
            window.Opacity = 1;
            Dispatcher.UIThread.RunJobs();

            var root = page.FindControl<Border>("RootBorder")!;
            Assert.Equal(theme.Surface, Assert.IsAssignableFrom<ISolidColorBrush>(root.Background).Color);
            var name = Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text?.Contains("首帧学生") == true);
            var foreground = Assert.IsAssignableFrom<ISolidColorBrush>(name.Foreground).Color;
            Assert.Equal(theme.Foreground, foreground);
            var card = Assert.Single(name.GetVisualAncestors().OfType<Border>(),
                border => border.GetVisualParent() is Grid grid && grid.Classes.Contains("result-animation-item"));
            Assert.True(card.IsEffectivelyVisible);
            var cardColor = Assert.IsAssignableFrom<ISolidColorBrush>(card.Background).Color;
            Assert.Equal(theme.CardSurface, cardColor);
            Assert.True(AdaptiveBackdropResolver.ContrastRatio(AdaptiveBackdropResolver.RelativeLuminance(cardColor), foreground)
                        >= AdaptiveBackdropResolver.MinimumContrastRatio);
        }
        finally
        {
            window?.Close();
            IAppHost.Host = previousHost;
            Application.Current.RequestedThemeVariant = previousTheme;
            GetUtilsMethod("ResetDataRootForTests").Invoke(null, null);
            if (Directory.Exists(dataRoot))
                Directory.Delete(dataRoot, recursive: true);
        }
    }

    [AvaloniaFact]
    public void CanceledNotificationReleasesEvenBeforeLoadedAndNextOpenCreatesAFreshWindow()
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), "SecRandom.QuickDrawCancel", Guid.NewGuid().ToString("N"));
        var previousHost = IAppHost.Host;
        GetUtilsMethod("ConfigureDataRoot").Invoke(null, [dataRoot]);
        using var audio = new DrawAudioService(null!, NullLogger<DrawAudioService>.Instance);
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(new MainConfigModel()));
        using var viewModel = new QuickDrawPageViewModel(handler, null!, null!, audio,
            NullLogger<QuickDrawPageViewModel>.Instance, null!, null!, null!);
        using var provider = new ServiceCollection().AddSingleton(viewModel).AddTransient<QuickDrawPage>().BuildServiceProvider();
        var create = typeof(App).GetMethod("GetOrCreateQuickDrawWindow", BindingFlags.Static | BindingFlags.NonPublic)!;
        Window GetWindow() => (Window)create.Invoke(null, null)!;
        try
        {
            IAppHost.Host = new TestHost(provider);
            var first = GetWindow();
            Assert.Same(first, GetWindow());
            var oldPage = Assert.IsType<QuickDrawPage>(first.Content);
            var oldOpacity = oldPage.FindControl<Border>("RootBorder")!.Opacity;
            App.HideQuickDrawNotificationWindow();
            Assert.Null(first.PlatformImpl);
            viewModel.NotificationOpacity = oldOpacity > 0.5 ? 25 : 90;
            Assert.Equal(oldOpacity, oldPage.FindControl<Border>("RootBorder")!.Opacity);

            var second = GetWindow();
            Assert.NotSame(first, second);
            Assert.False(second.ShowActivated);
            second.Show();
            Dispatcher.UIThread.RunJobs();
            App.HideQuickDrawNotificationWindow();
            Assert.Null(second.PlatformImpl);
        }
        finally
        {
            App.HideQuickDrawNotificationWindow();
            IAppHost.Host = previousHost;
            GetUtilsMethod("ResetDataRootForTests").Invoke(null, null);
            if (Directory.Exists(dataRoot))
                Directory.Delete(dataRoot, recursive: true);
        }
    }

    private static MethodInfo GetUtilsMethod(string name) =>
        typeof(Utils).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!;

    private sealed class TestConfigService(MainConfigModel config) : ConfigServiceBase
    {
        public override bool IsConfigExists<T>(T fallback) => true;
        public override T LoadConfig<T>(T fallback) => config is T typed ? typed : fallback;
        public override void SaveConfig<T>(T value) { }
        public override void DeleteConfig<T>(T value) { }
    }

    private sealed class TestHost(IServiceProvider services) : IHost
    {
        public IServiceProvider Services { get; } = services;
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }
}
