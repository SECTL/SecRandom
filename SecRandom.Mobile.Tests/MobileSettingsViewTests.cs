using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using Avalonia.Headless.XUnit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Attributes;
using SecRandom.Core.Enums.Configs;
using SecRandom.Services.Security;
using SecRandom.Core.Icons;
using SecRandom.Core.Models.Guide;
using SecRandom.Core.Models.SubConfigs.General;
using SecRandom.Core.Services;
using SecRandom.Core.Views;
using SecRandom.Mobile;
using SecRandom.Platforms;
using SecRandom.Platforms.Abstractions;
using SecRandom.Services.Mobile;
using SecRandom.Services.ViewEngine;
using SecRandom.ViewModels;
using SecRandom.Views;
using SecRandom.Views.Mobile;

namespace SecRandom.Mobile.Tests;

public sealed class MobileSettingsViewTests
{
    private static readonly SemaphoreSlim HostGate = new(1, 1);

    [AvaloniaFact]
    public async Task SettingsUsesTheSharedDesktopLayout()
    {
        await HostGate.WaitAsync();
        ServiceProvider? provider = null;
        ViewHostControl? viewHost = null;
        try
        {
            provider = CreateProvider();
            IAppHost.Host = new TestHost(provider);
            viewHost = new ViewHostControl("mobile.settings.test");
            provider.GetRequiredService<SingleViewHostProvider>().Attach(viewHost);
            var navigator = provider.GetRequiredService<IMobileSettingsNavigator>();

            await navigator.OpenAsync();

            var settings = Assert.IsType<SettingsView>(Assert.Single(viewHost.PageStack));
            Assert.NotNull(settings.FindControl<FluentAvalonia.UI.Controls.FANavigationView>("NavigationView"));
            Assert.True(navigator.IsOpen);

            Assert.True(await viewHost.CloseActiveViewAsync());
            Assert.False(navigator.IsOpen);
            Assert.Empty(viewHost.PageStack);
        }
        finally
        {
            if (viewHost is not null)
                await viewHost.DestroyAsync();
            IAppHost.Host = null;
            provider?.Dispose();
            HostGate.Release();
        }
    }

    [AvaloniaFact]
    public async Task SettingsNavigatorClosesTheIndependentView()
    {
        await HostGate.WaitAsync();
        ServiceProvider? provider = null;
        ViewHostControl? viewHost = null;
        try
        {
            provider = CreateProvider();
            IAppHost.Host = new TestHost(provider);
            viewHost = new ViewHostControl("mobile.settings.home.test");
            provider.GetRequiredService<SingleViewHostProvider>().Attach(viewHost);
            var navigator = provider.GetRequiredService<IMobileSettingsNavigator>();

            await navigator.OpenAsync();
            var settings = Assert.IsType<SettingsView>(Assert.Single(viewHost.PageStack));
            var completion = new TaskCompletionSource<ViewCloseReason>(TaskCreationOptions.RunContinuationsAsynchronously);
            settings.Closed += (_, args) => completion.TrySetResult(args.CloseResult.Reason);

            await navigator.CloseAsync();

            Assert.Equal(ViewCloseReason.User, await completion.Task.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.False(navigator.IsOpen);
            Assert.Empty(viewHost.PageStack);
        }
        finally
        {
            if (viewHost is not null)
                await viewHost.DestroyAsync();
            IAppHost.Host = null;
            provider?.Dispose();
            HostGate.Release();
        }
    }

    [AvaloniaFact]
    public async Task DesktopSettingsWaitsForDrawerThenReleasesTheSharedViewAndCanReopen()
    {
        var services = new ServiceCollection();
        var hosts = new DesktopViewHostProvider();
        services.AddLogging();
        services.AddTransient<SettingsViewModel>();
        services.AddSingleton<IPlatformServiceRoot>(PlatformServiceRootStub.Instance);
        services.AddSingleton<IGuideService, NoopGuideService>();
        services.AddSingleton<IViewHostProvider>(hosts);
        services.AddViewEngine().AddView<SettingsView>(DesktopViewIds.Settings);
        using var provider = services.BuildServiceProvider();
        var options = new ViewShowOptions { HostId = DesktopViewIds.Settings };
        await HostGate.WaitAsync(TestContext.Current.CancellationToken);
        var previousHost = IAppHost.Host;
        Window? window = null;
        try
        {
            IAppHost.Host = new TestHost(provider);
            window = new Window();
            var lifetime = new DesktopWindowLifetime(window, false, new BasicSettingsConfig(), () => { });
            var host = new DesktopWindowViewHost(window, DesktopViewIds.Settings);
            hosts.RegisterHost(host);
            var engine = provider.GetRequiredService<IViewEngine>();
            var session = await engine.ShowAsync(DesktopViewIds.Settings, options);
            Dispatcher.UIThread.RunJobs();
            var settings = Assert.IsType<SettingsView>(Assert.Single(host.PageStack));
            Assert.Same(window, TopLevel.GetTopLevel(settings));
            Assert.True(settings.Bounds.Width > 0 && settings.Bounds.Height > 0);
            Assert.Null(settings.FindAncestorOfType<NavigationPage>());
            settings.OpenDrawer(new UserControl());
            window.WindowState = WindowState.Minimized;
            lifetime.TryReclaimWindow();
            Assert.Same(settings, SettingsView.Current);
            Assert.NotNull(window.PlatformImpl);

            settings.CloseDrawer();
            lifetime.TryReclaimWindow();
            var result = await session.Completion.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            Assert.Equal(ViewCloseReason.HostDestroyed, result.Reason);
            Assert.Null(window.PlatformImpl);
            Assert.Null(SettingsView.Current);
            Assert.Empty(host.PageStack);
            Assert.False((await hosts.GetHostAsync(options)).IsSuccess);

            window = new Window();
            var nextHost = new DesktopWindowViewHost(window, DesktopViewIds.Settings);
            hosts.RegisterHost(nextHost);
            await engine.ShowAsync(DesktopViewIds.Settings, options);
            var reopened = Assert.IsType<SettingsView>(Assert.Single(nextHost.PageStack));
            Assert.NotSame(settings, reopened);
            Assert.NotSame(settings.ViewModel, reopened.ViewModel);
            Assert.Same(reopened, SettingsView.Current);
        }
        finally
        {
            if (window?.PlatformImpl is not null)
                window.Close();
            Dispatcher.UIThread.RunJobs();
            IAppHost.Host = previousHost;
            HostGate.Release();
        }
    }

    [AvaloniaFact]
    public async Task SettingsWindowPreviewRouteFreezesTheRequestedPage()
    {
        await WithSettingsPagesAsync(settings =>
        {
            NavigateSettingsWindowPage("settings.test.first", preview: true);
            Dispatcher.UIThread.RunJobs();

            Assert.True(settings.IsPreviewMode);
            Assert.Equal("settings.test.first", settings.ViewModel.SelectedPageInfo?.Id);
            var frame = settings.FindControl<FAFrame>("NavigationFrame")!;
            var page = Assert.IsType<UserControl>(frame.Content);
            Assert.False(Assert.IsType<Button>(Assert.IsType<ScrollViewer>(page.Content).Content).IsEnabled);
            Assert.True(frame.IsEnabled);
            Assert.True(settings.FindControl<FANavigationView>("NavigationView")!.IsEnabled);
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task AuthorizedSettingsWindowRouteRestoresPreviewControls()
    {
        await WithSettingsPagesAsync(settings =>
        {
            settings.NavigateToPreviewPage("settings.test.first");
            Dispatcher.UIThread.RunJobs();
            var frame = settings.FindControl<FAFrame>("NavigationFrame")!;
            var page = Assert.IsType<UserControl>(frame.Content);
            var button = Assert.IsType<Button>(Assert.IsType<ScrollViewer>(page.Content).Content);
            Assert.False(button.IsEnabled);

            NavigateSettingsWindowPage("settings.test.first", preview: false);
            Dispatcher.UIThread.RunJobs();

            Assert.False(settings.IsPreviewMode);
            Assert.True(button.IsEnabled);
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task PreviewNavigationKeepsTheNewPageFrozen()
    {
        await WithSettingsPagesAsync(settings =>
        {
            settings.NavigateToPreviewPage("settings.test.first");
            Dispatcher.UIThread.RunJobs();
            var frame = settings.FindControl<FAFrame>("NavigationFrame")!;
            var firstPage = Assert.IsType<UserControl>(frame.Content);
            var firstButton = Assert.IsType<Button>(Assert.IsType<ScrollViewer>(firstPage.Content).Content);
            Assert.False(firstButton.IsEnabled);

            settings.SelectNavigationItemById("settings.test.second");
            Dispatcher.UIThread.RunJobs();

            Assert.True(settings.IsPreviewMode);
            Assert.Equal("settings.test.second", settings.ViewModel.SelectedPageInfo?.Id);
            Assert.True(firstButton.IsEnabled);
            var secondPage = Assert.IsType<UserControl>(frame.Content);
            Assert.IsType<Button>(secondPage.Content);
            Assert.False(secondPage.IsEnabled);
            Assert.True(frame.IsEnabled);
            return Task.CompletedTask;
        });
    }

    private static void NavigateSettingsWindowPage(string pageId, bool preview)
    {
        var method = typeof(App).GetMethod("NavigateSettingsWindowPage", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        method.Invoke(null, [pageId, preview]);
    }

    [AvaloniaFact]
    public async Task ControlSettingsRequireAuthorizationBeforeNavigationAndAfterHiding()
    {
        var security = DispatchProxy.Create<ISecurityService, ControlAuthorization>();
        var prompt = (ControlAuthorization)security;
        await WithSettingsPagesAsync(settings =>
        {
            const string control = "settings.general.control";
            settings.NavigateToPage("settings.test.first");
            var history = settings.ViewModel.NavigationHistory.ToArray();
            settings.NavigateToPage(control);
            Assert.Equal(1, prompt.Requests);
            Assert.Equal("settings.test.first", settings.ViewModel.SelectedPageInfo?.Id);
            Assert.Equal(history, settings.ViewModel.NavigationHistory.ToArray());

            prompt.Allow = true;
            settings.SelectNavigationItemById(control);
            Assert.Equal(control, settings.ViewModel.SelectedPageInfo?.Id);
            settings.OnHiddenForBackground();
            Assert.Equal("settings.overview", settings.ViewModel.SelectedPageInfo?.Id);
            prompt.Allow = false;
            settings.NavigateToPreviewPage(control);
            Assert.Equal(3, prompt.Requests);
            Assert.Equal("settings.overview", settings.ViewModel.SelectedPageInfo?.Id);
            return Task.CompletedTask;
        }, security);
    }

    public class ControlAuthorization : DispatchProxy
    {
        public int Requests { get; private set; }
        public bool Allow { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(ISecurityService.DeactivateSettingsSudoMode)) return null;
            if (targetMethod?.Name == nameof(ISecurityService.RequiresVerification)) return true;
            if (targetMethod?.Name == nameof(ISecurityService.AuthorizeAsync) &&
                args?[0] is SecurityOperation.OpenControlSettings)
            {
                Requests++;
                return Task.FromResult(Allow);
            }
            throw new NotSupportedException(targetMethod?.Name);
        }
    }

    private static async Task WithSettingsPagesAsync(Func<SettingsView, Task> test, ISecurityService? security = null)
    {
        await HostGate.WaitAsync();
        ServiceProvider? provider = null;
        ViewHostControl? viewHost = null;
        var originalPages = PagesRegistryService.SettingsItems.ToArray();
        try
        {
            PagesRegistryService.SettingsItems.Clear();
            PagesRegistryService.SettingsItems.Add(new PageInfo("settings.test.first", FluentIcons.SettingsFilled)
                { Name = "First" });
            PagesRegistryService.SettingsItems.Add(new PageInfo("settings.test.second", FluentIcons.SettingsFilled)
                { Name = "Second" });
            if (security != null)
            {
                PagesRegistryService.SettingsItems.Add(new PageInfo("settings.general.control", FluentIcons.SettingsFilled) { Name = "Control" });
                PagesRegistryService.SettingsItems.Add(new PageInfo("settings.overview", FluentIcons.SettingsFilled) { Name = "Overview" });
            }
            provider = CreateProvider(security);
            IAppHost.Host = new TestHost(provider);
            viewHost = new ViewHostControl("mobile.settings.preview.test");
            provider.GetRequiredService<SingleViewHostProvider>().Attach(viewHost);
            var navigator = provider.GetRequiredService<IMobileSettingsNavigator>();
            await navigator.OpenAsync();
            var settings = Assert.IsType<SettingsView>(Assert.Single(viewHost.PageStack));

            await test(settings);
        }
        finally
        {
            if (viewHost is not null)
                await viewHost.DestroyAsync();
            IAppHost.Host = null;
            provider?.Dispose();
            PagesRegistryService.SettingsItems.Clear();
            foreach (var page in originalPages)
                PagesRegistryService.SettingsItems.Add(page);
            HostGate.Release();
        }
    }

    private static ServiceProvider CreateProvider(ISecurityService? security = null)
    {
        var services = new ServiceCollection();
        if (security != null)
        {
            services.AddSingleton(security);
            services.AddKeyedSingleton<UserControl>("settings.general.control", new UserControl());
            services.AddKeyedSingleton<UserControl>("settings.overview", new UserControl());
        }
        services.AddLogging();
        services.AddSingleton<SettingsViewModel>();
        services.AddKeyedSingleton<UserControl>("settings.test.first", new UserControl
        {
            Content = new ScrollViewer { Content = new Button { Content = "First setting" } }
        });
        services.AddKeyedSingleton<UserControl>("settings.test.second", new UserControl
        {
            Content = new Button { Content = "Second setting" }
        });
        var platform = new MobilePlatformServiceRoot(PlatformKind.Android);
        services.AddSingleton<IPlatformServiceRoot>(platform);
        services.AddSingleton<IMobileSettingsNavigator, MobileSettingsNavigator>();
        services.AddSingleton<SingleViewHostProvider>();
        services.AddSingleton<IViewHostProvider>(provider => provider.GetRequiredService<SingleViewHostProvider>());
        // SettingsView 的 XAML 里包了一层 GuideBarrier，其构造解析 IGuideService；
        // 本测试容器没有完整 Host，注册一个空实现避免初始化崩溃。
        services.AddSingleton<IGuideService, NoopGuideService>();
        services.AddViewEngine().AddView<SettingsView>(MobilePageIds.Settings);
        return services.BuildServiceProvider();
    }

    private sealed class NoopGuideService : IGuideService
    {
        public bool IsGuideRunning => false;
        public bool IsAutoPlayDisabled { get; set; }
        public GuideStep? CurrentStep => null;
        public GuideLine? CurrentLine => null;
        public Avalonia.Controls.TopLevel? AttachedHost => null;

        public event EventHandler? GuideStateChanged { add { } remove { } }

        public void BeginNotCompletedGuides(params string[] paths) { }
        public void StopGuide() { }
        public void SkipGuide() { }
        public void PushEvent(string eventId) { }
        public bool GetIsGuideCompleted(string stepPath) => false;
        public void SetIsGuideCompleted(string stepPath, bool completed) { }
        public void ResetGuideProgress() { }
        public void NotifyMainPageChanged(string pageId) { }
    }

    private sealed class TestHost(IServiceProvider services) : IHost
    {
        public IServiceProvider Services { get; } = services;

        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void Dispose()
        {
        }
    }
}
