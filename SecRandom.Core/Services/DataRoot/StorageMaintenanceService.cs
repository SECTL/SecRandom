using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Services.Archive;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;

namespace SecRandom.Core.Services.DataRoot;

public sealed record StorageUsage(long Database, long Resources, long Plugins, long Backups, long Runtime,
    long Other, long Voice, long Reclaimable, int Unreadable)
{
    public long Total => Database + Resources + Plugins + Backups + Runtime + Other;
}

public sealed record DatabaseMaintenanceResult(int Checked, int Compacted, long Reclaimed, IReadOnlyList<string> Issues);

/// <summary>Inspects only application databases. Never use an extension alone to select files for cleanup.</summary>
public sealed class StorageMaintenanceService(ILogger<StorageMaintenanceService> logger) : BackgroundService
{
    private const long MiB = 1024 * 1024;
    private static readonly Regex GeneratedVoice = new(@"^.+_.+_[a-f0-9]{32}(_[a-f0-9]{12})?\.(wav|mp3)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex ManagedImage = new(@"[a-f0-9]{32}\.(?:png|jpe?g|webp|bmp|gif)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly EnumerationOptions SafeFiles = new()
    {
        RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
    };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken).ConfigureAwait(false);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                CleanVoiceCache(false);
                MaintainDatabases(compact: true, automatic: true, stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(error, "Background storage maintenance failed");
            }
            await Task.Delay(TimeSpan.FromDays(1), stoppingToken).ConfigureAwait(false);
        }
    }

    public StorageUsage Measure()
    {
        lock (DataArchiveService.OperationLock)
        {
            long database = 0, resources = 0, plugins = 0, backups = 0, runtime = 0, other = 0, free = 0;
            int unreadable = 0;
            foreach (var file in Files(Utils.DataRoot))
            {
                var category = Path.GetRelativePath(Utils.DataRoot, file.FullName).Split(Path.DirectorySeparatorChar)[0];
                switch (category)
                {
                    case "database": database += file.Length; break;
                    case "resources": resources += file.Length; break;
                    case "plugins": plugins += file.Length; break;
                    case "backup": backups += file.Length; break;
                    case "runtime": runtime += file.Length; break;
                    default: other += file.Length; break;
                }
            }
            foreach (var file in Databases())
            {
                try
                {
                    using var databaseFile = Open(file.FullName, false);
                    free += FreeBytes(databaseFile);
                }
                catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
                {
                    unreadable++;
                    logger.LogWarning(error, "Failed to inspect {Database}", file.Name);
                }
            }
            return new(database, resources, plugins, backups, runtime, other, VoiceFiles().Sum(file => file.Length), free, unreadable);
        }
    }

    public DatabaseMaintenanceResult MaintainDatabases(bool compact, bool automatic = false, CancellationToken token = default)
    {
        lock (DataArchiveService.OperationLock)
        {
            int count = 0, compacted = 0;
            long saved = 0;
            var issues = new List<string>();
            foreach (var file in Databases())
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    // Skip recently active databases on background passes and never create a missing database.
                    if (automatic && (file.LastWriteTimeUtc > DateTime.UtcNow.AddMinutes(-3) ||
                        File.GetLastWriteTimeUtc(file.FullName + "-wal") > DateTime.UtcNow.AddMinutes(-3))) continue;
                    using var db = Open(file.FullName, compact);
                    var free = FreeBytes(db);
                    if (automatic && (free < 8 * MiB || free < file.Length / 4)) continue;
                    using var command = db.CreateCommand();
                    command.CommandText = "PRAGMA quick_check";
                    if (command.ExecuteScalar() as string != "ok") throw new InvalidDataException(file.Name);
                    count++;
                    if (!compact || free == 0) continue;
                    var before = PageBytes(db);
                    command.CommandText = "VACUUM";
                    command.ExecuteNonQuery();
                    command.CommandText = "PRAGMA quick_check";
                    if (command.ExecuteScalar() as string != "ok") throw new InvalidDataException(file.Name);
                    saved += Math.Max(0, before - PageBytes(db));
                    compacted++;
                }
                catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    issues.Add(Path.GetRelativePath(Utils.DataRoot, file.FullName));
                    logger.LogWarning(error, "Database maintenance failed for {Database}", file.Name);
                }
            }
            return new(count, compacted, saved, issues);
        }
    }

    private static IEnumerable<FileInfo> Databases()
    {
        foreach (var name in new[] { "list/" + DrawStorage.Database, "list/roll_call.srl", "list/lottery.srl", "config/orchestration.sro", "texts/library.srtlib" })
        {
            var info = new FileInfo(Utils.GetPath(name.Replace('/', Path.DirectorySeparatorChar)));
            if (info.Exists && IsLocal(info.FullName)) yield return info;
        }
        foreach (var group in new[] { DrawStorage.History, "roll_call_history", "lottery_history" })
            foreach (var file in Files(Utils.GetPath("history", group), recursive: false))
                if (file.Extension.Equals(Utils.HistoryDatabaseExtension, StringComparison.OrdinalIgnoreCase)) yield return file;
    }

    private static SqliteConnection Open(string path, bool writable)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = writable ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,
            Pooling = false, DefaultTimeout = 1
        }.ToString());
        try { db.Open(); return db; }
        catch { db.Dispose(); throw; }
    }

    private static long FreeBytes(SqliteConnection db) => Scalar(db, "PRAGMA freelist_count") * Scalar(db, "PRAGMA page_size");
    private static long PageBytes(SqliteConnection db) => Scalar(db, "PRAGMA page_count") * Scalar(db, "PRAGMA page_size");
    private static long Scalar(SqliteConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static bool IsLocal(string path)
    {
        if (!DataRootPaths.IsSameOrNested(Utils.DataRoot, path)) return false;
        while (!DataRootPaths.PathEquals(path, Utils.DataRoot))
        {
            if (Path.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return false;
            path = Path.GetDirectoryName(path)!;
        }
        return true;
    }

    private static IEnumerable<FileInfo> Files(string path, bool recursive = true)
    {
        if (!Directory.Exists(path)) return [];
        if (!IsLocal(path)) throw new IOException(path);
        return new DirectoryInfo(path).EnumerateFiles("*", recursive ? SafeFiles : new EnumerationOptions
            { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false });
    }

    private static IEnumerable<FileInfo> VoiceFiles() => Files(Utils.GetPath("audio", "voice"), false)
        .Where(file => GeneratedVoice.IsMatch(file.Name));

    public long CleanVoiceCache(bool clearAll)
    {
        lock (DataArchiveService.OperationLock)
        {
            long retained = 0, removed = 0;
            var cutoff = DateTime.UtcNow.AddDays(-90);
            foreach (var file in VoiceFiles().OrderByDescending(file => file.LastWriteTimeUtc))
            {
                if (!clearAll && file.LastWriteTimeUtc >= cutoff && retained + file.Length <= 256 * MiB)
                {
                    retained += file.Length;
                    continue;
                }
                var length = file.Length;
                file.Delete();
                removed += length;
            }
            return removed;
        }
    }

    public IReadOnlyList<string> FindUnusedImages()
    {
        lock (DataArchiveService.OperationLock)
        {
            var candidates = Files(Utils.GetPath("images"), false)
                .Where(file => ManagedImage.Match(file.Name).Length == file.Name.Length &&
                               file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))
                .Select(file => file.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (candidates.Count == 0) return [];
            void Protect(string text)
            {
                foreach (Match match in ManagedImage.Matches(text)) candidates.Remove(match.Value);
            }
            // A previous version can still restore an avatar. Read every retained snapshot and change set.
            foreach (var file in Files(Utils.GetPath("list")))
            {
                if (file.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                    file.Name.EndsWith(".json.migrated", StringComparison.OrdinalIgnoreCase))
                {
                    Protect(File.ReadAllText(file.FullName));
                    continue;
                }
                if (!file.Name.EndsWith(".srl", StringComparison.OrdinalIgnoreCase) &&
                    !file.Name.EndsWith(".srl.migrated", StringComparison.OrdinalIgnoreCase)) continue;
                using var db = Open(file.FullName, false);
                using var query = db.CreateCommand();
                query.CommandText = "SELECT payload FROM members UNION ALL SELECT payload FROM attached_objects";
                if (Scalar(db, "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='roster_versions'") > 0)
                    query.CommandText += " UNION ALL SELECT snapshot_json FROM roster_versions UNION ALL SELECT changes_json FROM roster_versions";
                using var reader = query.ExecuteReader();
                while (reader.Read()) Protect(reader.GetString(0));
            }
            var settings = Utils.GetPath("config", "settings.json");
            if (File.Exists(settings)) Protect(File.ReadAllText(settings));
            return candidates.Order().ToArray();
        }
    }

    public int MoveUnusedImages(IReadOnlyList<string> confirmed)
    {
        lock (DataArchiveService.OperationLock)
        {
            var destination = Utils.GetPath("backup", "recovery", "images", $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
            if (!IsLocal(destination)) throw new IOException(destination);
            var moved = 0;
            foreach (var name in FindUnusedImages().Intersect(confirmed, StringComparer.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(destination);
                File.Move(Utils.GetPath("images", name), Path.Combine(destination, name));
                moved++;
            }
            return moved;
        }
    }
}
