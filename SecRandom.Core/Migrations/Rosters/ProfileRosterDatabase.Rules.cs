using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Orchestration;
using SecRandom.Core.Services.Orchestration;
using SecRandom.Core.Models;
using SecRandom.Shared.DataRoot;

namespace SecRandom.Core.Services.Profiles;

internal static partial class ProfileRosterDatabase
{
    // 只导入原来启用的安排。保留原 ID 以延续轮次，旧库及未启用的安排留作回退副本。
    internal static void ImportActiveSchedules(ILogger logger)
    {
        try
        {
            var store = new OrchestrationStore();
            foreach (var profile in store.LoadAll().Where(p => p.IsActive))
            {
                var key = new DrawListKey(profile.SourceListName, profile.Target == OrchestrationTarget.Lottery);
                if (!RosterSelection.IsUsable(key.Name) || !ProfileConfigNameIsValid(key.Name) ||
                    ReadRules(key) is not JsonElement json ||
                    json.Deserialize<StoredRosterRules>(ConfigServiceBase.JsonOptions) is not { Schedule: null } rules ||
                    rules.Rules.AlgorithmId != DrawModeCatalog.OrchestratedOptionId) continue;
                UpdateRules(key, rules with { Schedule = RosterSchedule.FromLegacy(profile) }, logger);
            }
        }
        catch (Exception error) when (error is JsonException or SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            logger.LogWarning(error, "导入旧编排失败，保留原数据，下次启动重试。");
        }
    }

    // 首次升级只补名单级附加属性；不反序列化、重写任何成员或历史，失败后下次启动可重试。
    internal static void MigrateRules(ProfileRosterKind kind, MainConfigModel model, ILogger logger)
    {
        var path = ProfileRosterPaths.DatabasePath(kind);
        if (!File.Exists(path))
            return;
        try
        {
            using var connection = Open(path, SqliteOpenMode.ReadWrite);
            if (!IsCurrentDatabase(connection))
                return;
            var defaults = StoredRosterRules.FromConfig(model, kind == ProfileRosterKind.Lottery);
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT OR IGNORE INTO attached_objects(profile_name, control_id, payload)
                SELECT profile_name, $id, $payload FROM profiles WHERE substr(profile_name,1,2) = $prefix
                """;
            command.Parameters.AddWithValue("$prefix", DrawStorage.Prefix(kind == ProfileRosterKind.Lottery));
            command.Parameters.AddWithValue("$id", StoredRosterRules.AttachmentId.ToString("D"));
            command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(defaults, ConfigServiceBase.JsonOptions));
            var count = command.ExecuteNonQuery();
            if (count > 0)
                logger.LogInformation("已迁移 {Count} 份名单的抽取规则。", count);
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "名单抽取规则迁移失败，未迁移的名单暂时沿用原抽取设置。");
        }
    }
}
