using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SecRandom.Core;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Core.Services.SingleInstance;
using SecRandom.Mobile;
using SecRandom.Services.Auth;
using SecRandom.Services.Ipc;
using SecRandom.ViewModels.SettingsPages;

namespace SecRandom.Services.ControlNode;

internal static class ControlNodeServiceCollectionExtensions
{
    public static IServiceCollection AddSecRandomControlNodeServices(
        this IServiceCollection services,
        AppHostShape hostShape,
        MobilePlatformServiceRoot? mobilePlatform,
        FeatureRuntimeSnapshot featureSnapshot)
    {
        // Desktop and tablet run the controlled node. Phones only run the console and still need a resolvable draw gate.
        if (hostShape.RunsControlNode)
        {
            services.AddSingleton(new ControlNodeClientOptions
            {
                Platform = ResolveControlPlatformName(),
                Version = GlobalConstants.Version,
                // Tablets report the model supplied by their platform head instead of a generic localhost name.
                HostName = string.IsNullOrWhiteSpace(mobilePlatform?.DeviceName)
                    ? Environment.MachineName
                    : mobilePlatform!.DeviceName!
            });
            services.AddSingleton<IControlNodeStateStore, FileControlNodeStateStore>();
            // The revision and schema hash are derived from current settings and retained with node state.
            services.AddSingleton<IControlSettingsReportSource>(provider =>
                new ControlSettingsReportSource(
                    () => provider.GetRequiredService<MainConfigHandler>().Data,
                    provider.GetRequiredService<IControlNodeStateStore>(),
                    provider.GetRequiredService<ILogger<ControlSettingsReportSource>>()));
            if (featureSnapshot.IsEnabled(StartupFeatureCatalog.ControlNode))
                services.AddSingleton<IControlDrawGate, ControlDrawGateService>();
            else
                services.AddSingleton<IControlDrawGate, UnlockedControlDrawGate>();
            services.AddSingleton<IControlNodeCredentialProvider>(provider => new ControlNodeCredentialProvider(
                provider.GetRequiredService<SectlAuthService>(),
                provider.GetRequiredService<INodeEnrollmentStore>()));
            services.AddSingleton<IControlNodeTransportFactory, WebSocketControlNodeTransportFactory>();
            // Keep command handlers separate so each capability retains its own validation and UI boundary.
            services.AddSingleton<ControlMediaPlayHandler>();
            services.AddSingleton<ControlBroadcastPresenter>();
            services.AddSingleton<ControlLockScreenService>();
            services.AddSingleton<ControlBroadcastHandler>();
            services.AddSingleton<ControlLockScreenHandler>();
            services.AddSingleton<ControlSwitchPageHandler>();
            services.AddSingleton<ControlRestartHandler>();
            services.AddSingleton<ControlSettingsPatchHandler>();
            services.AddSingleton<ControlRosterPushHandler>();
            services.AddSingleton<ControlRosterReadHandler>();
            services.AddSingleton<ControlRosterListHandler>();
            services.AddSingleton<ControlSettingsReadHandler>();

            services.AddSingleton(SingleInstanceService.Instance);
            services.AddSingleton<PageRouteResolver>();
            services.AddSingleton<AutomationEventBus>();
            services.AddSingleton<IpcAuditLogger>();
            services.AddSingleton<AutomationCommandRegistry>();
            services.AddSingleton<AutomationEventServer>();
            services.AddHostedService(provider => provider.GetRequiredService<AutomationEventServer>());
            services.AddSingleton<AutomationIpcServer>();
            services.AddHostedService(provider => provider.GetRequiredService<AutomationIpcServer>());
            // Draw triggers marshal the actual page operation to the UI thread; the handler owns parsing and gating.
            services.AddSingleton<IControlDrawExecutor, ControlPageDrawExecutor>();
            services.AddSingleton<ControlDrawTriggerHandler>();
            services.AddSingleton<IControlDrawResetPresenter, ControlPageDrawResetPresenter>();
            services.AddSingleton<ControlDrawResetHandler>();
            services.AddSingleton<IControlCommandDispatcher, ControlCommandDispatcher>();
            services.AddSingleton(provider => new ControlNodeClient(
                provider.GetRequiredService<IControlNodeTransportFactory>(),
                provider.GetRequiredService<IControlNodeCredentialProvider>(),
                provider.GetRequiredService<IControlNodeStateStore>(),
                provider.GetRequiredService<IControlCommandDispatcher>(),
                provider.GetRequiredService<ControlNodeClientOptions>(),
                provider.GetRequiredService<ILogger<ControlNodeClient>>(),
                provider.GetRequiredService<ILogger<ControlNodeSession>>(),
                provider.GetRequiredService<INodeEnrollmentStore>(),
                provider.GetRequiredService<IControlSettingsReportSource>()));
            if (featureSnapshot.IsEnabled(StartupFeatureCatalog.ControlNode))
                services.AddHostedService<ControlNodeHostedService>();
            // This ViewModel subscribes to node state and must live for the page lifetime without duplicate subscriptions.
            services.AddSingleton<ControlSettingsPageViewModel>();
        }
        else if (hostShape.UsesUnlockedDrawGate)
        {
            // LinkageDrawCoordinator is shared with mobile draws, so every mobile host needs this neutral gate.
            services.AddSingleton<IControlDrawGate, UnlockedControlDrawGate>();
        }

        return services;
    }

    private static string ResolveControlPlatformName() => OperatingSystem.IsWindows() ? "windows"
        : OperatingSystem.IsMacOS() ? "macos"
        : OperatingSystem.IsAndroid() ? "android"
        : OperatingSystem.IsIOS() ? "ios"
        : OperatingSystem.IsLinux() ? "linux"
        : "unknown";
}
