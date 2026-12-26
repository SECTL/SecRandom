using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Services.Config;
using SecRandom.Shared;
using SecRandom.Core.Services.Archive;

namespace SecRandom.Services.ImportExport;

public sealed class AutomaticBackupService(
    MainConfigHandler configHandler,
    IImportExportService importExportService,
    ILogger<AutomaticBackupService> logger) : BackgroundService
{
    public static string? LastError { get; private set; }
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);
    private readonly string _backupDirectory = Path.Combine(Utils.DataRoot, "backup");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CreateBackupWhenDueAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                logger.LogError(ex, "自动备份失败。");
            }

            try
            {
                await Task.Delay(CheckInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task CreateBackupWhenDueAsync(CancellationToken cancellationToken)
    {
        var settings = configHandler.Data.General.Backup;
        var intervalDays = Math.Max(1, settings.AutoBackupIntervalDays);
        if (!settings.AutoBackupEnabled || DataArchiveService.GetBackupRoots(settings).Count == 0 || !IsDue(intervalDays))
            return;

        var path = await Task.Run(
            () => importExportService.CreateAutomaticBackup(cancellationToken),
            cancellationToken).ConfigureAwait(false);
        LastError = null;
        logger.LogInformation("已创建自动备份：文件={FileName}。", Path.GetFileName(path));
    }

    private bool IsDue(int intervalDays)
    {
        if (!Directory.Exists(_backupDirectory))
            return true;

        var latest = DataArchiveService.EnumerateBackups(_backupDirectory, true)
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .FirstOrDefault();
        return latest is null || DateTime.UtcNow - latest.LastWriteTimeUtc >= TimeSpan.FromDays(intervalDays);
    }
}
