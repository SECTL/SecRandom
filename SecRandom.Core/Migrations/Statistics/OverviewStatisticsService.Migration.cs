using System.Text.Json;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums;
using SecRandom.Core.Helpers;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.HistoryStore;
using SecRandom.Shared;

namespace SecRandom.Core.Services.Stats;

public sealed partial class OverviewStatisticsService
{
    private void MigrateLegacyHistory(ConfigServiceBase configService)
    {
        lock (_gate)
        {
            var document = LoadDocument();
            var changed = false;
            if (!document.LegacyHistoryMigrated)
            {
                MigrateStudentHistory(document, configService);
                MigratePrizeHistory(document, configService);
                document.LegacyHistoryMigrated = true;
                changed = true;
            }

            if (!document.LegacyRandomNumberMigrated)
            {
                MigrateLegacyRandomNumbers(document);
                document.LegacyRandomNumberMigrated = true;
                changed = true;
            }

            if (changed)
                Save(document);
        }
    }

    private void MigrateLegacyRandomNumbers(OverviewStatistics document)
    {
        var legacyPath = Utils.GetPath("history", "random-number", "stats.json");
        if (!File.Exists(legacyPath))
            return;

        try
        {
            var legacy = JsonSerializer.Deserialize<RandomNumberStatistics>(
                SharedFileReader.ReadAllText(legacyPath), ConfigServiceBase.JsonOptions);
            if (legacy is not null && string.Equals(legacy.Format, RandomNumberStatistics.CurrentFormat,
                    StringComparison.Ordinal))
            {
                document.RandomNumbers = NormalizeRandomNumbers(legacy);
            }

            File.Move(legacyPath, legacyPath + ".migrated", overwrite: true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _logger.LogWarning(exception, "迁移旧版随机数概览数据失败：{Path}", legacyPath);
        }
    }

    private void MigrateStudentHistory(OverviewStatistics document, ConfigServiceBase configService)
    {
        foreach (var name in ProfileHistoryPaths.EnumerateProfileNames(HistoryGroupKind.RollCall))
        {
            try
            {
                var config = new StudentHistoryConfig(name, _logger, configService);
                var history = config.Data;
                if (history.TotalRounds <= 0 && history.TotalStats <= 0)
                    continue;

                if (!document.RollCall.ContainsKey(name))
                {
                    document.RollCall[name] = new OverviewProfileStatistics
                    {
                        TotalRounds = Math.Max(0, history.TotalRounds),
                        TotalDrawnCount = Math.Max(0, history.TotalStats),
                        LastDrawAt = GetLastDrawAt(history.Students.Values.Select(item => item.LastDrawnTime))
                    };
                }

                history.TotalRounds = 0;
                history.TotalStats = 0;
                config.Save();
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "迁移点名概览数据失败：名单={ProfileName}。", name);
            }
        }
    }

    private void MigratePrizeHistory(OverviewStatistics document, ConfigServiceBase configService)
    {
        foreach (var name in ProfileHistoryPaths.EnumerateProfileNames(HistoryGroupKind.Lottery))
        {
            try
            {
                var config = new PrizeHistoryConfig(name, _logger, configService);
                var history = config.Data;
                if (history.TotalRounds <= 0 && history.TotalStats <= 0)
                    continue;

                if (!document.Lottery.ContainsKey(name))
                {
                    document.Lottery[name] = new OverviewProfileStatistics
                    {
                        TotalRounds = Math.Max(0, history.TotalRounds),
                        TotalDrawnCount = Math.Max(0, history.TotalStats),
                        LastDrawAt = GetLastDrawAt(history.Prizes.Values.Select(item => item.LastDrawnTime))
                    };
                }

                history.TotalRounds = 0;
                history.TotalStats = 0;
                config.Save();
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "迁移抽奖概览数据失败：奖池={ProfileName}。", name);
            }
        }
    }

    private static DateTime? GetLastDrawAt(IEnumerable<DateTime> times)
    {
        var last = times.Where(time => time != DateTime.MinValue).DefaultIfEmpty().Max();
        return last == DateTime.MinValue ? null : last;
    }
}
