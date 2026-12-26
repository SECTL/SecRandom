using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Enums;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;

namespace SecRandom.Core.Services.Profiles;

internal static partial class ProfileRosterDatabase
{
    private static readonly object MigrationGate = new();

    internal static string SplitName(ProfileRosterKind kind) =>
        kind == ProfileRosterKind.Lottery ? "lottery.srl" : "roll_call.srl";

    private static string SplitPath(ProfileRosterKind kind) => Utils.GetPath("list", SplitName(kind));

    private static void TryMergeSplitDatabase(ProfileRosterKind kind, ILogger logger)
    {
        var source = SplitPath(kind);
        if (!File.Exists(source)) return;
        lock (MigrationGate)
        {
            if (!File.Exists(source)) return;
            try
            {
                var target = Utils.GetFilePath("list", DrawStorage.Database);
                MergeSplitDatabase(source, target, kind);
                // 先提交再归档。提交后进程中断时，下次只处理尚未导入的名单。
                var recovery = Utils.GetDirectoryPath("backup", "recovery", "draw");
                var backup = Path.Combine(recovery, $"{SplitName(kind)}.{Guid.NewGuid():N}.migrated");
                File.Move(source, backup);
                foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
                    if (File.Exists(source + suffix)) File.Move(source + suffix, backup + suffix);
            }
            catch (Exception error) when (error is SqliteException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                logger.LogWarning(error, "合并旧抽取名单库失败，保留原件：{Path}", source);
            }
        }
    }

    // 导入前在暂存区转换，失败时尚未替换正在使用的数据目录。原 ZIP 保留了旧格式。
    internal static void MergeArchiveLists(string directory)
    {
        var target = Path.Combine(directory, DrawStorage.Database);
        if (File.Exists(target) && (!IsCurrentDatabaseFile(target) ||
            File.Exists(Path.Combine(directory, SplitName(ProfileRosterKind.RollCall))) ||
            File.Exists(Path.Combine(directory, SplitName(ProfileRosterKind.Lottery)))))
            throw new InvalidDataException("备份中的抽取名单库格式无效或与旧库冲突。");
        foreach (var kind in new[] { ProfileRosterKind.RollCall, ProfileRosterKind.Lottery })
        {
            var source = Path.Combine(directory, SplitName(kind));
            if (!File.Exists(source)) continue;
            try { MergeSplitDatabase(source, target, kind); }
            catch (SqliteException error)
            {
                throw new InvalidDataException($"无法读取备份中的旧名单库：{SplitName(kind)}", error);
            }
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" }) File.Delete(source + suffix);
        }
    }

    private static void MergeSplitDatabase(string source, string target, ProfileRosterKind kind)
    {
        bool versions;
        using (var input = Open(source, SqliteOpenMode.ReadOnly))
        {
            var meta = ReadMeta(input);
            if (meta.GetValueOrDefault("format") != "SecRandomRosterDatabase/v2" ||
                meta.GetValueOrDefault("schema_version") != "2" || meta.GetValueOrDefault("kind") != kind.ToString())
                throw new InvalidDataException($"无法识别旧名单库：{source}");
            using var check = input.CreateCommand();
            check.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='roster_versions'";
            versions = check.ExecuteScalar() is not null;
        }
        if (File.Exists(target))
        {
            if (!IsCurrentDatabaseFile(target))
                throw new InvalidDataException($"无法识别抽取名单库：{target}");
            CopyLayout(source, target, kind, importing: true, versions);
            return;
        }

        // 首次建库也要原子提交。坏表导致回滚时，SQLite 会留下空文件，不能让它挡住另一份名单库。
        var pending = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            CopyLayout(source, pending, kind, importing: true, versions);
            File.Move(pending, target);
        }
        finally
        {
            File.Delete(pending);
        }
    }

    // 归档使用旧版 v3 的逻辑路径和 v2 表结构，磁盘上只维护 draw.srl。
    internal static bool ExportArchiveList(string snapshot, string target, ProfileRosterKind kind)
    {
        if (!IsCurrentDatabaseFile(snapshot)) throw new InvalidDataException("无法识别抽取名单库。");
        return CopyLayout(snapshot, target, kind, importing: false, versions: true);
    }

    private static bool CopyLayout(string source, string target, ProfileRosterKind kind, bool importing, bool versions)
    {
        using var db = Open(target, SqliteOpenMode.ReadWriteCreate);
        using (var attach = db.CreateCommand())
        {
            attach.CommandText = "ATTACH DATABASE $file AS origin";
            attach.Parameters.AddWithValue("$file", source);
            attach.ExecuteNonQuery();
        }
        using var tx = db.BeginTransaction(deferred: true);
        EnsureSchema(db, tx, importing ? null : kind);
        var prefix = DrawStorage.Prefix(kind == ProfileRosterKind.Lottery);
        Execute(db, tx, "CREATE TEMP TABLE names(old_name TEXT PRIMARY KEY, new_name TEXT UNIQUE)");
        Execute(db, tx, importing
            ? """
              INSERT INTO names SELECT profile_name, $prefix || profile_name FROM origin.profiles AS src
              WHERE NOT EXISTS(SELECT 1 FROM main.profiles WHERE profile_name = $prefix || src.profile_name)
              """
            : """
              INSERT INTO names SELECT profile_name, substr(profile_name,3) FROM origin.profiles
              WHERE substr(profile_name,1,2) = $prefix
              """, ("$prefix", prefix));
        using var check = db.CreateCommand();
        check.Transaction = tx;
        check.CommandText = "SELECT 1 FROM names LIMIT 1";
        var hasRows = check.ExecuteScalar() is not null;
        Execute(db, tx, """
            INSERT INTO main.profiles SELECT new_name FROM names;
            INSERT INTO main.members SELECT new_name,ordinal,record_id,[exists],id,name,gender,group_name,tags,count,weight,payload
                FROM origin.members JOIN names ON profile_name=old_name;
            INSERT INTO main.attached_objects SELECT new_name,control_id,payload
                FROM origin.attached_objects JOIN names ON profile_name=old_name;
            """);
        // 两个原库都可能从版本 1 开始。碰撞时整体平移，前驱与还原来源也必须指向同一份名单。
        if (versions)
            Execute(db, tx, """
                WITH shift(delta) AS (
                    SELECT CASE WHEN EXISTS(SELECT 1 FROM origin.roster_versions JOIN main.roster_versions USING(version_id))
                        THEN COALESCE((SELECT MAX(version_id) FROM main.roster_versions),0) ELSE 0 END
                )
                INSERT INTO main.roster_versions(version_id,profile_name,previous_version_id,changed_at_utc,source,
                    related_version_id,added_count,removed_count,modified_count,content_hash,snapshot_json,changes_json)
                SELECT v.version_id+delta,n.new_name,p.version_id+delta,v.changed_at_utc,v.source,r.version_id+delta,
                    v.added_count,v.removed_count,v.modified_count,v.content_hash,v.snapshot_json,v.changes_json
                FROM origin.roster_versions v JOIN names n ON v.profile_name=n.old_name CROSS JOIN shift
                LEFT JOIN origin.roster_versions p ON v.previous_version_id=p.version_id AND v.profile_name=p.profile_name
                LEFT JOIN origin.roster_versions r ON v.related_version_id=r.version_id AND v.profile_name=r.profile_name;
                """);
        tx.Commit();
        return hasRows;
    }
}
