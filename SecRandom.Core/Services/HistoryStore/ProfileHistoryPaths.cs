using SecRandom.Core.Enums;
using SecRandom.Core.Services.Draw;
using SecRandom.Shared;
using SecRandom.Shared.Abstraction;
using SecRandom.Shared.DataRoot;

namespace SecRandom.Core.Services.HistoryStore;

/// <summary>所有抽取历史共用一个目录，文件名按字段布局和名单原名区分。</summary>
internal static class ProfileHistoryPaths
{
    private static string Resolve(string name, HistoryGroupKind kind, string extension)
    {
        var stock = kind == HistoryGroupKind.Lottery;
        DrawFileMigration.MigrateHistory(Utils.GetPath("history"), name, stock);
        return Utils.GetPath("history", DrawStorage.History, DrawStorage.Key(name, stock) + extension);
    }

    internal static string DatabasePath(string profileName, HistoryGroupKind kind) =>
        Resolve(profileName, kind, Utils.HistoryDatabaseExtension);

    internal static string LegacyJsonPath(string profileName, HistoryGroupKind kind) =>
        Resolve(profileName, kind, ".json");

    internal static string LegacyBackupPath(string profileName, HistoryGroupKind kind) =>
        Resolve(profileName, kind, Utils.HistoryLegacyBackupExtension);

    internal static bool Exists(string profileName, HistoryGroupKind kind) =>
        File.Exists(DatabasePath(profileName, kind)) || File.Exists(LegacyJsonPath(profileName, kind));

    internal static IReadOnlyList<string> EnumerateLegacyJsonNames(HistoryGroupKind kind) => Enumerate(kind, true);

    internal static IReadOnlyList<string> EnumerateProfileNames(HistoryGroupKind kind) => Enumerate(kind, false);

    private static IReadOnlyList<string> Enumerate(HistoryGroupKind kind, bool jsonOnly)
    {
        DrawFileMigration.Migrate(Utils.GetPath("history"));
        var directory = Utils.GetPath("history", DrawStorage.History);
        if (!Directory.Exists(directory)) return [];
        var prefix = DrawStorage.Prefix(kind == HistoryGroupKind.Lottery);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(directory, prefix + "*"))
        {
            var extension = Path.GetExtension(path);
            if (!extension.Equals(".json", StringComparison.OrdinalIgnoreCase) &&
                (jsonOnly || !extension.Equals(Utils.HistoryDatabaseExtension, StringComparison.OrdinalIgnoreCase))) continue;
            var name = Path.GetFileNameWithoutExtension(path)[prefix.Length..];
            if (ProfileConfigBase.IsValidProfileName(name)) names.Add(name);
        }
        return names.OrderBy(name => name, StringComparer.Ordinal).ToArray();
    }

    /// <summary>改名档案：数据库、未迁移的 JSON 与迁移备份都要跟着换名，避免同名档案被下一次加载迁移覆盖。</summary>
    internal static void Rename(string oldName, string newName, HistoryGroupKind kind)
    {
        var oldDatabase = DatabasePath(oldName, kind);
        var newDatabase = DatabasePath(newName, kind);
        MoveIfExists(oldDatabase, newDatabase);
        MoveIfExists(oldDatabase + "-wal", newDatabase + "-wal");
        MoveIfExists(oldDatabase + "-shm", newDatabase + "-shm");
        MoveIfExists(oldDatabase + "-journal", newDatabase + "-journal");
        MoveIfExists(LegacyJsonPath(oldName, kind), LegacyJsonPath(newName, kind));
        MoveIfExists(LegacyBackupPath(oldName, kind), LegacyBackupPath(newName, kind));
    }

    internal static bool HasAny(string profileName, HistoryGroupKind kind) =>
        Exists(profileName, kind) || File.Exists(LegacyBackupPath(profileName, kind));

    /// <summary>Moves a history archive between draw kinds while retaining database sidecars and legacy backups.</summary>
    internal static void Move(string profileName, HistoryGroupKind source, HistoryGroupKind target)
    {
        if (source == target)
            return;

        MoveIfExists(DatabasePath(profileName, source), DatabasePath(profileName, target));
        MoveIfExists(DatabasePath(profileName, source) + "-wal", DatabasePath(profileName, target) + "-wal");
        MoveIfExists(DatabasePath(profileName, source) + "-shm", DatabasePath(profileName, target) + "-shm");
        MoveIfExists(DatabasePath(profileName, source) + "-journal", DatabasePath(profileName, target) + "-journal");
        MoveIfExists(LegacyJsonPath(profileName, source), LegacyJsonPath(profileName, target));
        MoveIfExists(LegacyBackupPath(profileName, source), LegacyBackupPath(profileName, target));
    }

    /// <summary>删除档案（含迁移备份）。</summary>
    internal static void Delete(string profileName, HistoryGroupKind kind)
    {
        var database = DatabasePath(profileName, kind);
        DeleteIfExists(database + "-wal");
        DeleteIfExists(database + "-shm");
        DeleteIfExists(database + "-journal");
        DeleteIfExists(DatabasePath(profileName, kind));
        DeleteIfExists(LegacyJsonPath(profileName, kind));
        DeleteIfExists(LegacyBackupPath(profileName, kind));
    }

    private static void MoveIfExists(string source, string target)
    {
        if (!File.Exists(source))
            return;

        File.Move(source, target);
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }
}
