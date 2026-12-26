using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Abstraction.Services.Capabilities;
using SecRandom.Core.Abstraction.Services.Data;
using SecRandom.Core.Abstraction.Services.Diagnostics;
using SecRandom.Core.Abstraction.Services.Localization;
using SecRandom.Core.Abstraction.Services.Messaging;
using SecRandom.Core.Abstraction.Services.Notifications;
using SecRandom.Core.Abstraction.Services.Presentation;
using SecRandom.Core.Abstraction.Services.Storage;
using SecRandom.Core.Abstraction.Services.Theming;
using SecRandom.Core.Abstraction.Services.Threading;
using SecRandom.Core.Abstraction.Services.Views;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Core.Services.Data;
using SecRandom.Core.Services.Messaging;
using SecRandom.Core.Services.Notifications;
using SecRandom.Core.Services.Presentation;
using SecRandom.Core.Services.Storage;
using SecRandom.Core.Services.Theming;
using SecRandom.Core.Services.Threading;
using SecRandom.Core.Services.Views;
using SecRandom.PluginSdk;
using SecRandom.Services.Integration;

namespace SecRandom.Services.Plugins;

internal static class PluginServiceCollectionExtensions
{
    public static IServiceCollection AddSecRandomPluginServices(
        this IServiceCollection services,
        HostBuilderContext context,
        PluginManager pluginManager,
        FeatureRuntimeSnapshot featureSnapshot,
        IReadOnlyCollection<string> startupFeatures)
    {
        services.AddSingleton<IMainView, MainViewAdapter>();
        services.AddSingleton<ISettingsView, SettingsViewAdapter>();
        services.AddSingleton<IAppNavigationService, AppNavigationService>();
        services.AddSingleton<IAppLifecycleService, AppLifecycleService>();
        services.AddSingleton<IPluginDrawService, PluginDrawService>();
        services.AddSingleton<IFloatingWindowButtonRegistry, FloatingWindowButtonRegistry>();
        services.AddSingleton<SecRandom.Services.FloatingWindow.FloatingWindowIconService>();

        services.AddSingleton<IResultPresentationService, ResultPresentationService>();
        services.AddSingleton<IOverlayHostService, OverlayHostAdapter>();
        services.AddSingleton<IUiContributionService, UiContributionService>();
        services.AddSingleton<IUiStyleService, UiStyleService>();
        services.AddSingleton<IPluginEventBus, PluginEventBus>();
        if (featureSnapshot.IsEnabled(StartupFeatureCatalog.Integrations))
        {
            services.AddSingleton<IntegrationChannelService>();
            services.AddHostedService(provider => provider.GetRequiredService<IntegrationChannelService>());
        }
        services.AddSingleton<IUiScheduler, UiScheduler>();
        services.AddSingleton<IPluginStorageFactory>(_ =>
            new PluginStorageFactory(PluginManager.PluginConfigsDirectory));
        services.AddSingleton<IThemeTokenService, ThemeTokenService>();
        services.AddSingleton<IListQueryService, ListQueryService>();
        services.AddSingleton<IBusyIndicator, BusyIndicator>();
        services.AddSingleton<INotificationService, PluginNotificationService>();
        services.AddSingleton<IWindowService, PluginWindowService>();
        services.AddSingleton<IPopupService, PopupService>();
        services.AddSingleton<ILocalizationService, PluginLocalizationService>();
        services.AddSingleton<ICapabilityService, PluginCapabilityService>();
        services.AddSingleton<IPluginDiagnosticsService, PluginDiagnosticsService>();

        if (featureSnapshot.IsEnabled(StartupFeatureCatalog.Plugins))
            services.AddHostedService<PluginLifecycleBridge>();
        services.AddHttpClient("plugin-market", client => client.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        services.AddSingleton<PluginMarketService>(provider => new PluginMarketService(
            provider.GetRequiredService<ILogger<PluginMarketService>>(),
            provider.GetRequiredService<IHttpClientFactory>().CreateClient("plugin-market"),
            provider.GetRequiredService<IPluginManager>()));

        // Simple mode keeps the bridge types available but does not load plugins or contributions.
        if (startupFeatures.Contains(StartupFeatureCatalog.Plugins))
            pluginManager.Initialize(context, services);

        return services;
    }
}
