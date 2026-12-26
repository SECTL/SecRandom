using Microsoft.Extensions.Logging;

namespace SecRandom.Core.Services.Stats;

public sealed partial class RandomNumberStatisticsService
{
    private RandomNumberStatistics MigrateLegacyStatistics()
    {
        if (string.IsNullOrWhiteSpace(_legacyFilePath) || !File.Exists(_legacyFilePath))
            return new RandomNumberStatistics();

        try
        {
            var legacy = LoadFromPath(_legacyFilePath);
            Save(legacy);
            try
            {
                File.Move(_legacyFilePath, _legacyFilePath + ".migrated", overwrite: true);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "随机数统计已迁移，但无法改名旧文件：{Path}", _legacyFilePath);
            }
            return legacy;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _logger.LogWarning(exception, "迁移旧版随机数统计失败：{Path}", _legacyFilePath);
            return new RandomNumberStatistics();
        }
    }
}
