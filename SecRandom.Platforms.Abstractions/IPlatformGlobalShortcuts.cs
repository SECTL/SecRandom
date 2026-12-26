namespace SecRandom.Platforms.Abstractions;

[Flags]
public enum ShortcutModifiers
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Meta = 8
}

/// <summary>Key 是配置中的逻辑按键名。Meta 在三种桌面系统上分别代表 Win、Super 和 Command。</summary>
public readonly record struct ShortcutGesture(ShortcutModifiers Modifiers, string Key);

public sealed record PlatformShortcut(string Id, ShortcutGesture Gesture, string Description);

public interface IPlatformGlobalShortcuts
{
    /// <summary>
    /// 在 UI 线程创建和释放一组快捷键。回调可以来自其他线程。
    /// 每次上报当前已注册的全部 ID。若系统自行分配了按键，值为系统返回的显示文字。
    /// </summary>
    IDisposable Register(IReadOnlyList<PlatformShortcut> shortcuts, Action<string> activated,
        Action<IReadOnlyDictionary<string, string?>> registered);
}
