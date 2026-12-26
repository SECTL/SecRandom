using System.Runtime.InteropServices;
using SecRandom.Platforms.Abstractions;

namespace SecRandom.Platforms.MacOs;

internal sealed class MacOsGlobalShortcuts : IPlatformGlobalShortcuts
{
    private const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
    private const uint Keyboard = 0x6B657962, HotKeyId = 0x686B6964, DirectObject = 0x2D2D2D2D;
    private const uint Pressed = 5, Released = 6, Signature = 0x5352484B; // 'SRHK'
    private const int NotHandled = -9874;
    private static uint _nextId;

    public IDisposable Register(IReadOnlyList<PlatformShortcut> shortcuts, Action<string> activated,
        Action<IReadOnlyDictionary<string, string?>> registered)
    {
        var session = new Session(activated);
        try
        {
            registered(session.Install(shortcuts));
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    // Carbon event handlers are installed on the main event target and must stay rooted until removal.
    private sealed class Session : IDisposable
    {
        private readonly Action<string> _activated;
        private readonly Handler _callback;
        private readonly Dictionary<uint, (string Id, nint Ref)> _keys = [];
        private readonly HashSet<uint> _down = [];
        private nint _handler;

        public Session(Action<string> activated)
        {
            _activated = activated;
            _callback = Handle;
        }

        public Dictionary<string, string?> Install(IReadOnlyList<PlatformShortcut> shortcuts)
        {
            var active = new Dictionary<string, string?>();
            var target = GetApplicationEventTarget();
            EventType[] types = [new(Keyboard, Pressed), new(Keyboard, Released)];
            if (target == 0 || InstallEventHandler(target, _callback, 2, types, 0, out _handler) != 0)
                return active;

            foreach (var shortcut in shortcuts)
            {
                if (KeyCode(shortcut.Gesture.Key) is not { } key) continue;
                var id = ++_nextId;
                if (RegisterEventHotKey(key, Modifiers(shortcut.Gesture.Modifiers), new(Signature, id),
                        target, 1, out var reference) != 0) continue;
                _keys.Add(id, (shortcut.Id, reference));
                active.Add(shortcut.Id, null);
            }
            return active;
        }

        private int Handle(nint next, nint evt, nint data)
        {
            if (GetEventParameter(evt, DirectObject, HotKeyId, 0, 8, 0, out var hotkey) != 0 ||
                hotkey.Signature != Signature || !_keys.TryGetValue(hotkey.Id, out var key)) return NotHandled;
            if (GetEventKind(evt) == Released) _down.Remove(hotkey.Id);
            else if (_down.Add(hotkey.Id)) _activated(key.Id);
            return 0;
        }

        public void Dispose()
        {
            foreach (var key in _keys.Values) UnregisterEventHotKey(key.Ref);
            _keys.Clear();
            if (_handler != 0) RemoveEventHandler(_handler);
            _handler = 0;
            GC.KeepAlive(_callback);
        }
    }

    internal static uint Modifiers(ShortcutModifiers modifiers) =>
        (modifiers.HasFlag(ShortcutModifiers.Meta) ? 256u : 0) |
        (modifiers.HasFlag(ShortcutModifiers.Shift) ? 512u : 0) |
        (modifiers.HasFlag(ShortcutModifiers.Alt) ? 2048u : 0) |
        (modifiers.HasFlag(ShortcutModifiers.Control) ? 4096u : 0);

    internal static uint? KeyCode(string key)
    {
        ReadOnlySpan<byte> letters = [0, 11, 8, 2, 14, 3, 5, 4, 34, 38, 40, 37, 46, 45, 31, 35, 12, 15, 1, 17, 32, 9, 13, 7, 16, 6];
        ReadOnlySpan<byte> digits = [29, 18, 19, 20, 21, 23, 22, 26, 28, 25];
        ReadOnlySpan<byte> functions = [122, 120, 99, 118, 96, 97, 98, 100, 101, 109, 103, 111, 105, 107, 113, 106, 64, 79, 80, 90];
        return key switch
        {
            [>= 'A' and <= 'Z'] => letters[key[0] - 'A'],
            [>= '0' and <= '9'] => digits[key[0] - '0'],
            ['F', .. var n] when int.TryParse(n, out var f) && f is >= 1 and <= 20 => functions[f - 1],
            "Space" => 49, "Tab" => 48, "Enter" => 36, "Delete" => 117,
            "Home" => 115, "End" => 119, "PageUp" => 116, "PageDown" => 121,
            "Left" => 123, "Up" => 126, "Right" => 124, "Down" => 125,
            _ => null
        };
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct EventType(uint Class, uint Kind);
    [StructLayout(LayoutKind.Sequential)] private readonly record struct HotKey(uint Signature, uint Id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Handler(nint next, nint evt, nint data);
    [DllImport(Carbon)] private static extern nint GetApplicationEventTarget();
    [DllImport(Carbon)] private static extern int InstallEventHandler(nint target, Handler callback, uint count, [In] EventType[] types, nint data, out nint handler);
    [DllImport(Carbon)] private static extern int RemoveEventHandler(nint handler);
    [DllImport(Carbon)] private static extern uint GetEventKind(nint evt);
    [DllImport(Carbon)] private static extern int GetEventParameter(nint evt, uint name, uint type, nint actualType, uint size, nint actualSize, out HotKey id);
    [DllImport(Carbon)] private static extern int RegisterEventHotKey(uint key, uint modifiers, HotKey id, nint target, uint options, out nint reference);
    [DllImport(Carbon)] private static extern int UnregisterEventHotKey(nint reference);
}
