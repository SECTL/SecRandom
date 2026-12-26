using System.Runtime.InteropServices;
using SecRandom.Platforms.Abstractions;

namespace SecRandom.Platforms.Windows;

internal sealed class WindowsGlobalShortcuts : IPlatformGlobalShortcuts
{
    public IDisposable Register(IReadOnlyList<PlatformShortcut> shortcuts, Action<string> activated,
        Action<IReadOnlyDictionary<string, string?>> registered) => new Session(shortcuts, activated, registered);

    private sealed class Session : IDisposable
    {
        private const uint Hotkey = 0x0312, Quit = 0x0012, NoRepeat = 0x4000;
        private readonly Thread _thread;
        private volatile uint _threadId;
        private volatile bool _stopping;

        public Session(IReadOnlyList<PlatformShortcut> shortcuts, Action<string> activated,
            Action<IReadOnlyDictionary<string, string?>> registered)
        {
            _thread = new Thread(() => Run(shortcuts, activated, registered))
                { IsBackground = true, Name = "SecRandom.GlobalShortcut" };
            _thread.Start();
        }

        private void Run(IReadOnlyList<PlatformShortcut> shortcuts, Action<string> activated,
            Action<IReadOnlyDictionary<string, string?>> registered)
        {
            // PostThreadMessage 需要目标线程已经有消息队列。
            PeekMessage(out _, 0, 0, 0, 0);
            _threadId = GetCurrentThreadId();
            var ids = new Dictionary<int, string>();
            try
            {
                var active = new Dictionary<string, string?>();
                foreach (var shortcut in shortcuts)
                {
                    if (_stopping) return;
                    var id = 0x5000 + ids.Count;
                    var key = VirtualKey(shortcut.Gesture.Key);
                    if (key == 0 || !RegisterHotKey(0, id, (uint)shortcut.Gesture.Modifiers | NoRepeat, key)) continue;
                    ids.Add(id, shortcut.Id);
                    active.Add(shortcut.Id, null);
                }
                registered(active);
                while (!_stopping && GetMessage(out var message, 0, 0, 0) > 0)
                    if (message.Type == Hotkey && ids.TryGetValue((int)message.WParam, out var action))
                        activated(action);
            }
            finally
            {
                foreach (var id in ids.Keys) UnregisterHotKey(0, id);
                _threadId = 0;
                if (!_stopping) registered(new Dictionary<string, string?>());
            }
        }

        public void Dispose()
        {
            _stopping = true;
            var id = _threadId;
            if (id != 0) PostThreadMessage(id, Quit, 0, 0);
            _thread.Join(TimeSpan.FromSeconds(1));
        }
    }

    internal static uint VirtualKey(string key) => key switch
    {
        [var c] when char.IsAsciiLetterOrDigit(c) => char.ToUpperInvariant(c),
        ['F', .. var n] when uint.TryParse(n, out var f) && f is >= 1 and <= 24 => 0x70 + f - 1,
        "Space" => 0x20, "Tab" => 0x09, "Enter" => 0x0D, "Delete" => 0x2E,
        "Home" => 0x24, "End" => 0x23, "PageUp" => 0x21, "PageDown" => 0x22,
        "Left" => 0x25, "Up" => 0x26, "Right" => 0x27, "Down" => 0x28,
        _ => 0
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Hwnd;
        public uint Type;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint threadId, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out Message message, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Message message, nint hwnd, uint min, uint max, uint remove);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
