using SecRandom.Platforms.Abstractions;
using Tmds.DBus.Protocol;

namespace SecRandom.Platforms.Linux;

internal sealed class PortalGlobalShortcuts : IPlatformGlobalShortcuts
{
    private const string Desktop = "org.freedesktop.portal.Desktop";
    private const string Path = "/org/freedesktop/portal/desktop";
    private const string Shortcuts = "org.freedesktop.portal.GlobalShortcuts";
    private const ObserverFlags Watch = ObserverFlags.EmitOnConnectionClosed | ObserverFlags.EmitOnReaderFailed;

    public IDisposable Register(IReadOnlyList<PlatformShortcut> shortcuts, Action<string> activated,
        Action<IReadOnlyDictionary<string, string?>> registered)
    {
        var session = new Session();
        _ = Task.Run(() => session.RunAsync(shortcuts, activated, registered));
        return session;
    }

    private sealed class Session : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();

        public void Dispose() => _stop.Cancel();

        public async Task RunAsync(IReadOnlyList<PlatformShortcut> shortcuts, Action<string> activated,
            Action<IReadOnlyDictionary<string, string?>> registered)
        {
            var token = _stop.Token;
            try
            {
                token.ThrowIfCancellationRequested();
                if (DBusAddress.Session is not { Length: > 0 } address) return;
                // Closing this private connection also closes pending requests and all its portal sessions.
                using var bus = new DBusConnection(address);
                using var cancel = token.Register(bus.Dispose);
                await bus.ConnectAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), token);
                var created = await RequestAsync(bus, null, shortcuts, token);
                if (!created.TryGetValue("session_handle", out var handle)) return;
                var session = handle.GetString();
                using var closed = await bus.WatchSignalAsync(Desktop, session, "org.freedesktop.portal.Session",
                    "Closed", _ => _stop.CancelAsync(), Watch | ObserverFlags.EmitOnOwnerChanged);
                using var activation = await bus.WatchSignalAsync(Desktop, Path, Shortcuts, "Activated",
                    static (message, _) =>
                    {
                        var reader = message.GetBodyReader();
                        return (Session: reader.ReadObjectPathAsString(), Id: reader.ReadString());
                    }, notification =>
                    {
                        if (notification.HasValue && notification.Value.Session == session && !token.IsCancellationRequested)
                            activated(notification.Value.Id);
                    }, Watch);
                using var changed = await bus.WatchSignalAsync(Desktop, Path, Shortcuts, "ShortcutsChanged",
                    static (message, _) => ReadChanged(message), notification =>
                    {
                        if (notification.HasValue && notification.Value.Session == session && !token.IsCancellationRequested)
                            registered(notification.Value.Active);
                    }, Watch);
                var bound = await RequestAsync(bus, session, shortcuts, token);
                if (!bound.TryGetValue("shortcuts", out var entries)) return;
                registered(ReadBindings(entries));
                await bus.DisconnectedAsync().WaitAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Portal shortcuts: {0}", ex.Message); }
            finally { registered(new Dictionary<string, string?>()); }
        }
    }

    // Subscribe before sending the method call. The portal may emit Response before the call returns.
    private static async Task<Dictionary<string, VariantValue>> RequestAsync(DBusConnection bus, string? session,
        IReadOnlyList<PlatformShortcut> shortcuts, CancellationToken token)
    {
        var request = "sr" + Guid.NewGuid().ToString("N");
        var sender = bus.UniqueName![1..].Replace('.', '_');
        var path = $"{Path}/request/{sender}/{request}";
        var result = new TaskCompletionSource<Dictionary<string, VariantValue>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var response = await bus.WatchSignalAsync(Desktop, path, "org.freedesktop.portal.Request", "Response",
            static (message, _) =>
            {
                var reader = message.GetBodyReader();
                return reader.ReadUInt32() == 0 ? reader.ReadDictionaryOfStringToVariantValue() : new Dictionary<string, VariantValue>();
            }, notification =>
            {
                if (notification.HasValue) result.TrySetResult(notification.Value);
                else result.TrySetResult([]);
            }, Watch);
        var actual = await bus.CallMethodAsync(WriteRequest(bus, request, session, shortcuts),
            static (message, _) => message.GetBodyReader().ReadObjectPathAsString(), null)
            .WaitAsync(TimeSpan.FromSeconds(15), token);
        if (actual != path) return [];
        return await result.Task.WaitAsync(TimeSpan.FromMinutes(3), token);
    }

    private static MessageBuffer WriteRequest(DBusConnection bus, string request, string? session,
        IReadOnlyList<PlatformShortcut> shortcuts)
    {
        using var writer = bus.GetMessageWriter();
        var options = new Dictionary<string, VariantValue> { ["handle_token"] = request };
        if (session == null)
        {
            writer.WriteMethodCallHeader(Desktop, Path, Shortcuts, "CreateSession", "a{sv}");
            options["session_handle_token"] = request;
        }
        else
        {
            writer.WriteMethodCallHeader(Desktop, Path, Shortcuts, "BindShortcuts", "oa(sa{sv})sa{sv}");
            writer.WriteObjectPath(session);
            var array = writer.WriteArrayStart(DBusType.Struct);
            foreach (var shortcut in shortcuts)
            {
                writer.WriteStructureStart();
                writer.WriteString(shortcut.Id);
                writer.WriteDictionary(new Dictionary<string, VariantValue>
                {
                    ["description"] = shortcut.Description,
                    ["preferred_trigger"] = Trigger(shortcut.Gesture)
                });
            }
            writer.WriteArrayEnd(array);
            writer.WriteString(string.Empty);
        }
        writer.WriteDictionary(options);
        return writer.CreateMessage();
    }

    private static (string Session, Dictionary<string, string?> Active) ReadChanged(Message message)
    {
        var reader = message.GetBodyReader();
        var session = reader.ReadObjectPathAsString();
        var entries = reader.ReadArrayStart(DBusType.Struct);
        var active = new Dictionary<string, string?>();
        while (reader.HasNext(entries))
        {
            reader.AlignStruct();
            AddBinding(active, reader.ReadString(), reader.ReadDictionaryOfStringToVariantValue());
        }
        return (session, active);
    }

    internal static Dictionary<string, string?> ReadBindings(VariantValue entries)
    {
        var active = new Dictionary<string, string?>();
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries.GetItem(i);
            AddBinding(active, entry.GetItem(0).GetString(), entry.GetItem(1).GetDictionary<string, VariantValue>());
        }
        return active;
    }

    private static void AddBinding(Dictionary<string, string?> active, string id, Dictionary<string, VariantValue> properties)
    {
        if (properties.TryGetValue("trigger_description", out var trigger) && !string.IsNullOrWhiteSpace(trigger.GetString()))
            active[id] = trigger.GetString();
    }

    internal static string Trigger(ShortcutGesture gesture)
    {
        var parts = new List<string>();
        if (gesture.Modifiers.HasFlag(ShortcutModifiers.Control)) parts.Add("CTRL");
        if (gesture.Modifiers.HasFlag(ShortcutModifiers.Alt)) parts.Add("ALT");
        if (gesture.Modifiers.HasFlag(ShortcutModifiers.Shift)) parts.Add("SHIFT");
        if (gesture.Modifiers.HasFlag(ShortcutModifiers.Meta)) parts.Add("LOGO");
        parts.Add(gesture.Key switch
        {
            "Enter" => "Return", "Space" => "space", "PageUp" => "Page_Up", "PageDown" => "Page_Down",
            [var c] => char.ToLowerInvariant(c).ToString(),
            _ => gesture.Key
        });
        return string.Join('+', parts);
    }
}
