using Microsoft.Data.Sqlite;
using SecRandom.Core.Enums;

namespace SecRandom.Core.Services.Profiles;

internal static partial class ProfileRosterDatabase
{
    // 布局切换和改名都只更新行键，版本号及其引用保持不变。
    internal static bool MoveLayout(DrawListKey from, DrawListKey to, StoredRosterRules? rules,
        long? restoreVersion, string? expectedHash, Action moveRelatedData)
    {
        var path = ProfileRosterPaths.DatabasePath(from.Name, from.Kind);
        if (from.Kind == to.Kind || !File.Exists(path) || !IsCurrentDatabaseFile(path) ||
            ProfileRosterPaths.HasLegacyFiles(from.Name, from.Kind) || ProfileRosterPaths.HasLegacyFiles(to.Name, to.Kind))
            return false;
        using var connection = Open(path, SqliteOpenMode.ReadWrite);
        using var transaction = connection.BeginTransaction();
        var source = StorageKey(from.Name, from.Kind);
        var target = StorageKey(to.Name, to.Kind);
        if (ReadSnapshot(connection, transaction, target) is not null) return false;
        var current = ReadSnapshot(connection, transaction, source);
        if (current is null || expectedHash is not null &&
            expectedHash != ComputeSnapshotHash(current.Members, current.AttachedObjects)) return false;

        // 跨布局还原时需要知道每个旧版本的原始布局。已标记的版本维持原值。
        Execute(connection, transaction, """
            UPDATE roster_versions SET snapshot_json = json_insert(snapshot_json, '$.is_prize', json($stock))
            WHERE profile_name = $old AND json_type(snapshot_json, '$.is_prize') IS NULL;
            """, ("$old", source), ("$stock", from.IsPrize ? "true" : "false"));
        RenameKey(connection, transaction, source, target);
        if (restoreVersion is { } id)
        {
            var restored = ReadRestoreTarget(connection, transaction, target, id, current);
            if (restored?.IsPrize != to.IsPrize) return false;
            SaveSnapshot(connection, transaction, target, restored.Members, restored.AttachedObjects, current,
                RosterChangeSource.Restore, id, true);
        }
        else
        {
            ArgumentNullException.ThrowIfNull(rules);
            var attached = new Dictionary<Guid, object?>(current.AttachedObjects) { [StoredRosterRules.AttachmentId] = rules };
            SaveSnapshot(connection, transaction, target, current.Members, attached, current,
                RosterChangeSource.ManualEdit, null, true);
        }
        moveRelatedData();
        transaction.Commit();
        return true;
    }
}
