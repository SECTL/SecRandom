namespace SecRandom.Shared.DataRoot;

/// <summary>Stable v3 logical names are independent of the on-disk layout.</summary>
public static class DataStorageLayout
{
    private const string Marker = "database/layout-v1";
    private const string Journal = ".secrandom-layout-v1.pending";
    private const string PluginStage = ".secrandom-plugins-v1";

    // Journal indices are stable. Append only. Move children before parents.
    private static readonly (string Source, string Target)[] Moves =
    [
        ("plugins", PluginStage), (PluginStage, "plugins/installed"),
        ("config/plugins", "plugins/configs"), ("plugins-off", "plugins/disabled"),
        ("audio/voice", "runtime/voice"), ("audio", "resources/audio"),
        ("config", "database/config"), ("list", "database/list"), ("history", "database/history"),
        ("TEMP", "database/state"), ("proofs", "database/proofs"), ("texts", "database/texts"),
        ("images", "resources/images"), ("animations", "resources/animations"),
        ("Language", "resources/Language"), ("CSES", "resources/courses"),
        ("logs", "runtime/logs"), ("crashes", "runtime/crashes"), ("cache", "runtime/cache"),
        ("updates", "runtime/updates"), (".transfer-export", "runtime/temp/.transfer-export"),
        (".import-staging", "runtime/temp/.import-staging")
    ];

    public static bool IsCurrent(string root) => File.Exists(Path.Combine(root, Marker));

    public static string Resolve(string root, params string[] segments)
    {
        var path = Path.Combine(segments);
        if (path.Length == 0 || !IsCurrent(root)) return Path.Combine(root, path);
        return Path.Combine(root, MapLegacyPath(path));
    }

    // Also used to compare a legacy directory with an already upgraded copy without modifying either.
    internal static string MapLegacyPath(string path)
    {
        var logical = path.Replace('\\', '/');
        foreach (var (source, target) in Moves)
        {
            if (source == PluginStage) continue;
            if (logical.Equals(source, StringComparison.OrdinalIgnoreCase) ||
                logical.StartsWith(source + "/", StringComparison.OrdinalIgnoreCase))
            {
                var mapped = (target == PluginStage ? "plugins/installed" : target) + logical[source.Length..];
                return mapped.Replace('/', Path.DirectorySeparatorChar);
            }
        }
        return path;
    }

    /// <summary>Same-volume renames keep files intact. Record each intent durably before moving it.</summary>
    public static void Prepare(string root)
    {
        Directory.CreateDirectory(root);
        var marker = Path.Combine(root, Marker);
        var journal = Path.Combine(root, Journal);
        CheckPath(root, ".secrandom-layout.lock");
        using var lease = new FileStream(Path.Combine(root, ".secrandom-layout.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        CheckPath(root, Marker);
        CheckPath(root, Journal);
        if (IsCurrent(root))
        {
            foreach (var (_, target) in Moves) CheckPath(root, target);
            CheckPath(root, "backup");
            if (File.ReadAllText(marker) != "1") throw new InvalidDataException(marker);
            File.Delete(journal);
            return;
        }
        if (File.Exists(journal)) RollBack(root, journal);
        CheckPath(root, "backup");
        if (Path.Exists(Path.Combine(root, PluginStage))) throw new IOException(PluginStage);
        // A copied root may have lost just the marker. Do not nest an existing installed tree again.
        var pluginsAlreadyGrouped = (Directory.Exists(Path.Combine(root, "database/config")) ||
                                     Directory.Exists(Path.Combine(root, "database/list"))) &&
                                    new[] { "installed", "configs", "disabled" }.Any(name =>
                                        Directory.Exists(Path.Combine(root, "plugins", name)));
        try
        {
            using (var log = new FileStream(journal, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                for (var i = 0; i < Moves.Length; i++)
                {
                    var (source, target) = Moves[i];
                    CheckPath(root, source);
                    if (source == "plugins" && pluginsAlreadyGrouped) continue;
                    var from = Path.Combine(root, source);
                    if (!Directory.Exists(from)) continue;
                    CheckPath(root, target);
                    var to = Path.Combine(root, target);
                    if (Path.Exists(to)) throw new IOException(to);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    log.WriteByte(checked((byte)i));
                    log.Flush(true);
                    Directory.Move(from, to);
                    if (!Directory.Exists(to) || Directory.Exists(from)) throw new IOException(to);
                }
            }
            foreach (var (_, target) in Moves) CheckPath(root, target);
            Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
            var temp = marker + ".tmp";
            CheckPath(root, Marker + ".tmp");
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.WriteByte((byte)'1');
                file.Flush(true);
            }
            File.Move(temp, marker);
        }
        catch
        {
            if (File.Exists(journal)) RollBack(root, journal);
            throw;
        }
        File.Delete(journal);
    }

    private static void RollBack(string root, string journal)
    {
        using (var log = new FileStream(journal, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            while (log.Length > 0)
            {
                log.Position = log.Length - 1;
                var index = log.ReadByte();
                if (index < 0 || index >= Moves.Length) throw new InvalidDataException(journal);
                var (source, target) = Moves[index];
                CheckPath(root, source);
                CheckPath(root, target);
                var from = Path.Combine(root, source);
                var to = Path.Combine(root, target);
                if (Directory.Exists(to))
                {
                    if (source == "plugins" && Directory.Exists(from)) Directory.Delete(from, false);
                    Directory.Move(to, from);
                }
                else if (!Directory.Exists(from)) throw new IOException(from);
                log.SetLength(log.Length - 1);
                log.Flush(true);
            }
        }
        File.Delete(journal);
    }

    private static void CheckPath(string root, string relative)
    {
        foreach (var segment in relative.Split('/'))
        {
            root = Path.Combine(root, segment);
            if (Path.Exists(root) && (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(root);
        }
    }
}
