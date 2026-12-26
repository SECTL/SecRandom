using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums;
using SecRandom.Core.Models;
using SecRandom.Shared.DataRoot;

namespace SecRandom.Core.Services.Profiles;

internal static partial class ProfileRosterDatabase
{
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
