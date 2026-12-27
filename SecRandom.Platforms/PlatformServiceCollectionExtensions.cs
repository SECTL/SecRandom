using Microsoft.Extensions.DependencyInjection;
using SecRandom.Platforms.Abstractions;

namespace SecRandom.Platforms;

public static class PlatformServiceCollectionExtensions
{
    public static IServiceCollection AddPlatformServices(
        this IServiceCollection services,
        IPlatformServiceRoot root)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(root);

        services.AddSingleton<IPlatformServiceRoot>(root);
        services.AddSingleton(root.Capabilities);
        if (root.GlobalShortcuts is { } shortcuts)
            services.AddSingleton<IPlatformGlobalShortcuts>(shortcuts);
        if (root.SessionLock is { } sessionLock)
            services.AddSingleton<IPlatformSessionLock>(sessionLock);
        services.AddSingleton<IWindowFeatureService>(root.WindowFeatures);
        services.AddSingleton<IRemovableStorageCatalog>(root.RemovableStorage);
        services.AddSingleton<IRemovableStorageBindingMarker>(root.RemovableStorageBindingMarker);
        services.AddSingleton<IPlatformCameraDeviceCatalog>(root.CameraDevices);
        services.AddSingleton<IPlatformApplicationIconExtractor>(root.ApplicationIcons);
        if (root.FullscreenAnimations is { } animations)
            services.AddSingleton<IFullscreenAnimationRuntime>(_ => animations);
        return services;
    }
}
