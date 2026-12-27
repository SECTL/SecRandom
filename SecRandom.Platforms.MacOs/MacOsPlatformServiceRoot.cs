using Avalonia.Platform;
using SecRandom.Platforms.Abstractions;
using SecRandom.Platforms.WebKit;

namespace SecRandom.Platforms.MacOs;

public sealed class MacOsPlatformServiceRoot : IPlatformServiceRoot
{
    public PlatformKind Kind => PlatformKind.MacOs;

    public IPlatformSessionLock SessionLock { get; } = new MacOsSessionLock();

    public IPlatformGlobalShortcuts GlobalShortcuts { get; } = new MacOsGlobalShortcuts();

    public PlatformCapabilities Capabilities { get; } = new(
        Kind: PlatformKind.MacOs,
        SupportsSingleView: false,
        SupportsMultipleWindows: true,
        SupportsWindowPositioning: true,
        SupportsTopmost: true,
        SupportsTaskSwitcherExclusion: false,
        SupportsNoActivate: false,
        SupportsClickThrough: true,
        SupportsCaptureExclusion: false,
        SupportsTrayIcon: true,
        SupportsGlobalShortcuts: true,
        SupportsUrlSchemeRegistration: true,
        SupportsUiAccess: false,
        SupportsBackgroundResidency: true);

    public IWindowFeatureService WindowFeatures { get; } = new MacOsWindowFeatureService();

    public IRemovableStorageCatalog RemovableStorage { get; } = new MacOsRemovableStorageCatalog();

    public IRemovableStorageBindingMarker RemovableStorageBindingMarker { get; } =
        new MacOsRemovableStorageBindingMarker();

    public IPlatformCameraDeviceCatalog CameraDevices { get; } = new MacOsCameraDeviceCatalog();

    public IFullscreenAnimationRuntime FullscreenAnimations { get; } = new WebKitFullscreenAnimationRuntime(
        _ => [WebViewAdapterType.WkWebView]);

    public IScreenLuminanceSampler ScreenLuminance => UnsupportedScreenLuminanceSampler.Instance;

    public IPlatformApplicationIconExtractor ApplicationIcons { get; } = new MacOsApplicationIconExtractor();
}
