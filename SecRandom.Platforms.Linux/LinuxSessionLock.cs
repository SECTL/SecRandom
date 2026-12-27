using System.Diagnostics;
using SecRandom.Platforms.Abstractions;

namespace SecRandom.Platforms.Linux;

internal sealed class LinuxSessionLock : IPlatformSessionLock
{
    private const string LoginCtl = "/usr/bin/loginctl";
    private const string ScreenSaver = "/usr/bin/xdg-screensaver";

    public bool IsSupported => OperatingSystem.IsLinux() &&
        (HasDisplay("DISPLAY") || HasDisplay("WAYLAND_DISPLAY")) &&
        (File.Exists(LoginCtl) || File.Exists(ScreenSaver));

    public bool TryRequestLock()
    {
        if (!IsSupported) return false;
        // 只锁当前会话，不向其它已登录用户发送请求。
        return Run(LoginCtl, "lock-session") || Run(ScreenSaver, "lock");
    }

    private static bool HasDisplay(string name) => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name));

    private static bool Run(string fileName, string argument) => File.Exists(fileName) &&
        PlatformProcessRunner.TryGetOutput(new ProcessStartInfo(fileName, argument)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        }, TimeSpan.FromSeconds(2), out _);
}
