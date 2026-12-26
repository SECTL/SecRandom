using System.Text.Json;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums;
using SecRandom.Core.Helpers;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Services.HistoryStore;

internal static partial class ProfileHistoryDatabase
{
    /// <summary>
    /// Imports an unmigrated legacy history without activating the profile. Archive restore uses this
    /// to upgrade every legacy history file before the import operation returns.
    /// </summary>
    internal static void MigrateLegacyJsonIfPresent(string profileName, HistoryGroupKind kind, ILogger logger)
    {
        var databasePath = ProfileHistoryPaths.DatabasePath(profileName, kind);
        var legacyPath = ProfileHistoryPaths.LegacyJsonPath(profileName, kind);
        if (File.Exists(databasePath) || !File.Exists(legacyPath))
            return;

        _ = ImportLegacyJson(profileName, kind, legacyPath, logger);
    }

    private static HistorySnapshot? ImportLegacyJson(
        string profileName,
        HistoryGroupKind kind,
        string legacyPath,
        ILogger logger)
    {
        try
        {
            var json = SharedFileReader.ReadAllText(legacyPath);
            HistorySnapshot snapshot;
            if (kind == HistoryGroupKind.RollCall)
            {
                var legacy = JsonSerializer.Deserialize<StudentHistory>(json, ConfigServiceBase.JsonOptions);
                if (legacy is null)
                    return null;

                snapshot = SnapshotOf(legacy);
            }
            else
            {
                var legacy = JsonSerializer.Deserialize<PrizeHistory>(json, ConfigServiceBase.JsonOptions);
                if (legacy is null)
                    return null;

                snapshot = SnapshotOf(legacy);
            }

            WriteSnapshot(profileName, kind, snapshot, logger);

            // 迁移成功才改名：否则宁可保留 JSON 让下次启动再试，也不要把唯一一份历史弄丢。
            CompleteLegacyMigration(legacyPath, ProfileHistoryPaths.LegacyBackupPath(profileName, kind));
            logger.LogInformation("已把历史记录 JSON 迁移到数据库：档案={ProfileName}，类型={Kind}。", profileName, kind);
            return snapshot;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "历史记录 JSON 迁移失败，保留原文件：{Path}", legacyPath);
            return null;
        }
    }

    private static void CompleteLegacyMigration(string legacyPath, string backupPath)
    {
        // Preserve an existing rollback copy from an archive or an earlier migration.
        if (File.Exists(backupPath))
        {
            File.Delete(legacyPath);
            return;
        }

        File.Move(legacyPath, backupPath);
    }
}
