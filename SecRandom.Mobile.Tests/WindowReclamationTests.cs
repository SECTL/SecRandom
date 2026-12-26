using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using SecRandom.Core.Models.SubConfigs.General;
using SecRandom.Core.Views;
using SecRandom.Services.ViewEngine;

namespace SecRandom.Mobile.Tests;

public sealed class WindowReclamationTests
{
    [AvaloniaFact]
    public async Task ResidentCloseReusesUntilExpiryThenReleasesTheNamedSession()
    {
        var hosts = new DesktopViewHostProvider();
        var services = new ServiceCollection();
        services.AddSingleton<IViewHostProvider>(hosts);
        services.AddViewEngine().AddView<TestView>("test.main");
        using var provider = services.BuildServiceProvider();
        var engine = provider.GetRequiredService<IViewEngine>();
        var options = new ViewShowOptions { HostId = "test.main" };
        using var first = new WindowContext();
        var host = new DesktopWindowViewHost(first.Window, "test.main");
        hosts.RegisterHost(host);
        var handle = await engine.ShowAsync("test.main", options);
        var view = Assert.Single(host.PageStack);
        first.Window.Close();
        Assert.False(first.Window.IsVisible);
        Assert.False(handle.Completion.IsCompleted);
        Assert.Equal(1, first.SaveCount);

        await engine.ShowAsync("test.main", options);
        first.Lifetime.TryReclaimWindow();
        Assert.True(first.Window.IsVisible);
        Assert.Same(view, Assert.Single(host.PageStack));

        first.Window.Close();
        first.Lifetime.TryReclaimWindow();
        var result = await handle.Completion.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.Equal(ViewCloseReason.HostDestroyed, result.Reason);
        Assert.True(view.IsClosed);
        Assert.Null(first.Window.PlatformImpl);
        Assert.False((await hosts.GetHostAsync(options)).IsSuccess);
        Assert.Equal(2, first.SaveCount);

        using var next = new WindowContext();
        var nextHost = new DesktopWindowViewHost(next.Window, "test.main");
        hosts.RegisterHost(nextHost);
        await engine.ShowAsync("test.main", options);
        Assert.True(next.Window.IsVisible);
        Assert.NotSame(view, Assert.Single(nextHost.PageStack));
    }

    [AvaloniaFact]
    public void TemporaryHideDoesNotArmReclamationAndReopeningCancelsTheOldTimer()
    {
        using var context = new WindowContext();
        var window = context.Window;
        window.Show();
        context.Lifetime.HideForBackground();
        window.Show();
        window.Hide();
        context.Lifetime.UpdateSettings(new BasicSettingsConfig { WindowReclaimMinutes = 1 });
        context.Lifetime.TryReclaimWindow();
        Assert.NotNull(window.PlatformImpl);
        Assert.False(context.Lifetime.IsHiddenForBackground);
        window.Show();
        window.WindowState = WindowState.Minimized;
        context.Lifetime.TryReclaimWindow();
        Assert.NotNull(window.PlatformImpl);
    }

    [AvaloniaFact]
    public void DelayChangesApplyWhileHiddenAndReleaseNeverRequestsExit()
    {
        using var context = new WindowContext();
        context.Window.Show();
        context.Window.Close();
        context.Lifetime.UpdateSettings(new BasicSettingsConfig { WindowReclaimMinutes = 0 });
        context.Lifetime.TryReclaimWindow();
        Assert.NotNull(context.Window.PlatformImpl);
        context.Lifetime.UpdateSettings(new BasicSettingsConfig { BackgroundResident = false });
        context.Window.IsEnabled = false;
        context.Lifetime.TryReclaimWindow();
        Assert.NotNull(context.Window.PlatformImpl);
        context.Window.IsEnabled = true;
        context.Lifetime.TryReclaimWindow();
        Assert.Null(context.Window.PlatformImpl);
    }

    [AvaloniaFact]
    public void SettingsCloseIsImmediateAndExplicitHideWaitsForOwnedWindows()
    {
        using var first = new WindowContext(isPrimary: false);
        first.Window.Show();
        first.Window.Close();
        Assert.Null(first.Window.PlatformImpl);

        using var second = new WindowContext(isPrimary: false);
        second.Window.Show();
        var child = new Window();
        child.Show(second.Window);
        Assert.Contains(child, second.Window.OwnedWindows);
        second.Lifetime.HideForBackground();
        second.Lifetime.TryReclaimWindow();
        Assert.NotNull(second.Window.PlatformImpl);
        child.Close();
        second.Lifetime.TryReclaimWindow();
        Assert.Null(second.Window.PlatformImpl);
    }

    [AvaloniaFact]
    public async Task ModalViewKeepsHiddenHostAliveUntilDismissed()
    {
        using var context = new WindowContext();
        var host = new DesktopWindowViewHost(context.Window, "test.modal");
        var modal = new TestView();
        await host.ShowModalAsync(modal);
        context.Window.Close();
        context.Lifetime.TryReclaimWindow();
        Assert.NotNull(context.Window.PlatformImpl);
        Assert.Same(modal, host.ActiveModalView);

        await host.CloseAsync(modal);
        context.Lifetime.TryReclaimWindow();
        Assert.Null(context.Window.PlatformImpl);
    }

    [AvaloniaFact]
    public async Task DesktopShellRestoresThePreviousPageAndDetachesClosedViews()
    {
        using var context = new WindowContext(isPrimary: false);
        var host = new DesktopWindowViewHost(context.Window, DesktopViewIds.Settings);
        var first = new TestView();
        var next = new TestView();
        await host.ShowPageAsync(first);
        await host.ShowPageAsync(next);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(context.Window, TopLevel.GetTopLevel(next));
        await host.CloseAsync(next);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(TopLevel.GetTopLevel(next));
        Assert.Same(context.Window, TopLevel.GetTopLevel(first));
        await host.DestroyAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(TopLevel.GetTopLevel(first));
    }

    [AvaloniaFact]
    public void SettingsReleaseAfterLosingFocusIsCancelledWhenReactivated()
    {
        using var settings = new WindowContext(isPrimary: false);
        using var main = new WindowContext();
        main.Window.ShowActivated = false;
        main.Window.Show();
        settings.Window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.True(settings.Window.IsActive);
        Assert.False(main.Window.IsActive);
        main.Lifetime.TryReclaimWindow();
        Assert.True(main.Window.IsVisible);

        // 无头平台只给新窗口发激活通知，需要补发旧窗口的失活通知。
        var platform = settings.Window.PlatformImpl!;
        var deactivate = Assert.IsType<Action>(platform.GetType().GetProperty("Deactivated")!.GetValue(platform));
        deactivate();
        Assert.False(settings.Window.IsActive);
        Assert.True(settings.Window.IsVisible);
        Assert.False(settings.Lifetime.IsHiddenForBackground);
        settings.Window.Activate();
        Dispatcher.UIThread.RunJobs();
        Assert.True(settings.Window.IsActive);
        settings.Lifetime.TryReclaimWindow();
        Assert.True(settings.Window.IsVisible);
        Assert.Equal(0, settings.SaveCount);

        deactivate();
        settings.Lifetime.TryReclaimWindow();
        Assert.Null(settings.Window.PlatformImpl);
        Assert.Equal(1, settings.SaveCount);
        Assert.True(main.Window.IsVisible);
    }

    [AvaloniaFact]
    public void MinimizedSettingsRespectLiveDelayAndTemporaryHides()
    {
        using var settings = new WindowContext(isPrimary: false);
        var window = settings.Window;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.WindowState = WindowState.Minimized;
        window.Hide();
        settings.Lifetime.TryReclaimWindow();
        Assert.NotNull(window.PlatformImpl);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.WindowState = WindowState.Minimized;
        settings.Lifetime.UpdateSettings(new BasicSettingsConfig { WindowReclaimMinutes = 0 });
        settings.Lifetime.TryReclaimWindow();
        Assert.NotNull(window.PlatformImpl);

        settings.Lifetime.UpdateSettings(new BasicSettingsConfig { WindowReclaimMinutes = 1 });
        settings.Lifetime.TryReclaimWindow();
        Assert.Null(window.PlatformImpl);
        Assert.Equal(1, settings.SaveCount);
    }

    [AvaloniaFact]
    public void TemporaryPlaybackWindowCanCloseWithoutChangingSavedSizeOrRequestingExit()
    {
        using var context = new WindowContext();
        context.Lifetime.UpdateSettings(new BasicSettingsConfig { BackgroundResident = false });
        context.Window.Show();
        context.Lifetime.CloseForRelease();
        Assert.Null(context.Window.PlatformImpl);
        Assert.Equal(0, context.SaveCount);
    }

    private sealed class TestView : ViewBase;

    private sealed class WindowContext : IDisposable
    {
        public Window Window { get; } = new();
        public DesktopWindowLifetime Lifetime { get; }
        public int SaveCount { get; private set; }

        public WindowContext(bool isPrimary = true)
        {
            Lifetime = new DesktopWindowLifetime(Window, isPrimary, new BasicSettingsConfig(), () => SaveCount++);
        }

        public void Dispose()
        {
            if (Window.PlatformImpl is not null)
                Lifetime.CloseForRelease();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
