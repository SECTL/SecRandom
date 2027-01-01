using Microsoft.Extensions.Logging;
using SecRandom.Core.Enums;
using SecRandom.Core.Models;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.HistoryStore;
using SecRandom.Core.Services.Orchestration;
using SecRandom.Core.Services.Profiles;
using SecRandom.Shared;

namespace SecRandom.Core.Migrations;

internal static class ProfileMigrations
{
    internal static void OnStartup(MainConfigModel model, ILogger logger)
    {
        DrawFileMigration.Migrate(Utils.GetPath("history"), Utils.GetPath("TEMP"));
        // 两种布局共用一个库，先完成旧名单导入，再补齐规则，最后才可选择当前名单。
        ProfileRosterDatabase.MigrateLegacyProfiles(ProfileRosterKind.RollCall, logger);
        ProfileRosterDatabase.MigrateLegacyProfiles(ProfileRosterKind.Lottery, logger);
        MigrateRosterRules(model, logger);
    }

    internal static void MigrateRosterRules(MainConfigModel model, ILogger logger)
    {
        ProfileRosterDatabase.MigrateRules(ProfileRosterKind.RollCall, model, logger);
        ProfileRosterDatabase.MigrateRules(ProfileRosterKind.Lottery, model, logger);
        ProfileRosterDatabase.ImportActiveSchedules(logger);
    }

    // 新旧格式冲突须在暂存区报错，不能等到替换现有数据之后。
    internal static void PrepareArchive(string staging)
    {
        ProfileRosterDatabase.MergeArchiveLists(Path.Combine(staging, "list"));
        DrawFileMigration.Migrate(Path.Combine(staging, "history"), Path.Combine(staging, "TEMP"), importing: true);
    }

    // 此时旧 JSON 已进入正式目录。名单规则要等恢复的设置重新加载后才能补齐。
    internal static void AfterArchiveCommit(ILogger logger)
    {
        foreach (var kind in new[] { ProfileRosterKind.RollCall, ProfileRosterKind.Lottery })
            MigrateEach(kind, ProfileRosterDatabase.GetProfileNames(kind, logger),
                ProfileRosterDatabase.MigrateLegacyJsonIfPresent, logger);
        foreach (var kind in new[] { HistoryGroupKind.RollCall, HistoryGroupKind.Lottery })
            MigrateEach(kind, ProfileHistoryPaths.EnumerateProfileNames(kind),
                ProfileHistoryDatabase.MigrateLegacyJsonIfPresent, logger);

        try
        {
            OrchestrationStore.MigrateLegacyProfiles();
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "导入后迁移编排名单失败。");
        }
    }

    private static void MigrateEach<TKind>(TKind kind, IReadOnlyList<string> names,
        Action<string, TKind, ILogger> migrate, ILogger logger) where TKind : struct, Enum
    {
        foreach (var name in names)
        {
            try
            {
                migrate(name, kind, logger);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "导入后迁移名单失败：{ProfileName} ({Kind})", name, kind);
            }
        }
    }
}
