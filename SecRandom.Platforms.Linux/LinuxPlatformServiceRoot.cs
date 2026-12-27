using Avalonia.Platform;
using SecRandom.Platforms.Abstractions;
using SecRandom.Platforms.WebKit;

namespace SecRandom.Platforms.Linux;

public sealed class LinuxPlatformServiceRoot : IPlatformServiceRoot
{
    private static readonly bool IsX11Session = !string.IsNullOrWhiteSpace(
        Environment.GetEnvironmentVariable("DISPLAY"));

    public PlatformKind Kind => PlatformKind.Linux;

    public IPlatformSessionLock SessionLock { get; } = new LinuxSessionLock();

    private static readonly IPlatformGlobalShortcuts? Shortcuts = LinuxGlobalShortcuts.Create();
    public IPlatformGlobalShortcuts? GlobalShortcuts => Shortcuts;

    public PlatformCapabilities Capabilities { get; } = new(
        Kind: PlatformKind.Linux,
        SupportsSingleView: false,
        SupportsMultipleWindows: true,
        SupportsWindowPositioning: false,
        SupportsTopmost: IsX11Session,
        SupportsTaskSwitcherExclusion: IsX11Session,
        SupportsNoActivate: false,
        SupportsClickThrough: false,
        SupportsCaptureExclusion: false,
        SupportsTrayIcon: true,
        SupportsGlobalShortcuts: Shortcuts != null,
        SupportsUrlSchemeRegistration: true,
        SupportsUiAccess: false,
        SupportsBackgroundResidency: true);

    public IWindowFeatureService WindowFeatures { get; } = new LinuxWindowFeatureService();

    public IRemovableStorageCatalog RemovableStorage { get; } = new LinuxRemovableStorageCatalog();

    public IRemovableStorageBindingMarker RemovableStorageBindingMarker { get; } =
        new LinuxRemovableStorageBindingMarker();

    public IPlatformCameraDeviceCatalog CameraDevices { get; } = new LinuxCameraDeviceCatalog();

    public IFullscreenAnimationRuntime FullscreenAnimations { get; } = new WebKitFullscreenAnimationRuntime(
        parent => parent is { IsValid: true, Descriptor: "XID" }
            ? [WebViewAdapterType.WebKitGtk, WebViewAdapterType.WpeWebKit]
            : [WebViewAdapterType.WpeWebKit]);

    public IScreenLuminanceSampler ScreenLuminance => UnsupportedScreenLuminanceSampler.Instance;

    public IPlatformApplicationIconExtractor ApplicationIcons { get; } = new LinuxApplicationIconExtractor();
}
