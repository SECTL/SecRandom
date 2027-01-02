using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Platforms.Abstractions;
using SecRandom.Services.Notification;
using SecRandom.Views;
using SecRandom.Views.Fullscreen;
using SecRandom.Views.SettingsPages.Notification;
using SecRandom.Views.SettingsPages.Picking;

namespace SecRandom.Mobile.Tests;

public sealed class FullscreenNotificationBackgroundTests
{
    [AvaloniaFact]
    public async Task ImageWallCanDecodeEveryBundledPreviewPhoto()
    {
        var pool = ResultPresentationPreview.Samples();
        Assert.NotEmpty(pool);
        foreach (var item in pool)
        {
            using var photo = await ResultPhoto.LoadAsync(item.ImagePath, 512, false, TestContext.Current.CancellationToken);
            Assert.NotNull(photo);
        }
    }

    [AvaloniaTheory]
    [InlineData(FullscreenAnimationStyle.Direct)]
    [InlineData(FullscreenAnimationStyle.Typewriter)]
    [InlineData(FullscreenAnimationStyle.Grid)]
    [InlineData(FullscreenAnimationStyle.Advanced)] // No theme selected.
    public void TextNotificationsOpenOnlyForCommittedResults(FullscreenAnimationStyle style)
    {
        var config = new MainConfigModel();
        config.NotificationSettings.Fullscreen.AnimationStyle = style;
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(config));
        var presenter = new FullscreenNotificationPresenter(handler, NullLogger<FullscreenNotificationPresenter>.Instance);
        var kind = NotificationSettingsType.RollCall;
        var seed = new FullscreenPresentationSeed(kind, [new FullscreenResultItem("Candidate")], 1, 1);
        var result = new FullscreenResultSnapshot(kind, [new FullscreenResultItem("Winner")], seed.FrozenPool,
            1, 0, null, null, null, DateTimeOffset.UtcNow, "{result}", false, null);
        var opened = new List<FullscreenNotificationWindow>();
        using var subscription = Window.WindowOpenedEvent.AddClassHandler<FullscreenNotificationWindow>(
            (window, _) => opened.Add(window));
        try
        {
            presenter.Begin(kind, seed);
            Assert.True(presenter.HasActiveSession);
            presenter.Cancel(kind);
            Assert.False(presenter.HasActiveSession);
            presenter.Complete(kind, result);
            Assert.Empty(opened);

            presenter.Begin(kind, seed);
            presenter.Complete(NotificationSettingsType.QuickDraw, result with { Kind = NotificationSettingsType.QuickDraw });
            Assert.Empty(opened);
            presenter.Complete(kind, result, autoCloseSecondsOverride: 0);
            var window = Assert.Single(opened);
            var host = window.FindControl<Panel>("ResultHost")!;
            Assert.True(host.IsVisible);
            var block = Assert.IsType<TextBlock>(Assert.Single(host.Children));
            Assert.Equal("Winner", string.Concat(block.Inlines!.OfType<Run>().Select(run => run.Text)));
        }
        finally { presenter.Cancel(kind); }
    }

    [AvaloniaFact]
    public async Task ImageWallAndSelectedThemeOpenBeforeResultsAreCommitted()
    {
        using var fixture = new AnimationFixture();
        var presenter = new FullscreenNotificationPresenter(fixture.Handler, NullLogger<FullscreenNotificationPresenter>.Instance);
        var kind = NotificationSettingsType.RollCall;
        var pool = ResultPresentationPreview.Samples();
        var seed = FullscreenNotificationComposer.CreateSeed(kind, pool, pool.Length, pool.Length, null);
        var opened = new List<FullscreenNotificationWindow>();
        using var subscription = Window.WindowOpenedEvent.AddClassHandler<FullscreenNotificationWindow>(
            (window, _) => opened.Add(window));
        try
        {
            var settings = fixture.Handler.Data.NotificationSettings.Fullscreen;
            var themeId = settings.AnimationThemeId;
            settings.AnimationThemeId = "";
            presenter.Begin(kind, seed with { Content = ResultContent.Image });
            var wall = Assert.Single(opened);
            var layers = wall.FindControl<Panel>("RootPanel")!.Children;
            var imageWall = Assert.Single(layers.OfType<FullscreenImageWall>());
            Assert.True(layers.IndexOf(imageWall) < layers.IndexOf(wall.FindControl<Panel>("CountdownOverlay")!));
            wall.StartCountdown(3);
            Assert.True(wall.FindControl<Border>("EdgeTop")!.IsEffectivelyVisible);
            Assert.Empty(fixture.Sessions);
            presenter.Cancel(kind);
            Assert.True(wall.IsClosed);

            settings.AnimationThemeId = themeId;
            presenter.Begin(kind, seed);
            Assert.Equal(2, opened.Count);
            var themed = opened[1];
            Assert.Null(themed.FindControl<Control>("IdlePanel"));
            for (var i = 0; i < 100 && fixture.Sessions.Count == 0; i++) await Task.Delay(20);
            var session = Assert.Single(fixture.Sessions);
            Assert.Empty(session.Results);
            themed.Close();
            Assert.True(session.Disposed);
            presenter.Complete(kind, FullscreenNotificationComposer.CreatePreviewSnapshot(kind, [pool[0]], pool));
            Assert.Equal(2, opened.Count);
        }
        finally { presenter.Cancel(kind); }
    }

    [AvaloniaFact]
    public async Task AdvancedWithoutRuntimeShowsCommittedResultAndCuesVoiceOnce()
    {
        var config = new MainConfigModel();
        config.NotificationSettings.Fullscreen.AnimationStyle = FullscreenAnimationStyle.Advanced;
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(config));
        var seed = new FullscreenPresentationSeed(NotificationSettingsType.RollCall,
            [new FullscreenResultItem("Candidate")], 1, 1);
        var snapshot = new FullscreenResultSnapshot(seed.Kind, [new FullscreenResultItem("Winner")],
            seed.FrozenPool, 1, 0, null, null, null, DateTimeOffset.UtcNow, "Prefix {result}", true, null);
        var window = new FullscreenNotificationWindow(handler, seed.Kind);
        var cues = 0;
        try
        {
            window.BeginIdle(seed);
            window.Show();
            Assert.Null(window.FindControl<Control>("IdlePanel"));
            await window.PlayAsync(snapshot, FullscreenAnimationStyle.Advanced, 2500, CancellationToken.None,
                () => cues++);

            var host = window.FindControl<Panel>("ResultHost")!;
            Assert.True(host.IsVisible);
            var block = Assert.IsType<TextBlock>(Assert.Single(host.Children));
            var text = string.Concat(block.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text));
            Assert.Equal("Winner", text);
            Assert.Equal(1, cues);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SwitchingBackgroundModesKeepsTheirOpacitySeparateFromTheContent()
    {
        var config = new MainConfigModel();
        var settings = config.NotificationSettings.Fullscreen;
        settings.ThemeBackgroundOpacity = 70;
        var handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(config));
        var seed = new FullscreenPresentationSeed(NotificationSettingsType.RollCall, [], 0, 0);
        var window = new FullscreenNotificationWindow(handler, seed.Kind);

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            ISolidColorBrush Apply(FullscreenBackgroundMode mode)
            {
                settings.BackgroundMode = mode;
                window.BeginIdle(seed);
                return Assert.IsAssignableFrom<ISolidColorBrush>(
                    window.FindControl<Border>("FallbackBackground")!.Background);
            }

            Assert.Equal(0.70, Apply(FullscreenBackgroundMode.Theme).Opacity, 3);
            Assert.Equal(1, Apply(FullscreenBackgroundMode.Image).Opacity);
            Assert.Equal(1, window.FindControl<Border>("RootBorder")!.Opacity);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FullscreenCountdownSwitchesIndicatorsAndStillExpiresWhenHidden()
    {
        using var fixture = new AnimationFixture();
        var settings = fixture.Handler.Data.NotificationSettings.Fullscreen;
        using var stage = new FullscreenNotificationStage(fixture.Handler);
        var badge = stage.FindControl<Border>("CountdownBadge")!;
        var edges = new[] { "EdgeTop", "EdgeBottom", "EdgeLeft", "EdgeRight" }
            .Select(name => stage.FindControl<Border>(name)!).ToArray();
        var elapsed = 0;
        stage.StartCountdown(1, () => elapsed++);
        Assert.All(edges, edge => Assert.True(edge.IsVisible));
        Assert.False(badge.IsVisible);
        settings.CountdownStyle = (int)NotificationCountdownStyle.Text;
        stage.StartCountdown(4, () => elapsed++);
        Assert.True(badge.IsVisible);
        Assert.All(edges, edge => Assert.False(edge.IsVisible));
        Assert.Equal(string.Format(Langs.Fullscreen.Resources.Fullscreen_RemainingCountdown, 4),
            stage.FindControl<TextBlock>("CountdownText")!.Text);
        settings.CountdownStyle = (int)NotificationCountdownStyle.Hidden;
        stage.StartCountdown(1, () => elapsed++);
        Assert.False(badge.IsVisible);
        Assert.All(edges, edge => Assert.False(edge.IsVisible));
        await Task.Delay(150);
        Assert.Equal(0, elapsed);
        for (var i = 0; i < 100 && elapsed == 0; i++) await Task.Delay(20);
        Assert.Equal(1, elapsed);
        settings.CountdownStyle = (int)NotificationCountdownStyle.Text;
        stage.StartCountdown(0, () => elapsed++);
        Assert.False(badge.IsVisible);
        Assert.Equal(1, elapsed);
    }

    [AvaloniaFact]
    public async Task AdvancedKeepsFinalThemeUntilClosedAndFallsBackOnLateFailure()
    {
        using var fixture = new AnimationFixture();
        var pool = ResultPresentationPreview.Samples();
        var kind = NotificationSettingsType.RollCall;
        var seed = FullscreenNotificationComposer.CreateSeed(kind, pool, pool.Length, pool.Length, null);
        var result = FullscreenNotificationComposer.CreatePreviewSnapshot(kind, [pool[0]], pool);
        var window = new FullscreenNotificationWindow(fixture.Handler, kind);
        var cues = 0;
        try
        {
            window.BeginIdle(seed);
            window.Show();
            await window.PlayAsync(result, FullscreenAnimationStyle.Advanced, 2500, CancellationToken.None, () => cues++);
            var first = Assert.Single(fixture.Sessions);
            Assert.Null(first.Scene.Preview);
            Assert.Equal([result.Results[0].DisplayText], first.Results);
            Assert.Equal(1, cues);
            window.StartCountdown(0);
            var host = window.FindControl<Panel>("ResultHost")!;
            Assert.False(host.IsVisible);
            Assert.False(first.Disposed);
            window.StartCountdown(4);
            Assert.Equal(4, first.Seconds);
            Assert.Equal(string.Empty, first.Format);
            var settings = fixture.Handler.Data.NotificationSettings.Fullscreen;
            settings.CountdownStyle = (int)NotificationCountdownStyle.Text;
            window.StartCountdown(5);
            Assert.Equal(5, first.Seconds);
            Assert.Equal(Langs.Fullscreen.Resources.Fullscreen_RemainingCountdown, first.Format);
            first.Failed();
            Assert.True(first.Disposed);
            Assert.True(window.FindControl<Border>("CountdownBadge")!.IsVisible);
            Assert.False(window.FindControl<Border>("EdgeTop")!.IsVisible);
            Assert.True(host.IsVisible);
            Assert.Equal(1, cues);

            window.BeginIdle(seed);
            await window.PlayAsync(result, FullscreenAnimationStyle.Advanced, 2500, CancellationToken.None);
            var second = fixture.Sessions.Last();
            Assert.NotSame(first, second);
            Assert.False(host.IsVisible);
            window.Close();
            Assert.True(second.Disposed);
        }
        finally { if (!window.IsClosed) window.Close(); }
    }

    [AvaloniaFact]
    public async Task RetainedThemeClosesOnEscapeTriplePressAndCountdown()
    {
        using var fixture = new AnimationFixture();
        var kind = NotificationSettingsType.RollCall;
        var pool = ResultPresentationPreview.Samples();
        var seed = FullscreenNotificationComposer.CreateSeed(kind, pool, pool.Length, pool.Length, null);
        var result = FullscreenNotificationComposer.CreatePreviewSnapshot(kind, [pool[0]], pool);
        foreach (var action in new[] { "escape", "press", "countdown" })
        {
            var window = new FullscreenNotificationWindow(fixture.Handler, kind);
            try
            {
                window.BeginIdle(seed);
                window.Show();
                await window.PlayAsync(result, FullscreenAnimationStyle.Advanced, 2500, CancellationToken.None);
                var session = fixture.Sessions.Last();
                fixture.Handler.Data.NotificationSettings.Fullscreen.CountdownStyle = (int)NotificationCountdownStyle.Hidden;
                window.StartCountdown(action == "countdown" ? 1 : 0);
                Assert.Equal(0, session.Seconds);
                Assert.False(window.FindControl<Border>("CountdownBadge")!.IsVisible);
                Assert.False(window.FindControl<Border>("EdgeTop")!.IsVisible);
                Assert.False(session.Disposed);
                switch (action)
                {
                    case "escape": session.Escape(); break;
                    case "press":
                        session.Press();
                        session.Press();
                        Assert.False(window.IsClosed);
                        session.Press();
                        break;
                    default:
                        await Task.Delay(150);
                        Assert.False(window.IsClosed);
                        Assert.False(window.FindControl<Panel>("ResultHost")!.IsVisible);
                        break;
                }
                for (var i = 0; i < 100 && !window.IsClosed; i++) await Task.Delay(20);
                Assert.True(window.IsClosed);
                Assert.True(session.Disposed);
            }
            finally { if (!window.IsClosed) window.Close(); }
        }
    }

    [AvaloniaFact]
    public async Task MixedResultsKeepThemeAndOverlayLocalAvatarsUntilNextRound()
    {
        using var fixture = new AnimationFixture();
        var kind = NotificationSettingsType.RollCall;
        ResultPresentation.Set(fixture.Handler.Data, kind, ResultContent.Image | ResultContent.Name, fullscreen: true);
        var pool = ResultPresentationPreview.Samples();
        var seed = FullscreenNotificationComposer.CreateSeed(kind, pool, pool.Length, pool.Length, null);
        var result = FullscreenNotificationComposer.CreatePreviewSnapshot(kind, pool[..2], pool);
        var window = new FullscreenNotificationWindow(fixture.Handler, kind);
        try
        {
            window.BeginIdle(seed);
            window.Show();
            await window.PlayAsync(result, FullscreenAnimationStyle.Advanced, 2500, CancellationToken.None);
            var session = Assert.Single(fixture.Sessions);
            Assert.True(session.Disposed);
            Assert.Null(session.Scene.Preview);
            Assert.NotNull(session.Scene.CaptureFinalFrame);
            Assert.Equal(result.Results.Select(item => item.DisplayText), session.Results);
            var frame = window.FindControl<Image>("ThemeFrame")!;
            var avatars = window.FindControl<Panel>("ThemeAvatars")!;
            Assert.NotNull(frame.Source);
            Assert.True(frame.IsVisible);
            Assert.Equal(2, avatars.Children.Count);
            Assert.False(window.FindControl<Panel>("ResultHost")!.IsVisible);
            window.BeginIdle(seed);
            Assert.Null(frame.Source);
            Assert.Empty(avatars.Children);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FailedPreviewRestoresNativeColorsAndHeaderAfterFirstFrame()
    {
        using var fixture = new AnimationFixture { FailAfterFrame = true };
        var settings = fixture.Handler.Data.NotificationSettings.Fullscreen;
        settings.BackgroundMode = FullscreenBackgroundMode.Solid;
        settings.BackgroundColor = Colors.White;
        var kind = NotificationSettingsType.RollCall;
        var pool = ResultPresentationPreview.Samples();
        using var stage = new FullscreenNotificationStage(fixture.Handler);
        stage.BeginIdle(FullscreenNotificationComposer.CreateSeed(kind, pool, pool.Length, pool.Length, null));
        var hint = stage.FindControl<TextBlock>("CloseHintText")!;
        var before = Assert.IsAssignableFrom<ISolidColorBrush>(hint.Foreground).Color;
        var result = FullscreenNotificationComposer.CreatePreviewSnapshot(kind, [pool[0]], pool);
        await stage.PlayAsync(result, FullscreenAnimationStyle.Advanced, 1000, CancellationToken.None);
        Assert.True(Assert.Single(fixture.Sessions).Disposed);
        Assert.Null(stage.FindControl<Image>("ThemeFrame")!.Source);
        Assert.True(stage.FindControl<Panel>("ResultHost")!.IsVisible);
        Assert.True(stage.FindControl<TextBlock>("KindText")!.IsVisible);
        Assert.Equal(before, Assert.IsAssignableFrom<ISolidColorBrush>(hint.Foreground).Color);
    }

    [AvaloniaFact]
    public async Task FlyoutPreviewUsesFullscreenStageForDirectCaptionGridImageAndInstalledPack()
    {
        using var fixture = new AnimationFixture();
        var settings = fixture.Handler.Data.NotificationSettings.Fullscreen;
        settings.AnimationStyle = FullscreenAnimationStyle.Direct;
        settings.BackgroundMode = FullscreenBackgroundMode.Solid;
        settings.BackgroundColor = Colors.Coral;
        var page = new FullscreenNotificationSettingsPage();
        var preview = page.FindControl<ResultPresentationPreview>("S_Fullscreen_Preview")!;
        var window = new Window { Width = 870, Height = 760, Content = page };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(page.FindControl<Control>("S_Fullscreen_DisplayContent_Follow")!, preview.GetVisualAncestors());
            var flyout = Assert.IsType<Flyout>(preview.Flyout);
            var panel = Assert.IsType<StackPanel>(flyout.Content);
            Assert.Empty(panel.GetVisualDescendants().OfType<FullscreenNotificationStage>());
            flyout.ShowAt(preview);
            Dispatcher.UIThread.RunJobs();
            async Task<FullscreenNotificationStage> Next(FullscreenNotificationStage? previous = null)
            {
                for (var i = 0; i < 100; i++)
                {
                    var stage = panel.GetVisualDescendants().OfType<FullscreenNotificationStage>().SingleOrDefault();
                    if (stage is not null && stage != previous)
                    {
                        window.UpdateLayout();
                        return stage;
                    }
                    await Task.Delay(20);
                }
                throw new TimeoutException("Flyout stage did not refresh");
            }
            static string Text(FullscreenNotificationStage stage) => string.Concat(Assert.IsType<TextBlock>(
                Assert.Single(stage.FindControl<Panel>("ResultHost")!.Children)).Inlines!.OfType<Run>().Select(run => run.Text));

            var direct = await Next();
            var sample = ResultPresentationPreview.Samples()[0].Name!;
            Assert.Equal(sample, Text(direct));
            Assert.Equal(Colors.Coral, Assert.IsAssignableFrom<ISolidColorBrush>(
                direct.FindControl<Border>("FallbackBackground")!.Background).Color);
            Assert.Contains(direct.GetVisualAncestors().OfType<Viewbox>(), view => view.Stretch == Stretch.Uniform);
            settings.AnimationStyle = FullscreenAnimationStyle.Typewriter;
            var caption = await Next(direct);
            Assert.Equal(FullscreenNotificationComposer.FallbackTemplate.Replace("{result}", sample), Text(caption));
            Assert.True(direct.IsClosed);
            settings.AnimationStyle = FullscreenAnimationStyle.Grid;
            var grid = await Next(caption);
            Assert.True(grid.FindControl<Panel>("AnimationHost")!.IsVisible);
            settings.AnimationStyle = FullscreenAnimationStyle.Advanced;
            var name = page.Presentation.Options.Single(option => option.Value == ResultContent.Name);
            var image = page.Presentation.Options.Single(option => option.Value == ResultContent.Image);
            page.Presentation.Selected.Add(image);
            page.Presentation.Selected.Remove(name);
            var wall = await Next(grid);
            Assert.Equal(ResultContent.Image, ResultPresentation.Resolve(fixture.Handler.Data, NotificationSettingsType.RollCall, fullscreen: true));
            Assert.Single(wall.FindControl<Panel>("RootPanel")!.Children.OfType<FullscreenImageWall>());
            Assert.Empty(fixture.Sessions);
            page.Presentation.Selected.Add(name);
            page.Presentation.Selected.Remove(image);
            page.FindControl<ComboBox>("CountdownStylePicker")!.SelectedIndex = 1;
            var advanced = await Next(wall);
            for (var i = 0; i < 100 && fixture.Sessions.LastOrDefault()?.Disposed != true; i++) await Task.Delay(20);
            var session = Assert.Single(fixture.Sessions);
            Assert.Equal("aurora", session.Scene.Renderer);
            Assert.NotNull(session.Scene.Preview);
            Assert.Equal([sample], session.Results);
            Assert.True(session.Disposed);
            Assert.False(advanced.FindControl<Panel>("ResultHost")!.IsVisible);
            Assert.NotNull(advanced.FindControl<Image>("ThemeFrame")!.Source);
            Assert.True(advanced.FindControl<Border>("CountdownBadge")!.IsVisible);
            var count = panel.GetVisualDescendants().OfType<ComboBox>().Single();
            count.SelectedItem = 4;
            var multiple = await Next(advanced);
            for (var i = 0; i < 100 && fixture.Sessions.Count < 2; i++) await Task.Delay(20);
            Assert.Equal(4, fixture.Sessions.Last().Results.Length);
            Assert.NotNull(multiple.FindControl<Image>("ThemeFrame")!.Source);
            var replay = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                Equals(button.Content, SecRandom.Langs.SettingsPages.Notification.Resources.C_PreviewReplay));
            replay.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var repeated = await Next(multiple);
            for (var i = 0; i < 100 && fixture.Sessions.Count < 3; i++) await Task.Delay(20);
            Assert.Equal(3, fixture.Sessions.Count);
            Assert.Equal(4, fixture.Sessions.Last().Results.Length);
            Assert.NotNull(repeated.FindControl<Image>("ThemeFrame")!.Source);
            count.SelectedItem = 1;
            settings.AnimationThemeId = "";
            var fallback = await Next(repeated);
            Assert.Equal(sample, Text(fallback));
            Assert.Equal(3, fixture.Sessions.Count);
            settings.AnimationStyle = FullscreenAnimationStyle.Grid;
            flyout.Hide();
            Dispatcher.UIThread.RunJobs();
            Assert.True(fallback.IsClosed);
            page.Presentation.Following = true;
            await Task.Delay(180);
            Assert.True(preview.IsEffectivelyVisible);
            Assert.Empty(panel.GetVisualDescendants().OfType<FullscreenNotificationStage>());
            flyout.ShowAt(preview);
            var reopened = await Next();
            Assert.True(reopened.FindControl<Panel>("AnimationHost")!.IsVisible);
            window.Content = null;
            Dispatcher.UIThread.RunJobs();
            Assert.True(reopened.IsClosed);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void FullscreenTrialOnlyStartsFromTheFlyoutAndUsesItsSampleCount()
    {
        using var fixture = new AnimationFixture();
        var settings = fixture.Handler.Data.NotificationSettings.Fullscreen;
        settings.AnimationStyle = FullscreenAnimationStyle.Direct;
        settings.ContentOverride = new ResultContentOverride(true, ResultContent.Number);
        var preview = new ResultPresentationPreview { FullscreenOnly = true };
        var window = new Window { Width = 800, Height = 600, Content = preview };
        var opened = new List<FullscreenNotificationWindow>();
        using var subscription = Window.WindowOpenedEvent.AddClassHandler<FullscreenNotificationWindow>(
            (screen, _) => opened.Add(screen));
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var flyout = Assert.IsType<Flyout>(preview.Flyout);
            flyout.ShowAt(preview);
            Dispatcher.UIThread.RunJobs();
            var panel = Assert.IsType<StackPanel>(flyout.Content);
            var stage = Assert.Single(panel.GetVisualDescendants().OfType<FullscreenNotificationStage>());
            Assert.Single(panel.GetVisualDescendants().OfType<ComboBox>()).SelectedItem = 2;
            Assert.Empty(opened);
            panel.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PreviewFullscreen")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(flyout.IsOpen);
            Assert.True(stage.IsClosed);
            var result = Assert.Single(opened).FindControl<Panel>("ResultHost")!;
            var text = Assert.IsType<TextBlock>(Assert.Single(result.Children));
            var numbers = text.Inlines!.OfType<Run>().Select(run => run.Text).Where(value => int.TryParse(value, out _));
            Assert.Equal(["01", "02"], numbers);
        }
        finally
        {
            foreach (var screen in opened) screen.Close();
            window.Close();
        }
    }

    private sealed class AnimationFixture : IFullscreenAnimationRuntime, IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("sr-notification-");
        private readonly IHost? _previous = IAppHost.Host;
        private readonly IHost _host;
        public MainConfigHandler Handler { get; }
        public List<AnimationSession> Sessions { get; } = [];
        public bool FailAfterFrame { get; init; }

        public AnimationFixture()
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "SecRandom.sln"))) root = root.Parent;
            using var file = File.OpenRead(Path.Combine(root!.FullName, "scripts", "FullscreenThemes", "aurora.sranim"));
            var package = FullscreenThemeService.Inspect(file);
            var themes = new FullscreenThemeService(NullLogger<FullscreenThemeService>.Instance, _directory.FullName, name => name);
            themes.Install(package, false);
            var config = new MainConfigModel();
            config.NotificationSettings.Fullscreen.AnimationStyle = FullscreenAnimationStyle.Advanced;
            config.NotificationSettings.Fullscreen.AnimationThemeId = package.Themes[0].Id;
            config.NotificationSettings.Fullscreen.ContentOverride = new ResultContentOverride(true, ResultContent.Name);
            Handler = new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, new TestConfigService(config));
            _host = new HostBuilder().ConfigureServices(services => services.AddSingleton(Handler)
                .AddSingleton(themes).AddSingleton<IFullscreenAnimationRuntime>(this)
                .AddSingleton<FullscreenNotificationPresenter>()).Build();
            IAppHost.Host = _host;
        }

        public Task<IFullscreenAnimationSession> OpenAsync(PlatformWindowHandle parent, FullscreenAnimationScene scene,
            Action onEscape, Action onPress, Action onFailure, CancellationToken cancellationToken,
            IFullscreenAnimationHost? host = null)
        {
            var session = new AnimationSession(scene, onFailure, FailAfterFrame) { Escape = onEscape, Press = onPress };
            Sessions.Add(session);
            return Task.FromResult<IFullscreenAnimationSession>(session);
        }

        public void Dispose()
        {
            IAppHost.Host = _previous;
            _host.Dispose();
            _directory.Delete(true);
        }
    }

    private sealed class AnimationSession(FullscreenAnimationScene scene, Action failed, bool failAfterFrame) : IFullscreenAnimationSession
    {
        public FullscreenAnimationScene Scene => scene;
        public Action Failed => failed;
        public required Action Escape { get; init; }
        public required Action Press { get; init; }
        public bool Disposed { get; private set; }
        public int Seconds { get; private set; } = -1;
        public string? Format { get; private set; }
        public string[] Results { get; private set; } = [];
        public void Dispose() => Disposed = true;
        public void Resize() { }
        public Task SetCountdownAsync(int seconds, string format)
        {
            Seconds = seconds;
            Format = format;
            return Task.CompletedTask;
        }
        public Task RevealAsync(string[] results, int milliseconds, string remaining, CancellationToken cancellationToken)
        {
            Results = results;
            if ((scene.Preview?.PresentFrame ?? scene.CaptureFinalFrame) is { } present)
            {
                using var image = AssetLoader.Open(new Uri("avares://SecRandom/Assets/ResultSamples/01.jpg"));
                using var stream = new MemoryStream();
                image.CopyTo(stream);
                present(stream.ToArray());
                if (failAfterFrame) throw new InvalidOperationException("Interrupted after first frame");
            }
            return Task.CompletedTask;
        }
    }

    private sealed class TestConfigService(MainConfigModel config) : ConfigServiceBase
    {
        public override bool IsConfigExists<T>(T fallback) => true;
        public override T LoadConfig<T>(T fallback) => config is T typed ? typed : fallback;
        public override void SaveConfig<T>(T value) { }
        public override void DeleteConfig<T>(T value) { }
    }
}
