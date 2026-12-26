using SecRandom.Platforms.Abstractions;

namespace SecRandom.Platforms.Linux;

internal static class LinuxGlobalShortcuts
{
    public static IPlatformGlobalShortcuts? Create() => Select(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"),
        Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"), Environment.GetEnvironmentVariable("DISPLAY"));

    internal static IPlatformGlobalShortcuts? Select(string? sessionType, string? waylandDisplay, string? display)
    {
        // XWayland also exports DISPLAY. A grab there would miss native Wayland applications.
        if (string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(waylandDisplay)) return new PortalGlobalShortcuts();
        return string.IsNullOrWhiteSpace(display) ? null : new X11GlobalShortcuts();
    }
}
