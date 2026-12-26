using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums;
using SecRandom.Core.Helpers;
using SecRandom.Core.Migrations;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Services.Profiles;

internal static partial class ProfileRosterDatabase
{
    private const string LegacyFormatMarker = "SecRandomRosterDatabase/v1";

    /// <summary>Imports all legacy per-profile JSON/SQLite files into the central store.</summary>
    internal static void MigrateLegacyProfiles(ProfileRosterKind kind, ILogger logger)
    {
        TryMergeSplitDatabase(kind, logger);
        MigrateLegacyCopies(kind, logger);
        foreach (var name in ProfileRosterPaths.EnumerateLegacyProfileNames(kind))
        {
            try
            {
                MigrateLegacyProfile(name, kind, logger);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "名单迁移失败，保留旧文件：{ProfileName} ({Kind})", name, kind);
            }
        }
    }

    /// <summary>Compatibility entry point used after archive import.</summary>
    internal static void MigrateLegacyJsonIfPresent(string profileName, ProfileRosterKind kind, ILogger logger) =>
        MigrateLegacyProfile(profileName, kind, logger);

    private static void MigrateLegacyProfile(string profileName, ProfileRosterKind kind, ILogger logger)
    {
        ProfileConfigNameIsValid(profileName);
        if (!ProfileRosterPaths.HasLegacyFiles(profileName, kind))
            return;

        if (HasProfile(profileName, kind))
        {
            CompleteLegacyMigration(profileName, kind);
            return;
        }

        RosterSnapshot? snapshot = null;
        var legacyDatabase = ProfileRosterPaths.LegacyDatabasePath(profileName, kind);
        var legacyJson = ProfileRosterPaths.LegacyJsonPath(profileName, kind);
        if (File.Exists(legacyDatabase))
        {
            try
            {
                snapshot = ReadLegacyDatabase(legacyDatabase, profileName, kind);
            }
            catch (Exception exception) when (exception is SqliteException or InvalidDataException or IOException)
            {
                if (!File.Exists(legacyJson))
                    throw;
                logger.LogWarning(exception, "旧版名单数据库不可读，尝试同名 JSON 迁移并保留 SQLite 原件：{ProfileName} ({Kind})", profileName, kind);
            }
        }

        if (snapshot is null && File.Exists(legacyJson))
            snapshot = ReadLegacyJson(legacyJson, kind);

        if (snapshot is null)
            return;

        WriteSnapshot(profileName, kind, snapshot.Members, snapshot.AttachedObjects, logger, RosterChangeSource.Baseline, null, false);
        CompleteLegacyMigration(profileName, kind);
        logger.LogInformation("已把名单档案迁移到集中数据库：档案={ProfileName}，类型={Kind}。", profileName, kind);
    }

    private static RosterSnapshot? ReadLegacyJson(string path, ProfileRosterKind kind)
    {
        var json = SharedFileReader.ReadAllText(path);
        if (kind == ProfileRosterKind.RollCall)
        {
            var list = JsonSerializer.Deserialize<StudentList>(json, ConfigServiceBase.JsonOptions);
            if (list is null)
                return null;
            ProfileRecordIdentity.Normalize(list);
            return new RosterSnapshot(list.Students.Select(WriteStudent).ToArray(), list.AttachedObjects);
        }

        var prizeList = JsonSerializer.Deserialize<PrizeList>(json, ConfigServiceBase.JsonOptions);
        if (prizeList is null)
            return null;
        ProfileRecordIdentity.Normalize(prizeList);
        return new RosterSnapshot(prizeList.Prizes.Select(WritePrize).ToArray(), prizeList.AttachedObjects);
    }

    private static RosterSnapshot? ReadLegacyDatabase(string path, string profileName, ProfileRosterKind kind)
    {
        if (!HasSqliteHeader(path))
            throw new InvalidDataException($"Unexpected legacy roster database header for {profileName} ({kind}).");

        using var connection = Open(path, SqliteOpenMode.ReadOnly);
        var meta = ReadMeta(connection);
        if (!string.Equals(meta.GetValueOrDefault("format"), LegacyFormatMarker, StringComparison.Ordinal) ||
            !string.Equals(meta.GetValueOrDefault("schema_version"), "1", StringComparison.Ordinal) ||
            !string.Equals(meta.GetValueOrDefault("profile_name"), profileName, StringComparison.Ordinal) ||
            !string.Equals(meta.GetValueOrDefault("kind"), kind.ToString(), StringComparison.Ordinal))
            throw new InvalidDataException($"Unexpected legacy roster database for {profileName} ({kind}).");

        var members = new List<MemberRow>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT record_id, [exists], id, name, gender, group_name, tags, count, weight, payload FROM members ORDER BY ordinal";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                members.Add(new MemberRow(reader.GetString(0), reader.GetInt64(1) != 0, reader.GetString(2), reader.GetString(3),
                    reader.GetString(4), reader.GetString(5), reader.GetString(6), (int)reader.GetInt64(7), reader.GetDouble(8), reader.GetString(9)));
        }

        var attached = new Dictionary<Guid, object?>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT control_id, payload FROM attached_objects";
            using var reader = command.ExecuteReader();
            while (reader.Read() && Guid.TryParse(reader.GetString(0), out var id))
                attached[id] = DeserializeAttached(reader.GetString(1));
        }

        return new RosterSnapshot(members, attached);
    }

    private static void CompleteLegacyMigration(string profileName, ProfileRosterKind kind)
    {
        Utils.GetDirectoryPath("list", DrawStorage.LegacyCopies);
        var legacyDatabase = ProfileRosterPaths.LegacyDatabasePath(profileName, kind);
        var databaseBackup = ProfileRosterPaths.LegacyDatabaseBackupPath(profileName, kind);
        MigrationBackup.MoveToBackup(ProfileRosterPaths.LegacyJsonPath(profileName, kind), ProfileRosterPaths.LegacyBackupPath(profileName, kind));
        var actualDatabaseBackup = MigrationBackup.MoveToBackup(legacyDatabase, databaseBackup) ?? databaseBackup;
        MigrationBackup.MoveToBackup(legacyDatabase + "-wal", actualDatabaseBackup + "-wal");
        MigrationBackup.MoveToBackup(legacyDatabase + "-shm", actualDatabaseBackup + "-shm");
        MigrationBackup.MoveToBackup(legacyDatabase + "-journal", actualDatabaseBackup + "-journal");
        RemoveEmptyLegacyDirectory(kind);
    }

    private static void MigrateLegacyCopies(ProfileRosterKind kind, ILogger logger)
    {
        var directory = ProfileRosterPaths.LegacyDirectory(kind);
        if (!Directory.Exists(directory)) return;
        try
        {
            foreach (var source in Directory.GetFiles(directory, "*.migrated*"))
            {
                var file = Path.GetFileName(source);
                if (!System.Text.RegularExpressions.Regex.IsMatch(file,
                        @"\.(?:json|srl)\.migrated(?:\.\d+)?(?:-wal|-shm|-journal)?$")) continue;
                var backup = Utils.GetFilePath("list", DrawStorage.LegacyCopies,
                    DrawStorage.Prefix(kind == ProfileRosterKind.Lottery) + file);
                MigrationBackup.MoveToBackup(source, backup);
            }
            RemoveEmptyLegacyDirectory(kind);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "整理旧名单备份失败，保留原件：{Path}", directory);
        }
    }

    private static void RemoveEmptyLegacyDirectory(ProfileRosterKind kind)
    {
        var directory = ProfileRosterPaths.LegacyDirectory(kind);
        if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
    }
}
