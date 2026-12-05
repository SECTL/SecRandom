using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Enums;

namespace SecRandom.Core.Services.HistoryStore;

/// <summary>
///     启动时把还没迁移的旧版 JSON 历史一次性迁到 SQLite。
///     <see cref="ProfileHistoryDatabase" /> 的迁移本来由「第一次读取某个档案」触发，但一个再也不被打开的旧档案
///     就永远不会迁移，用户在磁盘上会一直看到 <c>{name}.json</c>，看起来像迁移丢了。这里在启动时把两个历史目录
///     扫一遍：<see cref="ProfileHistoryDatabase.MigrateLegacyJsonIfPresent" /> 内部对「数据库已存在」（已经是 SQL）
///     的档案直接短路，所以已经迁移过的档案不会被二次触碰，出问题时旧 JSON 也会原样保留。
/// </summary>
internal sealed class LegacyHistoryMigrationService(ILogger<LegacyHistoryMigrationService> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        MigrateKind(HistoryGroupKind.RollCall);
        MigrateKind(HistoryGroupKind.Lottery);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private void MigrateKind(HistoryGroupKind kind)
    {
        foreach (var name in ProfileHistoryPaths.EnumerateLegacyJsonNames(kind))
        {
            try
            {
                ProfileHistoryDatabase.MigrateLegacyJsonIfPresent(name, kind, logger);
            }
            catch (Exception exception)
            {
                // 单个档案失败不影响其它档案：迁移失败时 MigrateLegacyJsonIfPresent 自己也会保留原 JSON。
                logger.LogWarning(exception, "启动迁移历史 JSON 失败：档案={ProfileName}，类型={Kind}。", name, kind);
            }
        }
    }
}
