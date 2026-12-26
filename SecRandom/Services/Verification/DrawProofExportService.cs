using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Verification;
using SecRandom.Shared;
using SecRandom.Shared.Models.Verification;

namespace SecRandom.Services.Verification;

public sealed class DrawProofExportService(
    MainConfigHandler configHandler,
    ILogger<DrawProofExportService> logger)
{
    private int _cleanupScheduled;
    private static readonly TimeZoneInfo ChinaStandardTime = GetChinaStandardTime();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) }
    };

    public void WarmUp()
    {
        _ = JsonSerializer.Serialize(new DrawProof(), JsonOptions);
    }

    public DrawProofExportResult Save(DrawProof proof, DrawProofExportContext context)
    {
        var timestamp = TimeZoneInfo.ConvertTime(proof.CreatedAtUtc, ChinaStandardTime);
        var path = Utils.GetFilePath(
            "proofs",
            timestamp.ToString("yyyy-MM"),
            timestamp.ToString("yyyy-MM-dd"),
            CreateFileName(proof));
        SaveAtPath(path, proof);
        ScheduleCleanup(path);
        logger.LogInformation(
            "已导出抽取证明：ProofId={ProofId}，模式={Mode}，路径={Path}。",
            proof.ProofId, proof.Mode, path);
        return new DrawProofExportResult(path, proof);
    }

    private void ScheduleCleanup(string protectedPath)
    {
        if (Interlocked.Exchange(ref _cleanupScheduled, 1) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                RemoveExpiredProofs(configHandler.Data.General.ProofRetention.RetentionDays);
                RemoveProofsOverStorageLimit(configHandler.Data.General.ProofRetention.MaximumStorageBytes, protectedPath);
            }
            catch (Exception exception)
            {
                logger.LogDebug(exception, "抽取证明后台清理失败。");
            }
            finally
            {
                Volatile.Write(ref _cleanupScheduled, 0);
            }
        });
    }

    public void SaveAtPath(string path, DrawProof proof)
    {
        var temporaryPath = path + $".{Guid.NewGuid():N}.tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(proof, JsonOptions));
        File.Move(temporaryPath, path, true);
    }

    public IEnumerable<string> EnumerateProofPaths()
    {
        var root = Utils.GetDirectoryPath("proofs");
        return Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "*.srproof.json", SearchOption.AllDirectories)
            : [];
    }

    public bool TryRead(string path, out DrawProof? proof)
    {
        try
        {
            proof = JsonSerializer.Deserialize<DrawProof>(File.ReadAllText(path), JsonOptions);
            return proof is not null;
        }
        catch (IOException)
        {
            proof = null;
            return false;
        }
        catch (JsonException)
        {
            proof = null;
            return false;
        }
    }

    /// <summary>
    ///     Names the file by the proof's own commit-worthy facts only: the China Standard Time stamp and a prefix
    ///     of the proof id. The roster name, the filter values, and the algorithm label used to be part of this
    ///     name, which made the file system leakier than the document it contains — a name is visible in every
    ///     folder listing, backup, and support screenshot, and it carried the class and the group it was drawn
    ///     from. Older proofs keep their old names; nothing parses the name, so both shapes are read the same way.
    /// </summary>
    public static string CreateFileName(DrawProof proof)
    {
        var timestamp = TimeZoneInfo.ConvertTime(proof.CreatedAtUtc, ChinaStandardTime);
        return $"{timestamp:yyyyMMdd_HHmmss_fff}_{proof.ProofId.ToString("N")[..8]}.srproof.json";
    }

    private void RemoveExpiredProofs(int retentionDays)
    {
        if (retentionDays <= 0)
            return;

        var root = Utils.GetDirectoryPath("proofs");
        if (!Directory.Exists(root))
            return;

        var cutoff = DateTime.UtcNow.AddDays(-retentionDays);
        foreach (var path in Directory.EnumerateFiles(root, "*.srproof.json", SearchOption.AllDirectories))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(path) < cutoff)
                    File.Delete(path);
            }
            catch (IOException exception)
            {
                logger.LogDebug(exception, "跳过正在使用的过期证明文件：{Path}。", path);
            }
            catch (UnauthorizedAccessException exception)
            {
                logger.LogDebug(exception, "无权删除过期证明文件：{Path}。", path);
            }
        }
    }

    private void RemoveProofsOverStorageLimit(long maximumStorageBytes, string protectedPath)
    {
        if (maximumStorageBytes <= 0)
            return;

        var root = Utils.GetDirectoryPath("proofs");
        if (!Directory.Exists(root))
            return;

        var files = Directory.EnumerateFiles(root, "*.srproof.json", SearchOption.AllDirectories)
            .Select(path => new FileInfo(path))
            .OrderBy(file => file.LastWriteTimeUtc)
            .ThenBy(file => file.FullName, StringComparer.Ordinal)
            .ToList();
        var totalBytes = files.Sum(file => file.Length);
        foreach (var file in files)
        {
            if (totalBytes <= maximumStorageBytes)
                break;

            // The proof saved by this very call must survive its own cleanup: the attestation queue was
            // handed this path and would otherwise be left pointing at a file that never landed.
            if (string.Equals(file.FullName, protectedPath, StringComparison.Ordinal))
                continue;

            try
            {
                var length = file.Length;
                file.Delete();
                totalBytes -= length;
            }
            catch (IOException exception)
            {
                logger.LogDebug(exception, "跳过正在使用的超限证明文件：{Path}。", file.FullName);
            }
            catch (UnauthorizedAccessException exception)
            {
                logger.LogDebug(exception, "无权删除超限证明文件：{Path}。", file.FullName);
            }
        }
    }

    private static TimeZoneInfo GetChinaStandardTime()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
        }
    }
}

public sealed record DrawProofExportResult(string Path, DrawProof Proof);

public sealed record DrawProofExportContext(string ListName, IReadOnlyList<string> FilterLabels)
{
    public static DrawProofExportContext ForStudents(string listName, string group = "", string gender = "", string courseName = "")
    {
        List<string> filters = [];
        if (!string.IsNullOrWhiteSpace(group))
            filters.Add($"组别={group}");
        if (!string.IsNullOrWhiteSpace(gender))
            filters.Add($"性别={gender}");
        if (!string.IsNullOrWhiteSpace(courseName))
            filters.Add($"课程={courseName}");
        return new DrawProofExportContext(listName, filters);
    }

    public static DrawProofExportContext ForPrizes(string listName) =>
        new(listName, []);
}
