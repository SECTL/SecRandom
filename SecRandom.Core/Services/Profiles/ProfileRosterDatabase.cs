using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums;
using SecRandom.Core.Helpers;
using SecRandom.Core.Models;
using SecRandom.Core.Models.Profiles;
using SecRandom.Core.Services.Config;
using SecRandom.Shared.Models.Profile;
using SecRandom.Shared.DataRoot;
using SecRandom.Shared;

namespace SecRandom.Core.Services.Profiles;

/// <summary>
/// SQLite persistence for draw lists. Only the storage boundary encodes layout and name into a row key.
/// </summary>
internal static partial class ProfileRosterDatabase
{
    internal static IEnumerable<DrawListKey> GetRosterKeys(ILogger logger, out bool complete)
    {
        var members = GetProfileNames(ProfileRosterKind.RollCall, logger, out var membersRead);
        var stock = GetProfileNames(ProfileRosterKind.Lottery, logger, out var stockRead);
        complete = membersRead && stockRead;
        return members.Select(name => new DrawListKey(name, false)).Concat(stock.Select(name => new DrawListKey(name, true)));
    }

    private const int SchemaVersion = 3;
    private const string FormatMarker = "SecRandomRosterDatabase/v3";

    private static string StorageKey(string name, ProfileRosterKind kind) =>
        DrawStorage.Key(name, kind == ProfileRosterKind.Lottery);

    internal static object? ReadRules(DrawListKey key)
    {
        var path = ProfileRosterPaths.DatabasePath(key.Kind);
        if (!File.Exists(path))
            return null;
        using var connection = Open(path, SqliteOpenMode.ReadOnly);
        if (!IsCurrentDatabase(connection))
            return null;
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload FROM attached_objects WHERE profile_name = $name AND control_id = $id";
        command.Parameters.AddWithValue("$name", StorageKey(key.Name, key.Kind));
        command.Parameters.AddWithValue("$id", StoredRosterRules.AttachmentId.ToString("D"));
        return command.ExecuteScalar() is string payload ? DeserializeAttached(payload) : null;
    }

    internal static bool CreateWithRules(DrawListKey key, StoredRosterRules rules, IReadOnlyList<RosterSeedRow> rows,
        ILogger logger)
    {
        // 首个版本也要保留当前抽取方式隐藏的模板字段，方便日后切换回来。
        var members = rows.Select(row => WriteStudent(new Student
        {
            RecordId = Guid.NewGuid(), Name = row.Name, Group = row.Group ?? string.Empty
        }) with { Count = row.Count ?? 1, Weight = row.Weight ?? 1 }).ToArray();
        return WriteSnapshot(key.Name, key.Kind, members, new Dictionary<Guid, object?> { [StoredRosterRules.AttachmentId] = rules },
            logger, rows.Count == 0 ? RosterChangeSource.Create : RosterChangeSource.Import, null, true, createOnly: true);
    }

    internal static void UpdateRules(DrawListKey key, StoredRosterRules rules, ILogger logger)
    {
        ProfileConfigNameIsValid(key.Name);
        var path = ProfileRosterPaths.DatabasePath(key.Kind);
        if (!File.Exists(path) || !IsCurrentDatabaseFile(path))
            throw new InvalidOperationException("名单不存在或数据库不可用。");
        using var connection = Open(path, SqliteOpenMode.ReadWrite);
        using var transaction = connection.BeginTransaction();
        EnsureSchema(connection, transaction);
        var storageKey = StorageKey(key.Name, key.Kind);
        var previous = ReadSnapshot(connection, transaction, storageKey)
            ?? throw new InvalidOperationException("名单已不存在。");
        var attached = new Dictionary<Guid, object?>(previous.AttachedObjects) { [StoredRosterRules.AttachmentId] = rules };
        Execute(connection, transaction, "INSERT OR REPLACE INTO attached_objects(profile_name, control_id, payload) VALUES($name, $id, $payload)",
            ("$name", storageKey), ("$id", StoredRosterRules.AttachmentId.ToString("D")),
            ("$payload", JsonSerializer.Serialize(rules, ConfigServiceBase.JsonOptions)));
        var history = ResolveRosterHistorySettings();
        if (history.Enabled)
        {
            var hash = ComputeSnapshotHash(previous.Members, attached);
            if (hash != ComputeSnapshotHash(previous.Members, previous.AttachedObjects))
                WriteVersion(connection, transaction, storageKey, previous.Members, attached, previous, hash,
                    RosterChangeSource.ManualEdit, null, history);
        }
        transaction.Commit();
        logger.LogInformation("已更新名单抽取规则，类别={Kind}。", key.Kind);
    }

    internal static StudentList LoadStudentList(string profileName, ILogger logger)
    {
        var list = new StudentList(profileName);
        var snapshot = LoadSnapshot(profileName, ProfileRosterKind.RollCall, logger, list);
        if (snapshot is null)
            return list;

        foreach (var row in snapshot.Members)
            list.Students.Add(ReadStudent(row));
        list.AttachedObjects = new Dictionary<Guid, object?>(snapshot.AttachedObjects);
        if (ProfileRecordIdentity.Normalize(list))
            SaveStudentList(list, logger, writeHistory: false);
        return list;
    }

    internal static PrizeList LoadPrizeList(string profileName, ILogger logger)
    {
        var list = new PrizeList(profileName);
        var snapshot = LoadSnapshot(profileName, ProfileRosterKind.Lottery, logger, list);
        if (snapshot is null)
            return list;

        foreach (var row in snapshot.Members)
            list.Prizes.Add(ReadPrize(row));
        list.AttachedObjects = new Dictionary<Guid, object?>(snapshot.AttachedObjects);
        if (ProfileRecordIdentity.Normalize(list))
            SavePrizeList(list, logger, writeHistory: false);
        return list;
    }

    internal static void SaveStudentList(StudentList list, ILogger logger,
        RosterChangeSource source = RosterChangeSource.ManualEdit, long? relatedVersionId = null, bool writeHistory = true)
    {
        ConfigReadGuard.EnsureWritable(list);
        ProfileRecordIdentity.Normalize(list);
        WriteSnapshot(list.Name, ProfileRosterKind.RollCall,
            list.Students.Select(WriteStudent).ToArray(), list.AttachedObjects, logger, source, relatedVersionId, writeHistory);
    }

    internal static void SavePrizeList(PrizeList list, ILogger logger,
        RosterChangeSource source = RosterChangeSource.ManualEdit, long? relatedVersionId = null, bool writeHistory = true)
    {
        ConfigReadGuard.EnsureWritable(list);
        ProfileRecordIdentity.Normalize(list);
        WriteSnapshot(list.Name, ProfileRosterKind.Lottery,
            list.Prizes.Select(WritePrize).ToArray(), list.AttachedObjects, logger, source, relatedVersionId, writeHistory);
    }

    internal static IReadOnlyList<RosterVersionEntry> GetVersions(string profileName, ProfileRosterKind kind, ILogger logger)
    {
        ProfileConfigNameIsValid(profileName);
        var path = ProfileRosterPaths.DatabasePath(kind);
        if (!File.Exists(path) || !HasSqliteHeader(path))
            return [];

        try
        {
            using var connection = Open(path, SqliteOpenMode.ReadWrite);
            if (!IsCurrentDatabase(connection))
                return [];
            using (var schemaTransaction = connection.BeginTransaction())
            {
                EnsureSchema(connection, schemaTransaction);
                schemaTransaction.Commit();
            }
            using var read = connection.BeginTransaction(deferred: true);
            var current = ReadSnapshot(connection, read, StorageKey(profileName, kind));
            var currentHash = current is null ? null : ComputeSnapshotHash(current.Members, current.AttachedObjects);
            using var command = connection.CreateCommand();
            command.Transaction = read;
            command.CommandText = "SELECT version_id, previous_version_id, changed_at_utc, source, related_version_id, added_count, removed_count, modified_count, content_hash, changes_json FROM roster_versions WHERE profile_name = $name ORDER BY version_id DESC";
            command.Parameters.AddWithValue("$name", StorageKey(profileName, kind));
            using var reader = command.ExecuteReader();
            var entries = new List<RosterVersionEntry>();
            var isLatest = true;
            while (reader.Read())
            {
                var changes = JsonSerializer.Deserialize<List<RosterVersionMemberChange>>(reader.GetString(9), ConfigServiceBase.JsonOptions) ?? [];
                var isCurrent = isLatest && string.Equals(currentHash, reader.GetString(8), StringComparison.Ordinal);
                // 自动补齐的名单规则不产生人为编辑记录；升级前的最后一个快照仍是当前版本。
                if (isLatest && !isCurrent && current?.AttachedObjects.ContainsKey(StoredRosterRules.AttachmentId) == true)
                {
                    var beforeMigration = new Dictionary<Guid, object?>(current.AttachedObjects);
                    beforeMigration.Remove(StoredRosterRules.AttachmentId);
                    isCurrent = ComputeSnapshotHash(current.Members, beforeMigration) == reader.GetString(8);
                }
                entries.Add(new RosterVersionEntry(
                    reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetInt64(1),
                    DateTime.Parse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    Enum.TryParse<RosterChangeSource>(reader.GetString(3), out var source) ? source : RosterChangeSource.ManualEdit,
                    reader.IsDBNull(4) ? null : reader.GetInt64(4), reader.GetInt32(5), reader.GetInt32(6), reader.GetInt32(7),
                    reader.GetString(8), changes) { IsCurrent = isCurrent });
                isLatest = false;
            }
            return entries;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "读取名单修改记录失败：名单={ProfileName}，类型={Kind}", profileName, kind);
            throw;
        }
    }

    internal static IDisposable UseChangeSource(RosterChangeSource source)
    {
        var previous = _nextSource.Value;
        _nextSource.Value = source;
        return new SourceScope(previous);
    }

    internal static void ClearVersions(ILogger logger)
    {
        var path = Utils.GetPath("list", DrawStorage.Database);
        if (!File.Exists(path) || !HasSqliteHeader(path) || !IsCurrentDatabaseFile(path))
            return;

        using var connection = Open(path, SqliteOpenMode.ReadWrite);
        using var transaction = connection.BeginTransaction();
        EnsureSchema(connection, transaction);
        Execute(connection, transaction, "DELETE FROM roster_versions");
        transaction.Commit();
        logger.LogInformation("已清空所有抽取名单的修改记录。");
    }

    internal static RosterRestorePreview? PreviewRestore(string profileName, ProfileRosterKind kind, long versionId)
    {
        ProfileConfigNameIsValid(profileName);
        var path = ProfileRosterPaths.DatabasePath(kind);
        if (!File.Exists(path) || !HasSqliteHeader(path)) return null;
        using var connection = Open(path, SqliteOpenMode.ReadOnly);
        if (!IsCurrentDatabase(connection)) return null;
        using var transaction = connection.BeginTransaction(deferred: true);
        var current = ReadSnapshot(connection, transaction, StorageKey(profileName, kind));
        if (current is null) return null;
        var target = ReadRestoreTarget(connection, transaction, StorageKey(profileName, kind), versionId, current);
        return target is null ? null : new RosterRestorePreview(
            ComputeSnapshotHash(current.Members, current.AttachedObjects), current.Members.Count, target.Members.Count,
            ComputeChanges(current, target.Members, target.AttachedObjects)) { IsPrize = target.IsPrize };
    }

    private static RosterSnapshot? ReadRestoreTarget(SqliteConnection connection, SqliteTransaction transaction,
        string profileName, long versionId, RosterSnapshot current)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT snapshot_json FROM roster_versions WHERE version_id = $version AND profile_name = $name";
        command.Parameters.AddWithValue("$version", versionId);
        command.Parameters.AddWithValue("$name", profileName);
        if (command.ExecuteScalar() is not string json) return null;
        var snapshot = JsonSerializer.Deserialize<VersionSnapshotData>(json, ConfigServiceBase.JsonOptions);
        // 缺字段的损坏快照不是空名单，不能把它作为清空操作提交。
        if (snapshot?.Members is null || snapshot.AttachedObjects is null) return null;
        var attached = snapshot.AttachedObjects.ToDictionary(pair => Guid.Parse(pair.Key),
            pair => JsonSerializer.Deserialize<object>(pair.Value, ConfigServiceBase.JsonOptions));
        // 规则迁移前的历史版本不含规则，预览和写入都保留现有规则。
        if (current.AttachedObjects.TryGetValue(StoredRosterRules.AttachmentId, out var rules))
            attached.TryAdd(StoredRosterRules.AttachmentId, rules);
        return new RosterSnapshot(snapshot.Members.Select(member => member.ToMember()).ToArray(), attached)
        {
            // 早于名单规则的版本只还原成员。跨库时才给历史快照标记原字段布局。
            IsPrize = snapshot.AttachedObjects.ContainsKey(StoredRosterRules.AttachmentId.ToString("D")) ? snapshot.IsPrize : null
        };
    }

    internal static bool RestoreVersion(string profileName, ProfileRosterKind kind, long versionId, ILogger logger,
        string? expectedCurrentHash = null)
    {
        ProfileConfigNameIsValid(profileName);
        var path = ProfileRosterPaths.DatabasePath(kind);
        if (!File.Exists(path) || !HasSqliteHeader(path))
            return false;

        try
        {
            using var connection = Open(path, SqliteOpenMode.ReadWrite);
            if (!IsCurrentDatabase(connection))
                return false;
            using var transaction = connection.BeginTransaction();
            var current = ReadSnapshot(connection, transaction, StorageKey(profileName, kind));
            if (current is null || (expectedCurrentHash is not null &&
                expectedCurrentHash != ComputeSnapshotHash(current.Members, current.AttachedObjects))) return false;
            var target = ReadRestoreTarget(connection, transaction, StorageKey(profileName, kind), versionId, current);
            if (target is null || target.IsPrize is { } prize && prize != (kind == ProfileRosterKind.Lottery)) return false;
            SaveSnapshot(connection, transaction, StorageKey(profileName, kind), target.Members, target.AttachedObjects,
                current, RosterChangeSource.Restore, versionId, true);
            transaction.Commit();
            return true;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "恢复名单版本失败：名单={ProfileName}，版本={VersionId}", profileName, versionId);
            return false;
        }
    }

    // 启动和整包恢复都只加载现有名单。空库返回 null，防止下次保存凭空重建已删除的名单。
    internal static string? ResolveProfileName(ProfileRosterKind kind, MainConfigModel model, ILogger logger)
    {
        var names = GetProfileNames(kind, logger);
        if (model.DefaultDrawList is { } selected && selected.Kind == kind &&
            RosterSelection.IsUsable(selected.Name) && names.Contains(selected.Name, StringComparer.Ordinal))
            return selected.Name;

        var preferred = kind == ProfileRosterKind.Lottery ? model.LotterySettings.DefaultPool : model.RollCallSettings.DefaultClass;
        if (RosterSelection.IsUsable(preferred))
        {
            ProfileConfigNameIsValid(preferred);
            if (names.Contains(preferred, StringComparer.Ordinal)) return preferred;
        }
        return names.FirstOrDefault();
    }

    internal static bool Exists(string profileName, ProfileRosterKind kind, ILogger logger)
    {
        ProfileConfigNameIsValid(profileName);
        return GetProfileNames(kind, logger).Contains(profileName, StringComparer.Ordinal);
    }

    internal static IReadOnlyList<string> GetProfileNames(ProfileRosterKind kind, ILogger logger) =>
        GetProfileNames(kind, logger, out _);

    internal static IReadOnlyList<string> GetProfileNames(ProfileRosterKind kind, ILogger logger, out bool complete)
    {
        MigrateLegacyProfiles(kind, logger);
        complete = !File.Exists(SplitPath(kind));
        var names = new HashSet<string>(StringComparer.Ordinal);
        var databasePath = ProfileRosterPaths.DatabasePath(kind);
        if (File.Exists(databasePath))
        {
            try
            {
                if (!HasSqliteHeader(databasePath))
                    throw new InvalidDataException($"Unexpected roster database header: {databasePath}");
                using var connection = Open(databasePath, SqliteOpenMode.ReadOnly);
                if (IsCurrentDatabase(connection))
                {
                    using var command = connection.CreateCommand();
                    command.CommandText = "SELECT substr(profile_name,3) FROM profiles WHERE substr(profile_name,1,2) = $prefix";
                    command.Parameters.AddWithValue("$prefix", DrawStorage.Prefix(kind == ProfileRosterKind.Lottery));
                    using var reader = command.ExecuteReader();
                    while (reader.Read())
                    {
                        var name = reader.GetString(0);
                        if (ProfileConfigNameIsValid(name))
                            names.Add(name);
                    }
                }
                else complete = false;
            }
            catch (Exception exception)
            {
                complete = false;
                logger.LogWarning(exception, "读取名单数据库目录失败：{Path}", databasePath);
            }
        }

        foreach (var name in ProfileRosterPaths.EnumerateLegacyProfileNames(kind))
            names.Add(name);

        return names.OrderBy(name => name, StringComparer.Ordinal).ToArray();
    }

    internal static void Delete(string profileName, ProfileRosterKind kind, ILogger logger)
    {
        ProfileConfigNameIsValid(profileName);
        var databasePath = ProfileRosterPaths.DatabasePath(kind);
        if (File.Exists(databasePath))
        {
            if (!HasSqliteHeader(databasePath))
                throw new InvalidDataException($"Unexpected roster database header for {profileName} ({kind}).");
            if (!IsCurrentDatabaseFile(databasePath))
                throw new InvalidDataException($"Unexpected roster database for {profileName} ({kind}).");
            using var connection = Open(databasePath, SqliteOpenMode.ReadWrite);
            using var transaction = connection.BeginTransaction();
            EnsureSchema(connection, transaction);
            var storageKey = StorageKey(profileName, kind);
            Execute(connection, transaction, "DELETE FROM members WHERE profile_name = $name", ("$name", storageKey));
            Execute(connection, transaction, "DELETE FROM attached_objects WHERE profile_name = $name", ("$name", storageKey));
            Execute(connection, transaction, "DELETE FROM roster_versions WHERE profile_name = $name", ("$name", storageKey));
            Execute(connection, transaction, "DELETE FROM profiles WHERE profile_name = $name", ("$name", storageKey));
            transaction.Commit();
        }

        ProfileRosterPaths.DeleteLegacy(profileName, kind);
    }

    internal static void Rename(string oldName, string newName, ProfileRosterKind kind, ILogger logger)
    {
        ProfileConfigNameIsValid(oldName);
        ProfileConfigNameIsValid(newName);
        MigrateLegacyProfile(oldName, kind, logger);

        var databasePath = ProfileRosterPaths.DatabasePath(kind);
        if (File.Exists(databasePath))
        {
            if (!HasSqliteHeader(databasePath))
                throw new InvalidDataException($"Unexpected roster database header for {oldName} ({kind}).");
            if (!IsCurrentDatabaseFile(databasePath))
                throw new InvalidDataException($"Unexpected roster database for {oldName} ({kind}).");
            using var connection = Open(databasePath, SqliteOpenMode.ReadWrite);
            using var transaction = connection.BeginTransaction();
            EnsureSchema(connection, transaction);
            RenameKey(connection, transaction, StorageKey(oldName, kind), StorageKey(newName, kind));
            transaction.Commit();
        }

        ProfileRosterPaths.RenameLegacy(oldName, newName, kind);
    }

    private static void RenameKey(SqliteConnection connection, SqliteTransaction transaction, string source, string target)
    {
        Execute(connection, transaction, """
            UPDATE profiles SET profile_name = $new WHERE profile_name = $old;
            UPDATE members SET profile_name = $new WHERE profile_name = $old;
            UPDATE attached_objects SET profile_name = $new WHERE profile_name = $old;
            UPDATE roster_versions SET profile_name = $new WHERE profile_name = $old;
            """, ("$old", source), ("$new", target));
    }

    private static RosterSnapshot? LoadSnapshot(string profileName, ProfileRosterKind kind, ILogger logger, SecRandom.Shared.Abstraction.ProfileConfigBase fallback)
    {
        ProfileConfigNameIsValid(profileName);
        TryMergeSplitDatabase(kind, logger);
        var databasePath = ProfileRosterPaths.DatabasePath(kind);
        if (File.Exists(databasePath))
        {
            try
            {
                if (!HasSqliteHeader(databasePath))
                    throw new InvalidDataException($"Unexpected roster database header: {databasePath}");
                var snapshot = ReadSnapshot(databasePath, profileName, kind);
                if (snapshot is not null)
                    return snapshot;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "读取名单数据库失败，本次按空名单处理：{Path}", databasePath);
                ConfigReadGuard.MarkFailed(fallback);
                return null;
            }
        }

        try
        {
            MigrateLegacyProfile(profileName, kind, logger);
        }
        catch (Exception exception)
        {
            // A damaged legacy database must not prevent the application from starting. Keep it in place for
            // recovery and expose an empty in-memory list until the user imports or repairs it.
            logger.LogWarning(exception, "读取旧版名单失败，本次按空名单处理并保留原文件：{ProfileName} ({Kind})", profileName, kind);
            ConfigReadGuard.MarkFailed(fallback);
            return null;
        }
        if (!File.Exists(databasePath))
            return null;

        try
        {
            return ReadSnapshot(databasePath, profileName, kind);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "读取迁移后的名单数据库失败，本次按空名单处理：{Path}", databasePath);
            ConfigReadGuard.MarkFailed(fallback);
            return null;
        }
    }

    private static RosterSnapshot? ReadSnapshot(string databasePath, string profileName, ProfileRosterKind kind)
    {
        using var connection = Open(databasePath, SqliteOpenMode.ReadOnly);
        if (!IsCurrentDatabase(connection))
            throw new InvalidDataException($"Unexpected roster database for {profileName} ({kind}).");

        return ReadSnapshot(connection, null, StorageKey(profileName, kind));
    }

    private static RosterSnapshot? ReadSnapshot(SqliteConnection connection, SqliteTransaction? transaction, string storageKey)
    {
        using var profile = connection.CreateCommand();
        profile.Transaction = transaction;
        profile.CommandText = "SELECT 1 FROM profiles WHERE profile_name = $name";
        profile.Parameters.AddWithValue("$name", storageKey);
        if (profile.ExecuteScalar() is null)
            return null;

        var members = new List<MemberRow>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT record_id, [exists], id, name, gender, group_name, tags, count, weight, payload FROM members WHERE profile_name = $name ORDER BY ordinal";
            command.Parameters.AddWithValue("$name", storageKey);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                members.Add(new MemberRow(reader.GetString(0), reader.GetInt64(1) != 0, reader.GetString(2), reader.GetString(3),
                    reader.GetString(4), reader.GetString(5), reader.GetString(6), (int)reader.GetInt64(7), reader.GetDouble(8), reader.GetString(9)));
        }

        var attached = new Dictionary<Guid, object?>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT control_id, payload FROM attached_objects WHERE profile_name = $name";
            command.Parameters.AddWithValue("$name", storageKey);
            using var reader = command.ExecuteReader();
            while (reader.Read() && Guid.TryParse(reader.GetString(0), out var id))
                attached[id] = DeserializeAttached(reader.GetString(1));
        }

        return new RosterSnapshot(members, attached);
    }

    private static bool WriteSnapshot(string profileName, ProfileRosterKind kind, IReadOnlyList<MemberRow> members,
        IReadOnlyDictionary<Guid, object?> attachedObjects, ILogger logger, RosterChangeSource source,
        long? relatedVersionId, bool writeHistory, bool createOnly = false)
    {
        ProfileConfigNameIsValid(profileName);
        TryMergeSplitDatabase(kind, logger);
        if (File.Exists(SplitPath(kind)))
            throw new InvalidDataException("旧名单库尚未成功迁移，已暂停写入该布局的名单。");
        var databasePath = ProfileRosterPaths.DatabasePath(kind);
        Utils.GetDirectoryPath("list");

        logger.LogInformation("Saving centralized roster database: {Path} ({ProfileName})", databasePath, profileName);
        var databaseExists = File.Exists(databasePath);
        if (databaseExists && !HasSqliteHeader(databasePath))
            throw new InvalidDataException($"Refusing to overwrite a non-SQLite roster database: {databasePath}");
        if (databaseExists && !IsCurrentDatabaseFile(databasePath))
            throw new InvalidDataException($"Refusing to overwrite an unrecognized roster database: {databasePath}");
        using var connection = Open(databasePath, databaseExists ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadWriteCreate);
        using var transaction = connection.BeginTransaction();
        EnsureSchema(connection, transaction);
        var storageKey = StorageKey(profileName, kind);
        var previous = ReadSnapshot(connection, transaction, storageKey);
        if (createOnly && previous is not null)
            return false;
        // 旧编辑页可能仍持有独立快照；只有显式规则编辑与包含规则的版本还原能替换当前规则。
        var ruleId = StoredRosterRules.AttachmentId;
        if (previous is not null && previous.AttachedObjects.TryGetValue(ruleId, out var currentRules))
            attachedObjects = new Dictionary<Guid, object?>(attachedObjects) { [ruleId] = currentRules };
        // 每个旧模型只投影一部分字段。普通保存按稳定身份合并未显示的列，新增行仍使用各自默认值。
        if (previous is not null)
        {
            var original = previous.Members.ToDictionary(row => row.RecordId, StringComparer.OrdinalIgnoreCase);
            members = members.Select(row => !original.TryGetValue(row.RecordId, out var old) ? row :
                kind == ProfileRosterKind.Lottery ? row with { Group = old.Group, Gender = old.Gender } :
                    row with { Count = old.Count, Weight = old.Weight }).ToArray();
        }
        SaveSnapshot(connection, transaction, storageKey, members, attachedObjects, previous,
            _nextSource.Value ?? source, relatedVersionId, writeHistory);
        transaction.Commit();
        return true;
    }

    private static void SaveSnapshot(SqliteConnection connection, SqliteTransaction transaction, string profileName,
        IReadOnlyList<MemberRow> members, IReadOnlyDictionary<Guid, object?> attachedObjects, RosterSnapshot? previous,
        RosterChangeSource source, long? relatedVersionId, bool writeHistory)
    {
        var currentHash = ComputeSnapshotHash(members, attachedObjects);
        var previousHash = previous is null ? null : ComputeSnapshotHash(previous.Members, previous.AttachedObjects);
        var historySettings = ResolveRosterHistorySettings();
        var shouldRecord = writeHistory && historySettings.Enabled && ShouldRecordHistory(previous, previousHash, currentHash);

        Execute(connection, transaction, "INSERT INTO profiles(profile_name) VALUES($name) ON CONFLICT(profile_name) DO NOTHING", ("$name", profileName));
        Execute(connection, transaction, "DELETE FROM members WHERE profile_name = $name", ("$name", profileName));
        Execute(connection, transaction, "DELETE FROM attached_objects WHERE profile_name = $name", ("$name", profileName));

        using (var member = connection.CreateCommand())
        {
            member.Transaction = transaction;
            member.CommandText = "INSERT INTO members(profile_name, ordinal, record_id, [exists], id, name, gender, group_name, tags, count, weight, payload) VALUES($profile, $ordinal, $recordId, $exists, $id, $name, $gender, $groupName, $tags, $count, $weight, $payload)";
            var profile = member.Parameters.Add("$profile", SqliteType.Text);
            var ordinal = member.Parameters.Add("$ordinal", SqliteType.Integer);
            var recordId = member.Parameters.Add("$recordId", SqliteType.Text);
            var exists = member.Parameters.Add("$exists", SqliteType.Integer);
            var id = member.Parameters.Add("$id", SqliteType.Text);
            var name = member.Parameters.Add("$name", SqliteType.Text);
            var gender = member.Parameters.Add("$gender", SqliteType.Text);
            var groupName = member.Parameters.Add("$groupName", SqliteType.Text);
            var tags = member.Parameters.Add("$tags", SqliteType.Text);
            var count = member.Parameters.Add("$count", SqliteType.Integer);
            var weight = member.Parameters.Add("$weight", SqliteType.Real);
            var payload = member.Parameters.Add("$payload", SqliteType.Text);
            foreach (var (row, index) in members.Select((row, index) => (row, index)))
            {
                profile.Value = profileName; ordinal.Value = index; recordId.Value = row.RecordId; exists.Value = row.Exists ? 1 : 0;
                id.Value = row.Id; name.Value = row.Name; gender.Value = row.Gender; groupName.Value = row.Group;
                tags.Value = row.Tags; count.Value = row.Count; weight.Value = row.Weight; payload.Value = row.Payload;
                member.ExecuteNonQuery();
            }
        }

        using (var attached = connection.CreateCommand())
        {
            attached.Transaction = transaction;
            attached.CommandText = "INSERT INTO attached_objects(profile_name, control_id, payload) VALUES($profile, $controlId, $payload)";
            var profile = attached.Parameters.Add("$profile", SqliteType.Text);
            var controlId = attached.Parameters.Add("$controlId", SqliteType.Text);
            var payload = attached.Parameters.Add("$payload", SqliteType.Text);
            foreach (var (controlIdValue, value) in attachedObjects)
            {
                profile.Value = profileName; controlId.Value = controlIdValue.ToString("D");
                payload.Value = JsonSerializer.Serialize(value, ConfigServiceBase.JsonOptions);
                attached.ExecuteNonQuery();
            }
        }

        if (shouldRecord)
            WriteVersion(connection, transaction, profileName, members, attachedObjects, previous, currentHash,
                source, relatedVersionId, historySettings);
    }

    private static void WriteVersion(SqliteConnection connection, SqliteTransaction transaction, string profileName,
        IReadOnlyList<MemberRow> members, IReadOnlyDictionary<Guid, object?> attachedObjects, RosterSnapshot? previous,
        string currentHash, RosterChangeSource source, long? relatedVersionId, RosterHistorySettings historySettings)
    {
            var changes = ComputeChanges(previous, members, attachedObjects);
            long? previousVersionId = null;
            using (var latest = connection.CreateCommand())
            {
                latest.Transaction = transaction;
                latest.CommandText = "SELECT version_id FROM roster_versions WHERE profile_name = $name ORDER BY version_id DESC LIMIT 1";
                latest.Parameters.AddWithValue("$name", profileName);
                previousVersionId = latest.ExecuteScalar() is long id ? id : null;
            }

            var snapshotJson = JsonSerializer.Serialize(new VersionSnapshotData
            {
                Members = members.Select(MemberRowSnapshot.From).ToList(),
                AttachedObjects = attachedObjects.ToDictionary(pair => pair.Key.ToString("D"), pair => JsonSerializer.Serialize(pair.Value, ConfigServiceBase.JsonOptions))
            }, ConfigServiceBase.JsonOptions);
            var changesJson = JsonSerializer.Serialize(changes, ConfigServiceBase.JsonOptions);
            using var version = connection.CreateCommand();
            version.Transaction = transaction;
            version.CommandText = "INSERT INTO roster_versions(profile_name, previous_version_id, changed_at_utc, source, related_version_id, added_count, removed_count, modified_count, content_hash, snapshot_json, changes_json) VALUES($name, $previous, $time, $source, $related, $added, $removed, $modified, $hash, $snapshot, $changes)";
            version.Parameters.AddWithValue("$name", profileName);
            version.Parameters.AddWithValue("$previous", previousVersionId is null ? DBNull.Value : previousVersionId);
            version.Parameters.AddWithValue("$time", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            version.Parameters.AddWithValue("$source", source.ToString());
            version.Parameters.AddWithValue("$related", relatedVersionId is null ? DBNull.Value : relatedVersionId);
            version.Parameters.AddWithValue("$added", changes.Count(change => change.Kind == RosterMemberChangeKind.Added));
            version.Parameters.AddWithValue("$removed", changes.Count(change => change.Kind == RosterMemberChangeKind.Removed));
            version.Parameters.AddWithValue("$modified", changes.Count(change => change.Kind == RosterMemberChangeKind.Modified));
            version.Parameters.AddWithValue("$hash", currentHash);
            version.Parameters.AddWithValue("$snapshot", snapshotJson);
            version.Parameters.AddWithValue("$changes", changesJson);
            version.ExecuteNonQuery();

            if (historySettings.MaxCount > 0)
            {
                using var prune = connection.CreateCommand();
                prune.Transaction = transaction;
                prune.CommandText = "DELETE FROM roster_versions WHERE profile_name = $name AND version_id NOT IN (SELECT version_id FROM roster_versions WHERE profile_name = $name ORDER BY version_id DESC LIMIT $max)";
                prune.Parameters.AddWithValue("$name", profileName);
                prune.Parameters.AddWithValue("$max", historySettings.MaxCount);
                prune.ExecuteNonQuery();
            }
    }

    private static bool HasProfile(string profileName, ProfileRosterKind kind)
    {
        var databasePath = ProfileRosterPaths.DatabasePath(kind);
        if (!File.Exists(databasePath))
            return false;
        try
        {
            if (!HasSqliteHeader(databasePath))
                return false;
            using var connection = Open(databasePath, SqliteOpenMode.ReadOnly);
            if (!IsCurrentDatabase(connection))
                return false;
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1 FROM profiles WHERE profile_name = $name";
            command.Parameters.AddWithValue("$name", StorageKey(profileName, kind));
            return command.ExecuteScalar() is not null;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsCurrentDatabase(SqliteConnection connection)
    {
        var meta = ReadMeta(connection);
        return string.Equals(meta.GetValueOrDefault("format"), FormatMarker, StringComparison.Ordinal) &&
               string.Equals(meta.GetValueOrDefault("schema_version"), SchemaVersion.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) &&
               string.Equals(meta.GetValueOrDefault("kind"), "Draw", StringComparison.Ordinal);
    }

    private static bool IsCurrentDatabaseFile(string path)
    {
        try
        {
            using var connection = Open(path, SqliteOpenMode.ReadOnly);
            return IsCurrentDatabase(connection);
        }
        catch (Exception exception) when (exception is SqliteException or InvalidDataException or IOException)
        {
            return false;
        }
    }

    private static bool HasSqliteHeader(string path)
    {
        Span<byte> header = stackalloc byte[16];
        using var stream = SharedFileReader.OpenRead(path);
        return stream.Read(header) == header.Length && header.SequenceEqual("SQLite format 3\0"u8);
    }

    private static Dictionary<string, string> ReadMeta(SqliteConnection connection)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT key, value FROM meta";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(0) || reader.IsDBNull(1)) throw new InvalidDataException("名单库元数据不完整。");
            result[reader.GetString(0)] = reader.GetString(1);
        }
        return result;
    }

    private static void EnsureSchema(SqliteConnection connection, SqliteTransaction transaction, ProfileRosterKind? archiveLayout = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY NOT NULL, value TEXT NOT NULL);" +
                              "CREATE TABLE IF NOT EXISTS profiles(profile_name TEXT PRIMARY KEY NOT NULL);" +
                              "CREATE TABLE IF NOT EXISTS members(profile_name TEXT NOT NULL, ordinal INTEGER NOT NULL, record_id TEXT NOT NULL, [exists] INTEGER NOT NULL, id TEXT NOT NULL, name TEXT NOT NULL, gender TEXT NOT NULL, group_name TEXT NOT NULL, tags TEXT NOT NULL, count INTEGER NOT NULL, weight REAL NOT NULL, payload TEXT NOT NULL, PRIMARY KEY(profile_name, ordinal));" +
                              "CREATE TABLE IF NOT EXISTS attached_objects(profile_name TEXT NOT NULL, control_id TEXT NOT NULL, payload TEXT NOT NULL, PRIMARY KEY(profile_name, control_id));" +
                              "CREATE TABLE IF NOT EXISTS roster_versions(version_id INTEGER PRIMARY KEY AUTOINCREMENT, profile_name TEXT NOT NULL, previous_version_id INTEGER NULL, changed_at_utc TEXT NOT NULL, source TEXT NOT NULL, related_version_id INTEGER NULL, added_count INTEGER NOT NULL, removed_count INTEGER NOT NULL, modified_count INTEGER NOT NULL, content_hash TEXT NOT NULL, snapshot_json TEXT NOT NULL, changes_json TEXT NOT NULL);" +
                              "CREATE INDEX IF NOT EXISTS ix_roster_versions_profile ON roster_versions(profile_name, version_id DESC);";
        command.ExecuteNonQuery();

        Execute(connection, transaction, "INSERT INTO meta(key,value) VALUES('format',$format) ON CONFLICT(key) DO UPDATE SET value=excluded.value", ("$format", archiveLayout is null ? FormatMarker : "SecRandomRosterDatabase/v2"));
        Execute(connection, transaction, "INSERT INTO meta(key,value) VALUES('schema_version',$version) ON CONFLICT(key) DO UPDATE SET value=excluded.value", ("$version", archiveLayout is null ? SchemaVersion.ToString(CultureInfo.InvariantCulture) : "2"));
        Execute(connection, transaction, "INSERT INTO meta(key,value) VALUES('kind',$kind) ON CONFLICT(key) DO UPDATE SET value=excluded.value", ("$kind", archiveLayout?.ToString() ?? "Draw"));
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql,
        params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false
        }.ConnectionString);
        connection.Open();
        return connection;
    }

    private static MemberRow WriteStudent(Student student) => new(student.RecordId.ToString("D"), student.Exists, student.Id, student.Name,
        student.Gender, student.Group, student.Tags, 1, 1, SerializeAttachedObjects(student.AttachedObjects));

    private static MemberRow WritePrize(Prize prize) => new(prize.RecordId.ToString("D"), prize.Exists, prize.Id, prize.Name,
        string.Empty, string.Empty, prize.Tags, prize.Count, prize.Weight, SerializeAttachedObjects(prize.AttachedObjects));

    private static Student ReadStudent(MemberRow row)
    {
        var student = new Student { RecordId = ParseGuid(row.RecordId), Exists = row.Exists, Id = row.Id, Name = row.Name,
            Gender = row.Gender, Group = row.Group, Tags = row.Tags };
        RestoreAttachedObjects(student.AttachedObjects, row.Payload);
        return student;
    }

    private static Prize ReadPrize(MemberRow row)
    {
        var prize = new Prize { RecordId = ParseGuid(row.RecordId), Exists = row.Exists, Id = row.Id, Name = row.Name,
            Tags = row.Tags, Count = row.Count, Weight = row.Weight };
        RestoreAttachedObjects(prize.AttachedObjects, row.Payload);
        return prize;
    }

    private static Guid ParseGuid(string value) => Guid.TryParse(value, out var result) ? result : Guid.Empty;

    private static string SerializeAttachedObjects(IReadOnlyDictionary<Guid, object?> values) =>
        JsonSerializer.Serialize(values, ConfigServiceBase.JsonOptions);

    private static object? DeserializeAttached(string payload)
    {
        try { return JsonSerializer.Deserialize<object>(payload, ConfigServiceBase.JsonOptions); }
        catch (JsonException) { return null; }
    }

    private static void RestoreAttachedObjects(Dictionary<Guid, object?> target, string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
            return;
        try
        {
            var values = JsonSerializer.Deserialize<Dictionary<Guid, object?>>(payload, ConfigServiceBase.JsonOptions);
            if (values is not null)
                foreach (var (controlId, value) in values)
                    target[controlId] = value;
        }
        catch (JsonException) { }
    }

    private static RosterHistorySettings ResolveRosterHistorySettings()
    {
        var backup = IAppHost.TryGetService<MainConfigHandler>()?.Data.Backup;
        return new RosterHistorySettings(backup?.RosterHistoryEnabled ?? true,
            Math.Clamp(backup?.RosterHistoryMaxCount ?? 100, 1, 500));
    }

    private static readonly AsyncLocal<RosterChangeSource?> _nextSource = new();

    private sealed class SourceScope(RosterChangeSource? previous) : IDisposable
    {
        public void Dispose() => _nextSource.Value = previous;
    }

    private static bool ShouldRecordHistory(RosterSnapshot? previous, string? previousHash, string currentHash) =>
        previous is null || !string.Equals(previousHash, currentHash, StringComparison.Ordinal);

    private static string ComputeSnapshotHash(IReadOnlyList<MemberRow> members, IReadOnlyDictionary<Guid, object?> attachedObjects)
    {
        var payload = new
        {
            Members = members,
            AttachedObjects = attachedObjects.OrderBy(pair => pair.Key).Select(pair => new { Id = pair.Key.ToString("D"), Value = pair.Value })
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(payload, ConfigServiceBase.JsonOptions))).ToLowerInvariant();
    }

    private static IReadOnlyList<RosterVersionMemberChange> ComputeChanges(
        RosterSnapshot? previous, IReadOnlyList<MemberRow> current, IReadOnlyDictionary<Guid, object?> currentAttached)
    {
        var before = previous?.Members.Select((member, index) => (member, index))
            .ToDictionary(item => item.member.RecordId, StringComparer.Ordinal) ?? [];
        var after = current.Select(member => member.RecordId).ToHashSet(StringComparer.Ordinal);
        var changes = new List<RosterVersionMemberChange>();
        for (var index = 0; index < current.Count; index++)
        {
            var member = current[index];
            if (!before.TryGetValue(member.RecordId, out var old))
            {
                changes.Add(new RosterVersionMemberChange(member.RecordId, RosterMemberChangeKind.Added, string.Empty, DisplayName(member), []));
                continue;
            }

            var fields = CompareFields(old.member, member);
            if (old.index != index)
                fields.Add(new RosterVersionFieldChange("Order", (old.index + 1).ToString(CultureInfo.InvariantCulture), (index + 1).ToString(CultureInfo.InvariantCulture)));
            if (fields.Count > 0)
                changes.Add(new RosterVersionMemberChange(member.RecordId, RosterMemberChangeKind.Modified, DisplayName(old.member), DisplayName(member), fields));
        }

        foreach (var member in previous?.Members ?? [])
        {
            if (!after.Contains(member.RecordId))
                changes.Add(new RosterVersionMemberChange(member.RecordId, RosterMemberChangeKind.Removed, DisplayName(member), string.Empty, []));
        }

        var previousAttached = previous is null ? "{}" : SerializeListAttachedObjects(previous.AttachedObjects);
        var currentAttachedJson = SerializeListAttachedObjects(currentAttached);
        if (!string.Equals(previousAttached, currentAttachedJson, StringComparison.Ordinal))
        {
            var fields = new List<RosterVersionFieldChange>();
            if (ReadVersionRules(previous?.AttachedObjects) is { } old && ReadVersionRules(currentAttached) is { } next)
            {
                AddField(fields, "AlgorithmId", old.AlgorithmId, next.AlgorithmId);
                AddField(fields, "Repeat", old.Repeat.ToString(), next.Repeat.ToString());
                AddField(fields, "HalfRepeat", old.HalfRepeat.ToString(CultureInfo.InvariantCulture), next.HalfRepeat.ToString(CultureInfo.InvariantCulture));
                AddField(fields, "FairMode", old.FairMode.ToString(), next.FairMode.ToString());
                AddField(fields, "ClearRecord", old.ClearRecord.ToString(), next.ClearRecord.ToString());
            }
            // 只编辑轮次或规则列时，版本详情显示设置变动，不写出条目 ID。
            if (fields.Count == 0 && currentAttached.GetValueOrDefault(StoredRosterRules.AttachmentId)
                    is StoredRosterRules { Schedule: not null })
                fields.Add(new RosterVersionFieldChange("ListSettings", "", ""));
            changes.Add(new RosterVersionMemberChange("list-settings", RosterMemberChangeKind.Modified, "", "", fields));
        }

        return changes;
    }

    private static RosterRules? ReadVersionRules(IReadOnlyDictionary<Guid, object?>? attached)
    {
        var value = attached?.GetValueOrDefault(StoredRosterRules.AttachmentId);
        if (value is StoredRosterRules stored) return stored.Rules;
        if (value is not JsonElement json) return null;
        try { return json.Deserialize<StoredRosterRules>(ConfigServiceBase.JsonOptions)?.Rules; }
        catch (JsonException) { return null; }
    }

    private static List<RosterVersionFieldChange> CompareFields(MemberRow before, MemberRow after)
    {
        var fields = new List<RosterVersionFieldChange>();
        AddField(fields, "Id", before.Id, after.Id);
        AddField(fields, "Name", before.Name, after.Name);
        AddField(fields, "Gender", before.Gender, after.Gender);
        AddField(fields, "Group", before.Group, after.Group);
        AddField(fields, "Tags", before.Tags, after.Tags);
        AddField(fields, "Enabled", before.Exists ? "true" : "false", after.Exists ? "true" : "false");
        if (before.Count != after.Count)
            fields.Add(new RosterVersionFieldChange("Count", before.Count.ToString(CultureInfo.InvariantCulture), after.Count.ToString(CultureInfo.InvariantCulture)));
        if (Math.Abs(before.Weight - after.Weight) > double.Epsilon)
            fields.Add(new RosterVersionFieldChange("Weight", before.Weight.ToString(CultureInfo.InvariantCulture), after.Weight.ToString(CultureInfo.InvariantCulture)));
        if (!string.Equals(before.Payload, after.Payload, StringComparison.Ordinal))
            fields.Add(new RosterVersionFieldChange("AttachedSettings", "changed", "changed"));
        return fields;
    }

    private static void AddField(List<RosterVersionFieldChange> fields, string name, string before, string after)
    {
        if (!string.Equals(before, after, StringComparison.Ordinal))
            fields.Add(new RosterVersionFieldChange(name, before, after));
    }

    private static string DisplayName(MemberRow member) =>
        string.IsNullOrWhiteSpace(member.Name) ? member.Id : member.Name;

    private static string SerializeListAttachedObjects(IReadOnlyDictionary<Guid, object?> values)
    {
        var ordered = values.OrderBy(pair => pair.Key).ToDictionary(pair => pair.Key, pair => pair.Value);
        return JsonSerializer.Serialize(ordered, ConfigServiceBase.JsonOptions);
    }

    private sealed record RosterHistorySettings(bool Enabled, int MaxCount);
    private sealed record VersionSnapshotData
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsPrize { get; init; }
        public List<MemberRowSnapshot>? Members { get; init; }
        public Dictionary<string, string>? AttachedObjects { get; init; }
    }

    private sealed record MemberRowSnapshot
    {
        public string RecordId { get; init; } = string.Empty;
        public bool Exists { get; init; }
        public string Id { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Gender { get; init; } = string.Empty;
        public string Group { get; init; } = string.Empty;
        public string Tags { get; init; } = string.Empty;
        public int Count { get; init; }
        public double Weight { get; init; }
        public string Payload { get; init; } = string.Empty;

        public static MemberRowSnapshot From(MemberRow row) => new()
        {
            RecordId = row.RecordId, Exists = row.Exists, Id = row.Id, Name = row.Name,
            Gender = row.Gender, Group = row.Group, Tags = row.Tags, Count = row.Count,
            Weight = row.Weight, Payload = row.Payload
        };

        public MemberRow ToMember() => new(RecordId, Exists, Id, Name, Gender, Group, Tags, Count, Weight, Payload);
    }

    private static bool ProfileConfigNameIsValid(string name)
    {
        SecRandom.Shared.Abstraction.ProfileConfigBase.ValidateProfileName(name);
        return true;
    }

    private sealed record RosterSnapshot(IReadOnlyList<MemberRow> Members, IReadOnlyDictionary<Guid, object?> AttachedObjects)
    {
        public bool? IsPrize { get; init; }
    }
    private sealed record MemberRow(string RecordId, bool Exists, string Id, string Name, string Gender, string Group,
        string Tags, int Count, double Weight, string Payload);
}
