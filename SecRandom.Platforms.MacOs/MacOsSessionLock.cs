using System.Runtime.InteropServices;
using SecRandom.Platforms.Abstractions;

namespace SecRandom.Platforms.MacOs;

internal sealed class MacOsSessionLock : IPlatformSessionLock
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const ushort AnsiQ = 0x0C;
    private const ulong ControlCommand = (1UL << 18) | (1UL << 20);

    // 仅检查已有的辅助功能权限，远程命令不得触发本机授权弹窗。
    public bool IsSupported => OperatingSystem.IsMacOSVersionAtLeast(10, 15) && CGPreflightPostEventAccess();

    public bool TryRequestLock()
    {
        if (!IsSupported) return false;

        // macOS 的「锁定屏幕」快捷键为 Control-Command-Q。
        var down = CGEventCreateKeyboardEvent(0, AnsiQ, true);
        var up = CGEventCreateKeyboardEvent(0, AnsiQ, false);
        try
        {
            if (down == 0 || up == 0) return false;
            CGEventSetFlags(down, ControlCommand);
            CGEventSetFlags(up, ControlCommand);
            CGEventPost(0, down);
            CGEventPost(0, up);
            return true;
        }
        finally
        {
            if (down != 0) CFRelease(down);
            if (up != 0) CFRelease(up);
        }
    }

    [DllImport(CoreGraphics)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CGPreflightPostEventAccess();

    [DllImport(CoreGraphics)]
    private static extern nint CGEventCreateKeyboardEvent(nint source, ushort key, [MarshalAs(UnmanagedType.I1)] bool down);

    [DllImport(CoreGraphics)]
    private static extern void CGEventSetFlags(nint evt, ulong flags);

    [DllImport(CoreGraphics)]
    private static extern void CGEventPost(uint tap, nint evt);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(nint obj);
}
