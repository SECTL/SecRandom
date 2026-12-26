using System.Runtime.InteropServices;
using SecRandom.Platforms.Abstractions;

namespace SecRandom.Platforms.Linux;

// Use a private XCB connection. A failed grab must not change Avalonia's process-wide Xlib error handler.
internal sealed class X11GlobalShortcuts : IPlatformGlobalShortcuts
{
    private const string Xcb = "libxcb.so.1";
    private const int KeyPress = 2, KeyRelease = 3;
    private readonly Lock _connectionLock = new();

    public IDisposable Register(IReadOnlyList<PlatformShortcut> shortcuts, Action<string> activated,
        Action<IReadOnlyDictionary<string, string?>> registered)
    {
        var stop = new CancellationTokenSource();
        var token = stop.Token;
        var worker = new Thread(() =>
        {
            lock (_connectionLock)
            {
                if (token.IsCancellationRequested) return;
                try { Listen(shortcuts, activated, registered, token); }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("X11 shortcuts: {0}", ex.Message); }
                finally { if (!token.IsCancellationRequested) registered(new Dictionary<string, string?>()); }
            }
        }) { IsBackground = true, Name = "SecRandom.X11Shortcuts" };
        worker.Start();
        return new Session(stop, worker);
    }

    private sealed class Session(CancellationTokenSource stop, Thread worker) : IDisposable
    {
        public void Dispose()
        {
            stop.Cancel();
            worker.Join(150);
            stop.Dispose();
        }
    }

    private static void Listen(IReadOnlyList<PlatformShortcut> shortcuts, Action<string> activated,
        Action<IReadOnlyDictionary<string, string?>> registered, CancellationToken token)
    {
        var connection = xcb_connect(0, out var screen);
        if (connection == 0) return;
        try
        {
            if (xcb_connection_has_error(connection) != 0) return;
            var setup = xcb_get_setup(connection);
            var roots = xcb_setup_roots_iterator(setup);
            while (screen-- > 0 && roots.Remaining > 0) xcb_screen_next(ref roots);
            if (roots.Remaining == 0) return;
            var root = (uint)Marshal.ReadInt32(roots.Data);
            var mapping = ReadKeys(connection, setup);
            var locks = ReadLockMasks(connection, mapping);
            var actions = new Dictionary<(byte Code, ushort Mask), string>();
            var active = new Dictionary<string, string?>();
            foreach (var shortcut in shortcuts)
            {
                if (token.IsCancellationRequested) return;
                var symbol = KeySym(shortcut.Gesture.Key);
                var code = mapping.FirstOrDefault(pair => pair.Value == symbol).Key;
                if (code == 0 || symbol == 0) continue;
                var mask = Modifiers(shortcut.Gesture.Modifiers);
                var grabbed = new List<ushort>();
                foreach (var extra in locks)
                {
                    var variant = (ushort)(mask | extra);
                    var cookie = xcb_grab_key_checked(connection, 0, root, variant, code, 1, 1);
                    var error = xcb_request_check(connection, cookie);
                    if (error != 0)
                    {
                        free(error);
                        break;
                    }
                    grabbed.Add(variant);
                }
                // A partial grab would swallow some lock combinations and double-trigger others.
                if (grabbed.Count != locks.Count)
                {
                    foreach (var variant in grabbed) xcb_ungrab_key(connection, code, root, variant);
                    continue;
                }
                foreach (var variant in grabbed) actions[(code, variant)] = shortcut.Id;
                active.Add(shortcut.Id, null);
            }
            if (active.Count == 0 || xcb_flush(connection) <= 0) return;
            registered(active);
            var socket = new PollDescriptor { Fd = xcb_get_file_descriptor(connection), Events = 1 };
            var down = new HashSet<byte>();
            (byte Code, int Time)? release = null;
            while (!token.IsCancellationRequested && xcb_connection_has_error(connection) == 0)
            {
                var evt = xcb_poll_for_event(connection);
                if (evt == 0)
                {
                    if (poll(ref socket, 1, 60) < 0 && Marshal.GetLastPInvokeError() != 4) return;
                    continue;
                }
                try
                {
                    var type = Marshal.ReadByte(evt) & 0x7f;
                    if (type is not (KeyPress or KeyRelease)) continue;
                    var code = Marshal.ReadByte(evt, 1);
                    var time = Marshal.ReadInt32(evt, 4);
                    if (type == KeyRelease)
                    {
                        release = (code, time);
                        down.Remove(code);
                        continue;
                    }
                    // Traditional X11 auto-repeat emits a release/press pair at the same timestamp.
                    var repeated = release == (code, time);
                    release = null;
                    var state = (ushort)(Marshal.ReadInt16(evt, 28) & 0xff);
                    if (down.Add(code) && !repeated && actions.TryGetValue((code, state), out var id))
                        activated(id);
                }
                finally { free(evt); }
            }
        }
        finally { xcb_disconnect(connection); } // The server releases all passive grabs on disconnect.
    }

    private static Dictionary<byte, uint> ReadKeys(nint connection, nint setup)
    {
        var min = Marshal.ReadByte(setup, 34);
        var count = (byte)(Marshal.ReadByte(setup, 35) - min + 1);
        var reply = xcb_get_keyboard_mapping_reply(connection, xcb_get_keyboard_mapping(connection, min, count), 0);
        var keys = new Dictionary<byte, uint>();
        if (reply == 0) return keys;
        try
        {
            var stride = Marshal.ReadByte(reply, 1) * sizeof(uint);
            if (stride == 0) return keys;
            for (var i = 0; i < count; i++)
                keys[(byte)(min + i)] = (uint)Marshal.ReadInt32(reply, 32 + stride * i);
        }
        finally { free(reply); }
        return keys;
    }

    private static HashSet<ushort> ReadLockMasks(nint connection, Dictionary<byte, uint> mapping)
    {
        var masks = new HashSet<ushort> { 0, 2 }; // Caps Lock
        var reply = xcb_get_modifier_mapping_reply(connection, xcb_get_modifier_mapping(connection), 0);
        if (reply == 0) return masks;
        try
        {
            var stride = Marshal.ReadByte(reply, 1);
            for (var i = 0; i < 8 * stride; i++)
            {
                var code = Marshal.ReadByte(reply, 32 + i);
                if (mapping.GetValueOrDefault(code) is not (0xff7f or 0xff14)) continue; // Num / Scroll Lock
                foreach (var mask in masks.ToArray()) masks.Add((ushort)(mask | 1 << (i / stride)));
            }
        }
        finally { free(reply); }
        return masks;
    }

    internal static ushort Modifiers(ShortcutModifiers modifiers) => (ushort)(
        (modifiers.HasFlag(ShortcutModifiers.Shift) ? 1 : 0) |
        (modifiers.HasFlag(ShortcutModifiers.Control) ? 4 : 0) |
        (modifiers.HasFlag(ShortcutModifiers.Alt) ? 8 : 0) |
        (modifiers.HasFlag(ShortcutModifiers.Meta) ? 64 : 0));

    internal static uint KeySym(string key) => key switch
    {
        [var c] when char.IsAsciiLetterOrDigit(c) => char.ToLowerInvariant(c),
        ['F', .. var n] when uint.TryParse(n, out var f) && f is >= 1 and <= 24 => 0xffbd + f,
        "Space" => 0x20, "Tab" => 0xff09, "Enter" => 0xff0d, "Delete" => 0xffff,
        "Home" => 0xff50, "End" => 0xff57, "PageUp" => 0xff55, "PageDown" => 0xff56,
        "Left" => 0xff51, "Up" => 0xff52, "Right" => 0xff53, "Down" => 0xff54,
        _ => 0
    };

    [StructLayout(LayoutKind.Sequential)] private struct Iterator { public nint Data; public int Remaining, Index; }
    [StructLayout(LayoutKind.Sequential)] private struct PollDescriptor { public int Fd; public short Events, Returned; }
    [DllImport("libc")] private static extern void free(nint ptr);
    [DllImport("libc", SetLastError = true)] private static extern int poll(ref PollDescriptor fd, nuint count, int timeout);
    [DllImport(Xcb)] private static extern nint xcb_connect(nint display, out int screen);
    [DllImport(Xcb)] private static extern int xcb_connection_has_error(nint connection);
    [DllImport(Xcb)] private static extern void xcb_disconnect(nint connection);
    [DllImport(Xcb)] private static extern nint xcb_get_setup(nint connection);
    [DllImport(Xcb)] private static extern Iterator xcb_setup_roots_iterator(nint setup);
    [DllImport(Xcb)] private static extern void xcb_screen_next(ref Iterator iterator);
    [DllImport(Xcb)] private static extern uint xcb_get_keyboard_mapping(nint connection, byte first, byte count);
    [DllImport(Xcb)] private static extern nint xcb_get_keyboard_mapping_reply(nint connection, uint cookie, nint error);
    [DllImport(Xcb)] private static extern uint xcb_get_modifier_mapping(nint connection);
    [DllImport(Xcb)] private static extern nint xcb_get_modifier_mapping_reply(nint connection, uint cookie, nint error);
    [DllImport(Xcb)] private static extern uint xcb_grab_key_checked(nint connection, byte ownerEvents, uint root, ushort modifiers, byte key, byte pointerMode, byte keyboardMode);
    [DllImport(Xcb)] private static extern uint xcb_ungrab_key(nint connection, byte key, uint root, ushort modifiers);
    [DllImport(Xcb)] private static extern nint xcb_request_check(nint connection, uint cookie);
    [DllImport(Xcb)] private static extern int xcb_flush(nint connection);
    [DllImport(Xcb)] private static extern int xcb_get_file_descriptor(nint connection);
    [DllImport(Xcb)] private static extern nint xcb_poll_for_event(nint connection);
}
