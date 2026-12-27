using System.Runtime.InteropServices;
using SecRandom.Platforms.Abstractions;

namespace SecRandom.Platforms.Windows;

internal sealed class WindowsSessionLock : IPlatformSessionLock
{
    public bool IsSupported => OperatingSystem.IsWindows() && Environment.UserInteractive;

    // LockWorkStation 异步执行，返回值仅表示系统是否已发起锁定。
    public bool TryRequestLock() => IsSupported && LockWorkStation();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();
}
