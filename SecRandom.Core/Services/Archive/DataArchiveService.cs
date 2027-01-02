using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using LR = SecRandom.Core.Langs.Common.Resources;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Helpers;
using SecRandom.Core.Migrations;
using SecRandom.Core.Models;
using SecRandom.Core.Models.SubConfigs.General;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Notification;
using SecRandom.Core.Services.Profiles;
using SecRandom.Shared;
using SecRandom.Shared.Abstraction;
using SecRandom.Shared.DataRoot;

namespace SecRandom.Core.Services.Archive;

/// <summary>
///     Platform-neutral SecRandom v3 backup/archive engine: settings envelope export/import,
///     full-data ZIP archives, manifest generation and per-file SHA-256 validation, the v3
///     producer_version gate, staging + previous commit with rollback, and backup trimming.
///     Platform-specific post-import refresh work is delegated to <see cref="IArchivePostImportHooks" />.
/// </summary>
public sealed partial class DataArchiveService(
    MainConfigHandler configHandler,
    IProfileService profileService,
    IArchivePostImportHooks postImportHooks,
    IArchivePreImportGuard preImportGuard,
    ILogger<DataArchiveService> logger)
{
    /// <summary>
    /// Size limit for settings JSON and small archive metadata. Local ZIP archives have separate limits.
    /// </summary>
    public const long MaxTransferBytes = 16L * 1024 * 1024;

    private const string ArchiveFormatName = "secrandom-archive";
    private const int MaxEntries = 20_000;
    private const long MaxEntryBytes = 512L * 1024 * 1024;
    public const long MaxTotalBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>
    ///     Every data root an archive may carry. Theme resources are absent on purpose: the theme
    ///     library was removed, so `theme`/`themes` are neither exported nor committed, and legacy
    ///     archives that still list them are skipped entry by entry instead of failing.
    /// </summary>
    /// <summary>
    ///     Arrangement lists (编排名单) live under <c>config/</c> but are the one <c>config</c> segment committed as a
    ///     directory, so they need their own root: <see cref="GetRoots" /> otherwise folds every <c>config/</c> path
    ///     into <c>config/settings.json</c> and the section would silently disappear on import.
    /// </summary>
    private const string OrchestrationRoot = "config/orchestration";
    private const string OrchestrationDatabasePath = "config/orchestration.sro";
    private const string OverviewPath = "config/overview.json";

    private static readonly string[] AllDataRoots =
    [
        "config/settings.json", OverviewPath, OrchestrationDatabasePath, OrchestrationRoot, "list", "history", "TEMP", "proofs",
        "audio", "CSES", "images", "Language", "logs", "texts", "animations"
    ];

    /// <summary>Device-identity path that no restore may commit even if an archive carries it.</summary>
    private const string DeviceUuidPath = "config/device-uuid.json";

    private readonly string _dataDirectory = Utils.DataRoot;
    private readonly string _backupDirectory = Path.Combine(Utils.DataRoot, "backup");
    internal static readonly object OperationLock = new();

    public Task<string> ExportSettingsAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            SaveCurrentState();
            EnsureParents(destinationPath);
            var envelope = new SettingsEnvelope
            {
                CreatedUtc = DateTime.UtcNow,
                ProducerVersion = GlobalConstants.Version,
                Settings = JsonSerializer.SerializeToElement(configHandler.Data, ConfigServiceBase.JsonOptions),
                Web = JsonSerializer.SerializeToElement(WebState.From(configHandler.Data), WebArchive.Json)
            };
            var content = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, ConfigServiceBase.JsonOptions));
            EnsureTransferSize(content.LongLength, "settings export");
            var temporaryPath = destinationPath + $".{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(temporaryPath, content);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporaryPath, destinationPath, overwrite: true);
            }
            finally { TryDeletePath(temporaryPath); }
            return destinationPath;
        }, cancellationToken);
    }

    public Task<string> ExportAllDataAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => CreateArchive(destinationPath, ArchiveKind.AllData, AllDataRoots, cancellationToken), cancellationToken);
    }

    public Task<ImportInspection> InspectSettingsAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => InspectSettings(sourcePath, cancellationToken), cancellationToken);
    }

    public Task<ImportInspection> InspectAllDataAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => InspectArchive(sourcePath, cancellationToken), cancellationToken);
    }

    public Task<ImportResult> ImportSettingsAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            lock (OperationLock)
            {
                var sourceCopy = CreateImportSourceCopy(sourcePath, cancellationToken);
                try
                {
                    var inspection = InspectSettings(sourceCopy, cancellationToken);
                    if (!inspection.IsSupportedV3)
                        throw CreateUnsupportedVersionException(inspection);

                    var warnings = new List<string>(inspection.Warnings);
                    var candidate = ReadSettingsCandidate(sourceCopy);
                    ValidateSettingsCandidate(candidate);
                    // 导入会把整份配置换掉，保护开着时必须先过一次新鲜验证
                    AuthorizeImport();

                    SaveCurrentState();
                    var snapshot = CreateArchive(CreateBackupPath("pre_import_settings"), ArchiveKind.PreImportSettings,
                        ["config/settings.json"], cancellationToken);

                    AtomicWriteSettings(candidate);
                    ReloadCoreRuntimeState();
                    warnings.AddRange(postImportHooks.OnSettingsImported());
                    return new ImportResult(snapshot, 1, warnings, []);
                }
                finally
                {
                    TryDeletePath(sourceCopy);
                }
            }
        }, cancellationToken);
    }

    public Task<ImportResult> ImportAllDataAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ImportArchive(sourcePath, createSnapshot: true, cancellationToken), cancellationToken);
    }

    public string CreateManualBackup(IReadOnlyCollection<string> roots)
    {
        if (roots.Count == 0)
            throw new InvalidOperationException(LR.M_ArchiveSelectionRequired);
        lock (OperationLock)
            return CreateArchive(CreateBackupPath("manual"), ArchiveKind.ManualBackup, roots, CancellationToken.None);
    }

    public string CreateAutomaticBackup(CancellationToken cancellationToken = default)
    {
        var roots = GetBackupRoots(configHandler.Data.General.Backup);
        if (roots.Count == 0) throw new InvalidOperationException(LR.M_ArchiveSelectionRequired);
        lock (OperationLock)
            return CreateArchive(CreateBackupPath("auto"), ArchiveKind.AutomaticBackup, roots, cancellationToken);
    }

    public static IReadOnlyList<string> GetBackupRoots(BackupConfig backup)
    {
        var roots = new List<string>();
        if (backup.IncludeConfig)
            roots.AddRange(["config/settings.json", OverviewPath, OrchestrationDatabasePath, OrchestrationRoot, "texts"]);
        if (backup.IncludeList) roots.AddRange(["list", "TEMP"]);
        if (backup.IncludeAnimations) roots.Add("animations");
        if (backup.IncludeHistory) roots.Add("history");
        if (backup.IncludeProofs) roots.Add("proofs");
        if (backup.IncludeAudio) roots.Add("audio");
        if (backup.IncludeCses) roots.Add("CSES");
        if (backup.IncludeImages) roots.Add("images");
        if (backup.IncludeLogs) roots.Add("logs");

        return roots;
    }

    public Task<ImportResult> RestoreBackupAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ImportArchive(sourcePath, createSnapshot: true, cancellationToken), cancellationToken);
    }

    private ImportResult ImportArchive(string sourcePath, bool createSnapshot, CancellationToken cancellationToken)
    {
        lock (OperationLock)
        {
            var sourceCopy = CreateImportSourceCopy(sourcePath, cancellationToken, MaxTotalBytes);
            try
            {
                var inspection = InspectArchive(sourceCopy, cancellationToken);
                if (inspection.Kind == ArchiveKind.Diagnostic)
                    throw new InvalidDataException(LR.M_ArchiveDiagnostic);
                if (inspection.Kind == ArchiveKind.CloudBackup)
                    throw new InvalidDataException(LR.M_ArchiveCloud);
                if (!inspection.IsSupportedV3)
                    throw CreateUnsupportedVersionException(inspection);

                var staging = DataStorageLayout.Resolve(_dataDirectory, ".import-staging", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(staging);
                try
                {
                    var warnings = new List<string>(inspection.Warnings);
                    var importedFiles = ExtractCurrentArchive(sourceCopy, staging, cancellationToken);

                    ValidateCandidate(staging);
                    ProfileMigrations.PrepareArchive(staging);

                    SaveCurrentState();
                    var snapshot = string.Empty;
                    if (createSnapshot)
                        snapshot = CreateArchive(CreateBackupPath("pre_import_all_data"), ArchiveKind.PreImportAllData,
                            AllDataRoots, cancellationToken);

                    var rootsToCommit = inspection.Kind == ArchiveKind.AllData
                        ? AllDataRoots
                        : inspection.Roots;
                    CommitCandidate(staging, rootsToCommit, inspection.Kind == ArchiveKind.AllData, warnings);
                    ProfileMigrations.AfterArchiveCommit(logger);
                    ReloadCoreRuntimeState(rootsToCommit.Contains("list", StringComparer.OrdinalIgnoreCase));
                    warnings.AddRange(postImportHooks.OnAllDataImported());
                    return new ImportResult(snapshot, importedFiles, warnings, []);
                }
                finally
                {
                    TryDeleteDirectory(staging);
                }
            }
            catch
            {
                logger.LogWarning("导入未完成，当前数据保持不变。来源文件={FileName}", Path.GetFileName(sourcePath));
                throw;
            }
            finally
            {
                TryDeletePath(sourceCopy);
            }
        }
    }

    private ImportInspection InspectSettings(string sourcePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureTransferFileSize(sourcePath, "settings import");
        using var document = JsonDocument.Parse(File.ReadAllText(sourcePath));
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return new ImportInspection(ArchiveFormat.Unknown, null, string.Empty, 0, 0, [], [LR.M_ArchiveRoot]);

        var root = document.RootElement;
        var producerVersion = root.TryGetProperty("producer_version", out var version)
            ? version.GetString() ?? string.Empty
            : string.Empty;
        if (!root.TryGetProperty("format", out var format) || format.GetString() != "secrandom-settings" ||
            !root.TryGetProperty("schema_version", out var schemaVersion) || !schemaVersion.TryGetInt32(out var schema) || schema != 1 ||
            !root.TryGetProperty("settings", out _))
            return new ImportInspection(ArchiveFormat.Unknown, null, producerVersion, 0, 0, [], [LR.M_ArchiveInvalidSettings]);

        return IsSupportedV3ProducerVersion(producerVersion)
            ? new ImportInspection(ArchiveFormat.Current, null, producerVersion, 1, new FileInfo(sourcePath).Length, ["config/settings.json"], [])
            : new ImportInspection(ArchiveFormat.Unknown, null, producerVersion, 0, 0, [], [LR.M_ArchiveSettingsVersion]);
    }

    private ImportInspection InspectArchive(string sourcePath, CancellationToken cancellationToken)
    {
        EnsureTransferFileSize(sourcePath, "archive import", MaxTotalBytes);
        using var archive = ZipFile.OpenRead(sourcePath);
        ValidateArchiveEntries(archive, cancellationToken);
        var manifestEntry = archive.GetEntry("manifest.json");
        if (manifestEntry is not null)
        {
            var manifest = ReadJsonEntry<ArchiveManifest>(manifestEntry);
            if (manifest is null || manifest.Format != ArchiveFormatName || manifest.SchemaVersion != 1 ||
                !Enum.TryParse<ArchiveKind>(manifest.Kind, out var kind))
                throw new InvalidDataException(LR.M_ArchiveInvalidManifest);
            ValidateManifest(archive, manifest, cancellationToken);
            return IsSupportedV3ProducerVersion(manifest.ProducerVersion)
                ? new ImportInspection(ArchiveFormat.Current, kind, manifest.ProducerVersion, manifest.Files.Count,
                    manifest.Files.Sum(item => item.Length), GetRoots(manifest.Files.Select(item => item.Path)), [])
                : new ImportInspection(ArchiveFormat.Unknown, kind, manifest.ProducerVersion, manifest.Files.Count,
                    manifest.Files.Sum(item => item.Length), [], [LR.M_ArchiveVersion]);
        }

        return new ImportInspection(ArchiveFormat.Unknown, null, string.Empty, 0, 0, [], [LR.M_ArchiveMissingManifest]);
    }

    private static bool IsSupportedV3ProducerVersion(string producerVersion)
    {
        // producer_version is the raw GlobalConstants.Version, which keeps SemVer pre-release and
        // build metadata suffixes (for example v3.0.0-alpha.2). System.Version rejects those, so a
        // pre-release build would otherwise refuse to restore an archive it produced itself.
        var normalized = producerVersion.Trim().TrimStart('v', 'V');
        var metadataIndex = normalized.IndexOfAny(['-', '+']);
        if (metadataIndex >= 0)
            normalized = normalized[..metadataIndex];
        return Version.TryParse(normalized, out var version) && version.Major == 3;
    }

    private static InvalidDataException CreateUnsupportedVersionException(ImportInspection inspection)
    {
        var detectedVersion = string.IsNullOrWhiteSpace(inspection.ProducerVersion)
            ? LR.M_ArchiveUnknownVersion
            : inspection.ProducerVersion;
        var detail = inspection.Warnings.FirstOrDefault();
        return new InvalidDataException(string.Format(LR.M_ArchiveDetectedVersion,
            string.IsNullOrWhiteSpace(detail) ? LR.M_ArchiveUnsupported : detail, detectedVersion));
    }

    private string CreateArchive(string destinationPath, ArchiveKind kind, IEnumerable<string> roots, CancellationToken cancellationToken)
    {
        lock (OperationLock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var temporaryPath = destinationPath + $".{Guid.NewGuid():N}.tmp";
            try
            {
                SaveCurrentState();
                EnsureParents(temporaryPath);
                var files = new List<ArchiveFileEntry>();
                long sourceBytes = 0;
                var web = kind == ArchiveKind.AllData ? new WebArchiveExport(configHandler.Data, logger) : null;
                using (var archive = ZipFile.Open(temporaryPath, ZipArchiveMode.Create))
                {
                    foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        AddRootToArchive(archive, root, files, ref sourceBytes, cancellationToken, web);
                    }
                    if (files.Count < MaxEntries - 1) web?.Write(archive, files, MaxTotalBytes - sourceBytes);
                    ArchiveZipWriter.WriteManifest(archive, kind, files);
                }

                RepackOvercompressedEntries(temporaryPath, cancellationToken);
                EnsureTransferFileSize(temporaryPath, "archive export", MaxTotalBytes);
                InspectArchive(temporaryPath, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporaryPath, destinationPath, overwrite: kind == ArchiveKind.AllData);
                if (kind == ArchiveKind.AutomaticBackup) TrimBackups(destinationPath);
                logger.LogInformation("已创建数据归档：类型={Kind}，文件={FileName}，文件数={Count}", kind, Path.GetFileName(destinationPath), files.Count);
                return destinationPath;
            }
            catch
            {
                TryDeletePath(temporaryPath);
                throw;
            }
        }
    }

    private void AddRootToArchive(ZipArchive archive, string root, List<ArchiveFileEntry> files, ref long sourceBytes,
        CancellationToken cancellationToken, WebArchiveExport? web)
    {
        var normalized = NormalizePath(root);
        if (!IsManagedPath(normalized))
            return;

        var source = DataStorageLayout.Resolve(_dataDirectory, normalized.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(source))
        {
            AddFileToArchive(archive, source, normalized, files, ref sourceBytes, cancellationToken, web);
            return;
        }
        if (!Directory.Exists(source))
            return;

        var entries = Directory.EnumerateFiles(source, "*", new EnumerationOptions
            { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false });
        if (normalized == "TEMP") entries = entries.OrderBy(file => Path.GetFileName(file).Contains(' '));
        var recordPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = NormalizePath(Path.Combine(normalized, Path.GetRelativePath(source, file)));
            if ((relative.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) ||
                 relative.EndsWith("-shm", StringComparison.OrdinalIgnoreCase)) && IsLiveDatabase(file[..^4]))
                continue;
            if (IsManagedPath(relative) && !relative.StartsWith("audio/voice/", StringComparison.OrdinalIgnoreCase))
                AddFileToArchive(archive, file, DrawFileMigration.ArchivePath(relative, recordPaths), files, ref sourceBytes, cancellationToken, web);
        }
    }

    private static void AddFileToArchive(ZipArchive archive, string source, string entryPath, List<ArchiveFileEntry> files,
        ref long sourceBytes, CancellationToken cancellationToken, WebArchiveExport? web)
    {
        if (IsLiveDatabase(source))
        {
            var snapshot = Path.Combine(Path.GetTempPath(), $"secrandom-{Guid.NewGuid():N}.sqlite");
            try
            {
                SnapshotDatabase(source, snapshot);
                web?.Capture(snapshot, entryPath);
                if (entryPath == "list/" + DrawStorage.Database)
                {
                    // 从同一份 SQLite 在线快照生成 v3 的两个兼容条目，避免导出期间两次读取不同步。
                    foreach (var kind in new[] { ProfileRosterKind.RollCall, ProfileRosterKind.Lottery })
                    {
                        var split = snapshot + "." + kind;
                        try
                        {
                            if (ProfileRosterDatabase.ExportArchiveList(snapshot, split, kind))
                                AddFileToArchiveCore(archive, split, "list/" + ProfileRosterDatabase.SplitName(kind),
                                    files, ref sourceBytes, cancellationToken);
                        }
                        finally { TryDeletePath(split); }
                    }
                }
                else AddFileToArchiveCore(archive, snapshot, entryPath, files, ref sourceBytes, cancellationToken);
            }
            finally { TryDeletePath(snapshot); }
            return;
        }
        AddFileToArchiveCore(archive, source, entryPath, files, ref sourceBytes, cancellationToken);
    }

    private static void SnapshotDatabase(string source, string snapshot)
    {
        using (var input = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        using (var output = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = snapshot, Pooling = false }.ToString()))
        {
            input.Open();
            output.Open();
            input.BackupDatabase(output);
        }
    }

    private static void AddFileToArchiveCore(ZipArchive archive, string source, string entryPath, List<ArchiveFileEntry> files,
        ref long sourceBytes, CancellationToken cancellationToken)
    {
        var fileLength = new FileInfo(source).Length;
        sourceBytes = checked(sourceBytes + fileLength);
        EnsureTransferSize(sourceBytes, "archive export", MaxTotalBytes);
        EnsureTransferSize(fileLength, "archive entry", MaxEntryBytes);
        var entry = archive.CreateEntry(entryPath, CompressionLevel.Fastest);
        // 日志等应用自己仍在写入的文件必须用宽松共享读取，否则导出的整个归档会因共享冲突失败
        using var input = SharedFileReader.OpenRead(source);
        using var output = entry.Open();
        var hash = CopyAndHash(input, output, cancellationToken, out var length, MaxEntryBytes);
        files.Add(new ArchiveFileEntry { Path = entryPath, Length = length, Sha256 = hash });
    }

    private static bool ExceedsCompressionRatio(ZipArchiveEntry entry) =>
        entry.Length > 0 && (entry.CompressedLength == 0 || entry.Length / entry.CompressedLength > 200);

    // Only our own fresh output can reach this step. Reuse the original snapshot and keep the
    // import limit intact even for exceptionally repetitive data, such as empty SQLite pages.
    private static void RepackOvercompressedEntries(string path, CancellationToken cancellationToken)
    {
        var replacement = path + ".repack";
        try
        {
            using (var source = ZipFile.OpenRead(path))
            {
                if (!source.Entries.Any(ExceedsCompressionRatio)) return;
                using var target = ZipFile.Open(replacement, ZipArchiveMode.Create);
                foreach (var entry in source.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var compression = ExceedsCompressionRatio(entry) ? CompressionLevel.NoCompression : CompressionLevel.Fastest;
                    using var input = entry.Open();
                    using var output = target.CreateEntry(entry.FullName, compression).Open();
                    CopyAndHash(input, output, cancellationToken, out _, entry.Length);
                }
            }
            File.Move(replacement, path, true);
        }
        finally { TryDeletePath(replacement); }
    }

    // Old archives can also contain opaque legacy files with a database suffix.
    private static bool IsLiveDatabase(string path)
    {
        if (!IsSqlitePayload(path) || !File.Exists(path)) return false;
        using var stream = SharedFileReader.OpenRead(path);
        Span<byte> header = stackalloc byte[16];
        return stream.ReadAtLeast(header, 16, throwOnEndOfStream: false) == 16 && header.SequenceEqual("SQLite format 3\0"u8);
    }

    private static bool IsSqlitePayload(string path) =>
        path.EndsWith(".srl", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".srhdb", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".sro", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(SecRandom.Shared.Utils.TextLibraryDatabaseExtension, StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith("-shm", StringComparison.OrdinalIgnoreCase);

    private int ExtractCurrentArchive(string sourcePath, string staging, CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(sourcePath);
        var count = 0;
        foreach (var entry in archive.Entries.Where(entry => !string.IsNullOrEmpty(entry.Name)))
        {
            if (entry.FullName == "manifest.json")
                continue;
            var path = NormalizePath(entry.FullName);
            if (!IsManagedPath(path) || path.StartsWith("audio/voice/", StringComparison.OrdinalIgnoreCase))
                continue;
            ExtractEntry(entry, Path.Combine(staging, path.Replace('/', Path.DirectorySeparatorChar)), cancellationToken);
            count++;
        }
        return count;
    }

    private MainConfigModel ReadSettingsCandidate(string sourcePath)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(sourcePath));
        var root = document.RootElement;
        if (root.TryGetProperty("settings", out var settings))
            return DeserializeSettings(settings.GetRawText());
        throw new InvalidDataException(LR.M_ArchiveMissingSettings);
    }

    private static MainConfigModel DeserializeSettings(string json)
    {
        return JsonSerializer.Deserialize<MainConfigModel>(json, ConfigServiceBase.JsonOptions)
               ?? throw new InvalidDataException(LR.M_ArchiveUnreadable);
    }

    private void CommitCandidate(string staging, IReadOnlyList<string> roots, bool replaceMissingRoots, List<string> warnings)
    {
        var previous = Path.Combine(staging, "previous");
        Directory.CreateDirectory(previous);
        var committed = new List<(string Target, string Previous)>();
        try
        {
            foreach (var root in roots.Select(NormalizePath).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (IsFixedFileRoot(root) && Directory.Exists(Path.Combine(staging, root)))
                    throw new InvalidDataException(root);
                if (!IsManagedPath(root) || root.StartsWith("logs", StringComparison.OrdinalIgnoreCase))
                    continue;
                var candidate = Path.Combine(staging, root.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(candidate) && !Directory.Exists(candidate))
                {
                    if (!replaceMissingRoots || root == "animations" || root.StartsWith("config/", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var emptyTarget = DataStorageLayout.Resolve(_dataDirectory, root.Replace('/', Path.DirectorySeparatorChar));
                    var emptyOld = Path.Combine(previous, root.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(emptyTarget))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(emptyOld)!);
                        File.Move(emptyTarget, emptyOld, true);
                        committed.Add((emptyTarget, emptyOld));
                    }
                    else if (Directory.Exists(emptyTarget))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(emptyOld)!);
                        Directory.Move(emptyTarget, emptyOld);
                        committed.Add((emptyTarget, emptyOld));
                    }
                    continue;
                }
                var target = DataStorageLayout.Resolve(_dataDirectory, root.Replace('/', Path.DirectorySeparatorChar));
                // The standalone orchestration database is replaced without its parent directory.
                // A live WAL or journal must never be replayed against the restored file.
                if ((root.Equals(OrchestrationDatabasePath, StringComparison.OrdinalIgnoreCase) || root == "list/" + DrawStorage.Database) &&
                    (File.Exists(target + "-wal") || File.Exists(target + "-shm") || File.Exists(target + "-journal")))
                    throw new IOException(LR.M_ArchiveBusy);
                var old = Path.Combine(previous, root.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(old)!);
                var targetMovedToPrevious = false;
                if (File.Exists(target))
                {
                    File.Move(target, old, true);
                    targetMovedToPrevious = true;
                }
                else if (Directory.Exists(target))
                {
                    Directory.Move(target, old);
                    targetMovedToPrevious = true;
                }

                if (targetMovedToPrevious)
                    committed.Add((target, old));

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (IsFixedFileRoot(root) || File.Exists(candidate)) File.Move(candidate, target, true);
                else Directory.Move(candidate, target);

                if (!targetMovedToPrevious)
                    committed.Add((target, old));
            }

            var logs = Path.Combine(staging, "logs");
            if (Directory.Exists(logs))
            {
                var importedLogs = DataStorageLayout.Resolve(_dataDirectory, "logs", $"imported-{DateTime.UtcNow:yyyyMMddHHmmss}");
                Directory.CreateDirectory(Path.GetDirectoryName(importedLogs)!);
                Directory.Move(logs, importedLogs);
                warnings.Add(LR.M_ArchiveLogs);
            }
        }
        catch
        {
            foreach (var (target, old) in committed.AsEnumerable().Reverse())
            {
                TryDeletePath(target);
                if (File.Exists(old)) File.Move(old, target, true);
                else if (Directory.Exists(old)) Directory.Move(old, target);
            }
            throw;
        }
    }

    /// <summary>按启动时的规则重新选择现有名单，避免旧设置在下次保存时创建空名单。</summary>
    private void ReloadCoreRuntimeState(bool restoredLists = false)
    {
        configHandler.Reload();
        var model = configHandler.Data;
        if (restoredLists)
            ProfileMigrations.MigrateRosterRules(model, logger);
        ProfileMigrations.MigrateQuickDrawDefault(configHandler, logger);
        var students = ProfileRosterDatabase.ResolveProfileName(ProfileRosterKind.RollCall, model, logger);
        var prizes = ProfileRosterDatabase.ResolveProfileName(ProfileRosterKind.Lottery, model, logger);
        profileService.LoadStudentProfile(students ?? string.Empty, saveCurrent: false);
        profileService.LoadPrizeProfile(prizes ?? string.Empty, saveCurrent: false);
    }

    private string CreateImportSourceCopy(string sourcePath, CancellationToken cancellationToken, long limit = MaxTransferBytes)
    {
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException(LR.M_ArchiveNotFound, sourcePath);

        EnsureTransferFileSize(sourcePath, "import source", limit);

        var sourceCopy = DataStorageLayout.Resolve(_dataDirectory, ".import-staging", $"{Guid.NewGuid():N}.source");
        EnsureParents(sourceCopy);
        try
        {
            using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var output = new FileStream(sourceCopy, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            CopyAndHash(input, output, cancellationToken, out _, limit);
            return sourceCopy;
        }
        catch
        {
            TryDeletePath(sourceCopy);
            throw;
        }
    }

    private void AtomicWriteSettings(MainConfigModel model)
    {
        var path = model.ConfigFilePath;
        var temporary = path + ".importing";
        EnsureParents(path);
        File.WriteAllText(temporary, JsonSerializer.Serialize(model, ConfigServiceBase.JsonOptions), Encoding.UTF8);
        File.Move(temporary, path, true);
    }

    private void SaveCurrentState()
    {
        configHandler.Save();
        profileService.SaveProfile();
    }

    private static void ValidateJsonFile(string path)
    {
        using var input = File.OpenRead(path);
        using var document = JsonDocument.Parse(input);
    }

    private void ValidateCandidate(string staging)
    {
        TextLibraryService.ValidateArchiveCandidate(Path.Combine(staging, "texts"));
        var candidate = ReadCandidateSettings(staging);
        if (candidate is not null)
            ValidateSettingsCandidate(candidate);

        // 归档可能带着整份配置，也可能只带名单；无论哪种，导入都是整体替换这台机器上的数据，
        // 所以保护开着时一律先过一次新鲜验证，而不是只在那份归档里恰好有 settings.json 时才问。
        AuthorizeImport();

        // Legacy roster/history JSON remains importable, but SQLite databases and their sidecars are
        // opaque archive payloads. In particular, *.json.migrated is a rollback copy, not a JSON
        // profile, so do not parse it during staging validation.
        foreach (var path in EnumerateJsonFiles(Path.Combine(staging, "list")))
            ValidateJsonFile(path);
        foreach (var path in EnumerateJsonFiles(Path.Combine(staging, "history")))
            ValidateJsonFile(path);

        // 编排名单整段是这台机器上的数据：坏 JSON 在导入后只会静默变成"没有名单"，所以提交前先解析一次。
        var orchestrationDirectory = Path.Combine(staging, OrchestrationRoot.Replace('/', Path.DirectorySeparatorChar));
        if (Directory.Exists(orchestrationDirectory))
            foreach (var path in Directory.EnumerateFiles(orchestrationDirectory, "*.json", SearchOption.AllDirectories))
                ValidateJsonFile(path);
    }

    /// <summary>
    ///     归档里可能没有 settings.json（例如只带名单的归档），此时没有可比较的安全设置。
    /// </summary>
    private static IEnumerable<string> EnumerateJsonFiles(string directory)
    {
        if (!Directory.Exists(directory))
            return [];

        return Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories)
            .Where(path => !path.EndsWith(".json.migrated", StringComparison.OrdinalIgnoreCase));
    }

    private static MainConfigModel? ReadCandidateSettings(string staging)
    {
        var settings = Path.Combine(staging, "config", "settings.json");
        return File.Exists(settings) ? DeserializeSettings(File.ReadAllText(settings)) : null;
    }

    /// <summary>
    ///     导入/恢复提交前问一次宿主。安全设置已经不随归档走（它们住在加密的
    ///     <c>data/config/security/settings.json</c>，任何归档都够不到），所以这里不再比较候选配置，
    ///     而是把"导入"本身当作需要新鲜验证的操作：否则一份构造出来的备份就能在管理员不知情时
    ///     换掉这台机器的整套配置。
    /// </summary>
    private void AuthorizeImport()
    {
        if (preImportGuard.AuthorizeImport())
            return;

        throw new InvalidOperationException(LR.M_ImportSecurityDenied);
    }

    private static void ValidateSettingsCandidate(MainConfigModel candidate)
    {
        foreach (var name in new[]
                 {
                     candidate.DefaultDrawList?.Name ?? string.Empty,
                     candidate.RollCallSettings.DefaultClass,
                     candidate.QuickDrawSettings.DefaultList?.Name ?? string.Empty,
                     candidate.QuickDrawSettings.LegacyDefaultClass ?? string.Empty,
                     candidate.LotterySettings.DefaultPool
                 })
        {
            if (name == string.Empty || RosterSelection.IsNone(name))
                continue;
            if (!ProfileConfigBase.IsValidProfileName(name))
                throw new InvalidDataException(LR.M_InvalidProfileDefault);
        }

        if (candidate.General.Basic.MainWindowWidth <= 0 || candidate.General.Basic.MainWindowHeight <= 0 ||
            candidate.General.Basic.SettingsWindowWidth <= 0 || candidate.General.Basic.SettingsWindowHeight <= 0)
            throw new InvalidDataException(LR.M_ArchiveWindow);
    }

    private void ValidateArchiveEntries(ZipArchive archive, CancellationToken cancellationToken)
    {
        if (archive.Entries.Count > MaxEntries)
            throw new InvalidDataException(LR.M_ArchiveLimit);
        long total = 0;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = NormalizePath(entry.FullName);
            if (IsDescendantOfFixedFileRoot(path) || (string.IsNullOrEmpty(entry.Name) && IsFixedFileRoot(path)))
                throw new InvalidDataException(LR.M_ArchiveEntry);
            if (string.IsNullOrEmpty(entry.Name))
                continue;
            if (path.Length == 0 || entry.Length > MaxEntryBytes || !paths.Add(path) ||
                ((path.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) || IsFixedFileRoot(path)) &&
                 !path.Equals(OrchestrationDatabasePath, StringComparison.OrdinalIgnoreCase) && entry.Length > MaxTransferBytes))
                throw new InvalidDataException(LR.M_ArchiveEntry);
            total = checked(total + entry.Length);
            if (total > MaxTotalBytes || ExceedsCompressionRatio(entry))
                throw new InvalidDataException(LR.M_ArchiveSize);
        }
    }

    private static void ValidateManifest(ZipArchive archive, ArchiveManifest manifest, CancellationToken cancellationToken)
    {
        var listed = manifest.Files.ToDictionary(item => item.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries.Where(entry => !string.IsNullOrEmpty(entry.Name) && entry.FullName != "manifest.json"))
        {
            var path = NormalizePath(entry.FullName);
            if (!listed.TryGetValue(path, out var expected) || expected.Length != entry.Length)
                throw new InvalidDataException(LR.M_ArchiveMismatch);
            using var input = entry.Open();
            var hash = CopyAndHash(input, Stream.Null, cancellationToken, out var length, entry.Length);
            if (length != entry.Length) throw new InvalidDataException(path);
            if (!hash.Equals(expected.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(LR.M_ArchiveChecksum);
        }
        if (listed.Count != archive.Entries.Count(entry => !string.IsNullOrEmpty(entry.Name) && entry.FullName != "manifest.json"))
            throw new InvalidDataException(LR.M_ArchiveMissingEntry);
    }

    private static void ExtractEntry(ZipArchiveEntry entry, string destination, CancellationToken cancellationToken)
    {
        EnsureParents(destination);
        using var input = entry.Open();
        using var output = File.Create(destination);
        CopyAndHash(input, output, cancellationToken, out _, entry.Length);
    }

    private string CreateBackupPath(string kind)
    {
        var folder = kind switch { "auto" => "automatic", "manual" => "manual", _ => "recovery" };
        var directory = Path.Combine(_backupDirectory, folder);
        foreach (var path in new[] { _backupDirectory, directory })
            if (Path.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException(path);
        Directory.CreateDirectory(directory);
        var stem = $"SecRandom_{kind}_{DateTime.UtcNow:yyyyMMdd_HHmmss}";
        for (var index = 1; ; index++)
        {
            var suffix = index == 1 ? string.Empty : $"_{index}";
            var path = Path.Combine(directory, $"{stem}{suffix}.zip");
            if (!File.Exists(path)) return path;
        }
    }

    private static readonly Regex AutomaticName = new(@"^SecRandom_auto_[0-9]{8}_[0-9]{6}(?:_[0-9]+)?\.zip\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static IEnumerable<FileInfo> EnumerateBackups(string directory, bool automaticOnly = false)
    {
        if (!Directory.Exists(directory) || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) yield break;
        string[] folders = automaticOnly ? ["", "automatic"] : ["", "automatic", "manual", "recovery"];
        foreach (var folder in folders)
        {
            var info = new DirectoryInfo(Path.Combine(directory, folder));
            if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (var file in info.EnumerateFiles(automaticOnly ? "SecRandom_auto_*.zip" : "*.zip"))
                if (!file.Attributes.HasFlag(FileAttributes.ReparsePoint) && (!automaticOnly || AutomaticName.IsMatch(file.Name)))
                    yield return file;
        }
    }

    private void TrimBackups(string latest)
    {
        var settings = configHandler.Data.General.Backup;
        var maximum = settings.AutoBackupMaxCount;
        var capacity = settings.AutoBackupMaxMiB * 1048576L;
        if (maximum <= 0 && capacity <= 0) return;
        long size = 0;
        var count = 0;
        foreach (var file in EnumerateBackups(_backupDirectory, true)
                     .OrderByDescending(file => DataRootPaths.PathEquals(file.FullName, latest))
                     .ThenByDescending(file => file.LastWriteTimeUtc).ThenByDescending(file => file.Name))
        {
            size += file.Length;
            count++;
            if (count > 1 && ((maximum > 0 && count > maximum) || (capacity > 0 && size > capacity)))
                file.Delete();
        }
    }

    private static bool IsFixedFileRoot(string path)
    {
        return path.Equals("config/settings.json", StringComparison.OrdinalIgnoreCase)
               || path.Equals(DeviceUuidPath, StringComparison.OrdinalIgnoreCase)
               || path.Equals(OverviewPath, StringComparison.OrdinalIgnoreCase)
               || path.Equals(OrchestrationDatabasePath, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDescendantOfFixedFileRoot(string path)
    {
        return path.StartsWith("config/settings.json/", StringComparison.OrdinalIgnoreCase)
               || path.StartsWith(DeviceUuidPath + "/", StringComparison.OrdinalIgnoreCase)
               || path.StartsWith(OverviewPath + "/", StringComparison.OrdinalIgnoreCase)
               || path.StartsWith(OrchestrationDatabasePath + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsManagedPath(string path)
    {
        path = NormalizePath(path);
        if (IsDescendantOfFixedFileRoot(path))
            return false;
        if (path.StartsWith("config/security/", StringComparison.OrdinalIgnoreCase) || path.StartsWith("config/voice/", StringComparison.OrdinalIgnoreCase) || path.StartsWith("backup/", StringComparison.OrdinalIgnoreCase) || path.StartsWith(".import-staging/", StringComparison.OrdinalIgnoreCase) || path.StartsWith("crashes/", StringComparison.OrdinalIgnoreCase))
            return false;
        return AllDataRoots.Any(root => path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<string> GetRoots(IEnumerable<string> paths)
    {
        return paths.Select(NormalizePath).Where(IsManagedPath).Select(path =>
            {
                if (!path.StartsWith("config/", StringComparison.OrdinalIgnoreCase))
                    return path.Split('/')[0];
                if (path.Equals(OverviewPath, StringComparison.OrdinalIgnoreCase))
                    return OverviewPath;
                if (path.Equals(OrchestrationDatabasePath, StringComparison.OrdinalIgnoreCase))
                    return OrchestrationDatabasePath;
                // 编排列表是 config/ 下唯一按目录提交的段：折叠成 settings.json 会让整段顺序名单在导入时被丢掉。
                if (path.StartsWith(OrchestrationRoot, StringComparison.OrdinalIgnoreCase))
                    return OrchestrationRoot;
                return "config/settings.json";
            })
            .Where(IsManagedPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Contains(':') || path.Contains('\0'))
            throw new InvalidDataException(LR.M_ArchivePath);
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(IsUnsafePathComponent))
            throw new InvalidDataException(LR.M_ArchivePath);
        return string.Join('/', parts);
    }

    private static bool IsUnsafePathComponent(string part)
    {
        return part is "." or ".." || part.EndsWith(' ') || part.EndsWith('.') ||
               part.Any(character => char.IsControl(character) || "<>:\"|?*".Contains(character)) ||
               IsReservedDeviceName(part);
    }

    private static bool IsReservedDeviceName(string part)
    {
        var name = part.Split('.', 2)[0];
        return name.Equals("CON", StringComparison.OrdinalIgnoreCase)
               || name.Equals("PRN", StringComparison.OrdinalIgnoreCase)
               || name.Equals("AUX", StringComparison.OrdinalIgnoreCase)
               || name.Equals("NUL", StringComparison.OrdinalIgnoreCase)
               || (name.Length == 4 && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                                         || name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
                   && name[3] is >= '1' and <= '9');
    }

    private static void EnsureParents(string path)
    {
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
    }

    private static string CopyAndHash(Stream input, Stream output, CancellationToken cancellationToken, out long length,
        long maximumLength = long.MaxValue)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        length = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (length > maximumLength - read)
                throw new InvalidDataException($"Import or export content exceeds the {maximumLength / 1048576} MiB limit.");
            output.Write(buffer, 0, read);
            hash.AppendData(buffer, 0, read);
            length += read;
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void EnsureTransferFileSize(string path, string operation, long limit = MaxTransferBytes)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("File not found.", path);
        EnsureTransferSize(new FileInfo(path).Length, operation, limit);
    }

    private static void EnsureTransferSize(long length, string operation, long limit = MaxTransferBytes)
    {
        if (length < 0 || length > limit)
            throw new InvalidDataException($"{operation} exceeds the {limit / 1048576} MiB limit.");
    }

    private static T? ReadJsonEntry<T>(ZipArchiveEntry entry)
    {
        return JsonSerializer.Deserialize<T>(ReadEntryText(entry), ConfigServiceBase.JsonOptions);
    }

    private static string ReadEntryText(ZipArchiveEntry entry)
    {
        using var input = entry.Open();
        using var buffer = new MemoryStream();
        CopyAndHash(input, buffer, CancellationToken.None, out _, MaxTransferBytes);
        buffer.Position = 0;
        using var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static void TryDeleteDirectory(string path) { try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { } }
    private static void TryDeletePath(string path) { try { if (File.Exists(path)) File.Delete(path); else if (Directory.Exists(path)) Directory.Delete(path, true); } catch { } }
}
