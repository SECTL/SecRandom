using System.Text.Json;
using SecRandom.Core.Helpers;
using SecRandom.Shared;
using SecRandom.Shared.Abstraction;
using SecRandom.Shared.DataRoot;

namespace SecRandom.Core.Services.Draw;

/// <summary>旧目录和 v3 归档共用一套文件名映射。只移动可识别的文件，保留未知文件。</summary>
internal static class DrawFileMigration
{
    private static readonly object Gate = new();
    private const string MoveMarker = ".secrandom-draw.pending";
    private static readonly string[] HistorySuffixes =
    [
        Utils.HistoryDatabaseExtension + "-wal", Utils.HistoryDatabaseExtension + "-shm",
        Utils.HistoryDatabaseExtension + "-journal", Utils.HistoryDatabaseExtension,
        Utils.HistoryLegacyBackupExtension, ".json"
    ];

    private static string OldHistory(bool stock) => stock ? "lottery_history" : "roll_call_history";
    private static string OldRecord(bool stock) => stock ? "lottery_record_" : "roll_call_record_";

    internal static void Migrate(string history, string? state = null, bool importing = false)
    {
        lock (Gate)
        {
            foreach (var stock in new[] { false, true })
            {
                var old = Path.Combine(history, OldHistory(stock));
                if (Directory.Exists(old))
                {
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var path in Directory.EnumerateFiles(old))
                    {
                        var file = Path.GetFileName(path);
                        var suffix = !importing && file.EndsWith(MoveMarker, StringComparison.Ordinal)
                            ? MoveMarker : HistorySuffixes.FirstOrDefault(s => file.EndsWith(s, StringComparison.Ordinal));
                        if (suffix is not null && ProfileConfigBase.IsValidProfileName(file[..^suffix.Length]))
                            names.Add(file[..^suffix.Length]);
                    }
                    foreach (var name in names) MigrateHistory(history, name, stock, importing);
                    if (!Directory.EnumerateFileSystemEntries(old).Any()) Directory.Delete(old);
                }
                if (!Directory.Exists(state)) continue;
                foreach (var source in Directory.EnumerateFiles(state, OldRecord(stock) + "*.json").ToArray())
                    MigrateRecord(source, stock, importing);
            }
        }
    }

    internal static void MigrateHistory(string history, string name, bool stock, bool importing = false)
    {
        var source = Path.Combine(history, OldHistory(stock), name);
        var target = Path.Combine(history, DrawStorage.History, DrawStorage.Key(name, stock));
        if (!Directory.Exists(Path.GetDirectoryName(source))) return;
        lock (Gate)
        {
            // 主文件与 WAL 一起迁移，避免把旧日志应用到已有的新库。
            var pending = HistorySuffixes.Where(s => File.Exists(source + s)).ToArray();
            var marker = source + MoveMarker;
            var resuming = !importing && File.Exists(marker);
            if (pending.Length == 0)
            {
                if (resuming) File.Delete(marker);
                return;
            }
            // 只有本次迁移留下的标记才允许续传，不能把旧库的 WAL 配给另一份数据库。
            var conflict = (resuming ? pending : HistorySuffixes).Any(s => File.Exists(target + s));
            if (conflict) target = ConflictPath(source, importing);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var track = !importing && !conflict && pending.Length > 1;
            if (track && !resuming) File.Open(marker, FileMode.CreateNew, FileAccess.Write).Dispose();
            var moved = new Stack<string>();
            try
            {
                foreach (var suffix in pending)
                {
                    File.Move(source + suffix, target + suffix);
                    moved.Push(suffix);
                }
            }
            catch
            {
                while (moved.TryPop(out var suffix)) File.Move(target + suffix, source + suffix);
                throw;
            }
            if (track || resuming) File.Delete(marker);
        }
    }

    private static string ConflictPath(string source, bool importing)
    {
        if (importing) throw new InvalidDataException($"备份中的新旧抽取数据重名：{Path.GetFileName(source)}");
        // 重复升级时沿用当前文件，把旧档案和它的日志一起留给用户核对。
        return Utils.GetFilePath("backup", "recovery", "draw", Guid.NewGuid().ToString("N"),
            Path.GetFileName(Path.GetDirectoryName(source))!, Path.GetFileName(source));
    }

    internal static string RecordPath(string name, bool stock)
    {
        var component = RecordName(name);
        var source = Utils.GetPath("TEMP", OldRecord(stock) + component.Replace(' ', '_') + ".json");
        if (File.Exists(source))
        {
            lock (Gate)
                if (File.Exists(source)) MigrateRecord(source, stock);
        }
        return Utils.GetPath("TEMP", DrawStorage.RecordPrefix + DrawStorage.Prefix(stock) + component + ".json");
    }

    internal static string RecordName(string name)
    {
        var value = string.IsNullOrWhiteSpace(name) ? "default" : name.Trim();
        foreach (var invalid in Path.GetInvalidFileNameChars()) value = value.Replace(invalid, '_');
        return value;
    }

    private static void MigrateRecord(string source, bool stock, bool importing = false)
    {
        var file = Path.GetFileNameWithoutExtension(source)[OldRecord(stock).Length..];
        // 旧版把空格替换为下划线。仅在内容与文件名吻合时恢复原名。
        try
        {
            using var stream = SharedFileReader.OpenRead(source);
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("listName", out var property) &&
                property.ValueKind == JsonValueKind.String && property.GetString() is { } name &&
                RecordName(name).Replace(' ', '_') == file) file = RecordName(name);
        }
        catch (JsonException) { /* 保留原文件内容，沿用读取服务的错误处理。 */ }
        var target = Path.Combine(Path.GetDirectoryName(source)!, DrawStorage.RecordPrefix + DrawStorage.Prefix(stock) + file + ".json");
        File.Move(source, File.Exists(target) ? ConflictPath(source, importing) : target);
    }

    internal static string ArchivePath(string path, ISet<string> recordPaths)
    {
        foreach (var stock in new[] { false, true })
        {
            var prefix = DrawStorage.Prefix(stock);
            var copies = $"list/{DrawStorage.LegacyCopies}/{prefix}";
            if (path.StartsWith(copies, StringComparison.Ordinal))
                return $"list/{(stock ? "lottery_list" : "roll_call_list")}/{path[copies.Length..]}";
            var history = $"history/{DrawStorage.History}/{prefix}";
            if (path.StartsWith(history, StringComparison.Ordinal))
                return $"history/{OldHistory(stock)}/{path[history.Length..]}";
            var record = $"TEMP/{DrawStorage.RecordPrefix}{prefix}";
            if (path.StartsWith(record, StringComparison.Ordinal))
            {
                var file = path[record.Length..];
                var legacy = $"TEMP/{OldRecord(stock)}{file.Replace(' ', '_')}";
                // 先为原名不含空格的名单保留路径，其余重名条目使用含空格的文件名。
                return recordPaths.Add(legacy) ? legacy : $"TEMP/{OldRecord(stock)}{file}";
            }
        }
        return path;
    }
}
