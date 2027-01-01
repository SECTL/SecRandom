using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform;
using Microsoft.Extensions.Logging;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using SecRandom.Core;
using SecRandom.Core.Services.Config;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;
using SecRandom.Shared.Updates;
using YamlDotNet.Serialization;
using UpdateResources = SecRandom.Langs.SettingsPages.Update.Resources;

namespace SecRandom.Services.Updates;

public sealed class UpdateCenterService(
    MainConfigHandler configHandler,
    ILogger<UpdateCenterService> logger,
    HttpClient httpClient)
    : INotifyPropertyChanged
{
    private const string Product = "SecRandom";
    private const string Repository = "SECTL/SecRandom";
    private const string ManifestFileName = "SecRandom-update-manifest.json";
    private const string SignatureFileName = "SecRandom-update-manifest.sig";
    private const int MaxMetadataBytes = 256 * 1024;
    private const int MaxManifestBytes = 4 * 1024 * 1024;
    private const int MaxSignatureBytes = 64;
    private const int MaxArtifactBytes = 512 * 1024 * 1024;
    private readonly HttpClient _httpClient = httpClient;
    private readonly IDeserializer _yamlDeserializer = new DeserializerBuilder()
        .IgnoreUnmatchedProperties()
        .Build();
    private CancellationTokenSource? _operationCancellation;
    private UpdateOperationPhase _phase;
    private string _statusMessage = Text("M_StatusNotChecked");
    private UpdateManifest? _manifest;
    private UpdateArtifact? _selectedArtifact;
    private readonly Lazy<UpdateReleaseNotes> _installedNotes = new(() => UpdateReleaseNotes.ForVersion(GlobalConstants.Version));
    private UpdateReleaseNotes? _checkedNotes;
    private UpdateSource _activeSource;
    private string? _downloadedPackagePath;
    private UpdateArtifact? _downloadedArtifact;
    private readonly UpdateSourceResolver _sourceResolver = new(httpClient);
    private IReadOnlyList<UpdateSource> _sources = UpdateSourceResolver.DefaultOrder;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<UpdateArtifact> AvailableArtifacts { get; } = [];
    public UpdateOperationPhase Phase
    {
        get => _phase;
        private set
        {
            if (SetField(ref _phase, value))
                OnPropertyChanged(nameof(CanCheck));
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetField(ref _statusMessage, value))
                OnPropertyChanged(nameof(Status));
        }
    }

    public string Status => StatusMessage;

    public string CurrentVersion => GlobalConstants.Version;
    public string AvailableVersion => _manifest?.Version ?? string.Empty;
    public string NotesUrl => _manifest?.NotesUrl ?? string.Empty;

    // 已是最新版时不会保留待安装清单，日志需要独立记录版本号。
    private UpdateReleaseNotes DisplayedNotes => _checkedNotes ?? _installedNotes.Value;
    public string ReleaseNotesVersion => DisplayedNotes.Version;
    public string? ReleaseNotes => DisplayedNotes.Markdown;
    public bool HasReleaseNotes => ReleaseNotes is not null;

    private void SetReleaseNotes(UpdateReleaseNotes? notes)
    {
        if (_checkedNotes == notes)
            return;

        _checkedNotes = notes;
        OnPropertyChanged(nameof(ReleaseNotesVersion));
        OnPropertyChanged(nameof(ReleaseNotes));
        OnPropertyChanged(nameof(HasReleaseNotes));
    }

    public UpdateArtifact? SelectedArtifact
    {
        get => _selectedArtifact;
        set
        {
            if (SetField(ref _selectedArtifact, value))
            {
                _downloadedPackagePath = null;
                _downloadedArtifact = null;
                OnStateChanged();
            }
        }
    }

    public bool IsBusy => Phase is UpdateOperationPhase.Checking or UpdateOperationPhase.Downloading or UpdateOperationPhase.Verifying or UpdateOperationPhase.Installing;
    public bool CanCheck => !IsBusy;
    public bool CanDownloadAndInstall => Phase == UpdateOperationPhase.UpdateAvailable && SelectedArtifact is not null;
    public bool CanApplyUpdate => Phase == UpdateOperationPhase.ReadyToInstall && SelectedArtifact is not null;
    public bool HasAvailableArtifacts => AvailableArtifacts.Count > 0;
    public string PrimaryActionText => CanDownloadAndInstall ? Text("C_DownloadAndInstall") : Text("C_CheckUpdates");

    internal void ResetCheckResult()
    {
        if (IsBusy)
            return;

        _manifest = null;
        SelectedArtifact = null;
        AvailableArtifacts.Clear();
        SetReleaseNotes(null);
        OnPropertyChanged(nameof(AvailableVersion));
        OnPropertyChanged(nameof(NotesUrl));
        Phase = UpdateOperationPhase.Idle;
        StatusMessage = Text("M_StatusNotChecked");
        OnStateChanged();
    }

    public async Task CheckAsync(bool force = false)
    {
        if (IsBusy)
            return;

        CancelCurrentOperation();
        ResetCheckResult();
        _operationCancellation = new CancellationTokenSource();
        var cancellationToken = _operationCancellation.Token;
        try
        {
            Phase = UpdateOperationPhase.Checking;
            StatusMessage = Text("M_StatusChecking");
            RecordCheckAttempt();
            var channel = GetChannel();
            _sources = await _sourceResolver.ResolveAsync(
                configHandler.Data.UpdateSettings.UpdateSource, force, cancellationToken);
            var (source, manifest) = await GetManifestAsync(channel, cancellationToken);
            _activeSource = source;
            var offerUpdate = force || UpdateVersionComparer.IsNewer(manifest.Version, CurrentVersion);
            SetReleaseNotes(UpdateReleaseNotes.FromManifest(manifest, CurrentVersion, offerUpdate));
            if (!offerUpdate)
            {
                Phase = UpdateOperationPhase.UpToDate;
                StatusMessage = Text("M_StatusUpToDate");
                return;
            }

            var artifacts = manifest.Artifacts.Where(IsCompatibleArtifact).ToArray();
            if (artifacts.Length == 0)
                throw new InvalidOperationException(Text("M_NoCompatibleArtifact"));

            _manifest = manifest;
            AvailableArtifacts.Clear();
            foreach (var artifact in artifacts)
                AvailableArtifacts.Add(artifact);
            SelectedArtifact = ReadCurrentPackageMarker() is null ? null : SelectDefaultArtifact(artifacts);
            OnPropertyChanged(nameof(AvailableVersion));
            OnPropertyChanged(nameof(NotesUrl));
            Phase = UpdateOperationPhase.UpdateAvailable;
            StatusMessage = SelectedArtifact is null
                ? string.Format(CultureInfo.CurrentUICulture, Text("M_StatusUpdateAvailableSelect"), manifest.Version)
                : string.Format(CultureInfo.CurrentUICulture, Text("M_StatusUpdateAvailable"), manifest.Version);
        }
        catch (OperationCanceledException)
        {
            Phase = UpdateOperationPhase.Cancelled;
            StatusMessage = Text("M_StatusCancelled");
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "检查应用更新失败。");
            Phase = UpdateOperationPhase.CheckFailed;
            StatusMessage = exception.Message;
        }
        finally
        {
            OnStateChanged();
        }
    }

    public async Task DownloadAndInstallAsync()
    {
        await DownloadAsync(installAfterDownload: false);
        await ApplyDownloadedUpdateAsync();
    }

    public async Task DownloadAsync(bool installAfterDownload)
    {
        if (_manifest is null || SelectedArtifact is null || IsBusy)
            return;

        var artifact = SelectedArtifact;
        var manifest = _manifest;
        CancelCurrentOperation();
        _operationCancellation = new CancellationTokenSource();
        var cancellationToken = _operationCancellation.Token;
        try
        {
            Phase = UpdateOperationPhase.Downloading;
            StatusMessage = string.Format(CultureInfo.CurrentUICulture, Text("M_StatusDownloading"), artifact.AssetName);
            var package = await DownloadAssetWithFallbackAsync(manifest.Tag, artifact, cancellationToken);
            Phase = UpdateOperationPhase.Verifying;
            StatusMessage = Text("M_StatusVerifying");

            var updateDirectory = Utils.GetDirectoryPath("updates", "downloads");
            var extension = Path.GetExtension(artifact.AssetName);
            var packagePath = Path.Combine(updateDirectory, artifact.Sha512.ToLowerInvariant() + extension);
            await File.WriteAllBytesAsync(packagePath + ".partial", package, cancellationToken);
            File.Move(packagePath + ".partial", packagePath, true);
            if (SelectedArtifact != artifact || _manifest != manifest)
            {
                Phase = UpdateOperationPhase.UpdateAvailable;
                StatusMessage = string.Format(CultureInfo.CurrentUICulture, Text("M_StatusUpdateAvailable"), manifest.Version);
                return;
            }
            _downloadedPackagePath = packagePath;
            _downloadedArtifact = artifact;

            Phase = UpdateOperationPhase.ReadyToInstall;
            StatusMessage = Text("M_StatusReadyToInstall");
        }
        catch (OperationCanceledException)
        {
            Phase = UpdateOperationPhase.Cancelled;
            StatusMessage = Text("M_StatusCancelled");
        }
        catch (CryptographicException exception)
        {
            logger.LogWarning(exception, "更新包完整性校验失败。");
            Phase = UpdateOperationPhase.VerificationFailed;
            StatusMessage = exception.Message;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "应用更新失败。");
            Phase = UpdateOperationPhase.InstallFailed;
            StatusMessage = exception.Message;
        }
        finally
        {
            OnStateChanged();
        }

        if (installAfterDownload && Phase == UpdateOperationPhase.ReadyToInstall)
            await ApplyDownloadedUpdateAsync();
    }

    public async Task ApplyDownloadedUpdateAsync()
    {
        if (Phase != UpdateOperationPhase.ReadyToInstall || _downloadedPackagePath is null
            || SelectedArtifact is null || _downloadedArtifact != SelectedArtifact || IsBusy)
            return;

        try
        {
            Phase = UpdateOperationPhase.Installing;
            StatusMessage = Text("M_StatusPreparing");
            using (var stream = File.OpenRead(_downloadedPackagePath))
            {
                if (stream.Length != SelectedArtifact.ByteLength
                    || !string.Equals(Convert.ToHexString(SHA512.HashData(stream)), SelectedArtifact.Sha512, StringComparison.OrdinalIgnoreCase))
                    throw new CryptographicException(Text("M_ArtifactHashMismatch"));
            }
            if (ParsePackageKind(SelectedArtifact.Kind) == UpdatePackageKind.PortableZip)
                await DeployPortableAsync(_downloadedPackagePath, SelectedArtifact, CancellationToken.None);
            else
                StartSystemInstaller(_downloadedPackagePath, ParsePackageKind(SelectedArtifact.Kind));

            Phase = UpdateOperationPhase.Restarting;
            StatusMessage = Text("M_StatusRestarting");
            if (ParsePackageKind(SelectedArtifact.Kind) == UpdatePackageKind.PortableZip)
                await App.Current.RestartThroughLauncherAsync();
            else
                App.Current.Stop();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "应用更新失败。");
            Phase = UpdateOperationPhase.InstallFailed;
            StatusMessage = exception.Message;
        }
        finally
        {
            OnStateChanged();
        }
    }

    public void CancelCurrentOperation() => _operationCancellation?.Cancel();

    private void RecordCheckAttempt()
    {
        configHandler.Data.UpdateSettings.LastCheckTime = DateTime.Now;
        configHandler.Save();
    }

    private async Task<string?> GetChannelTagAsync(UpdateSource source, UpdateChannel channel, CancellationToken cancellationToken)
    {
        if (source == UpdateSource.Sectl)
        {
            var release = await new SECTL.Sdk.SoftwareClient(_httpClient).GetLatestAsync(
                SectlSoftwareApi.ProjectSlug, SectlSoftwareApi.ToApiChannel(channel), cancellationToken);
            return release.Tag;
        }

        var metadataUri = source == UpdateSource.GitHub
            ? UpdateSourceResolver.GitHubRawMetadataUri
            : UpdateSourceResolver.MirroredMetadataUri();
        var metadataBytes = await BoundedContentReader.GetAsync(_httpClient, metadataUri, MaxMetadataBytes, cancellationToken);
        var yaml = Encoding.UTF8.GetString(metadataBytes);
        var metadata = _yamlDeserializer.Deserialize<MetadataDocument>(yaml) ?? throw new InvalidDataException(Text("M_MetadataEmpty"));
        if (metadata.SchemaVersion != 2 || !string.Equals(metadata.Product, Product, StringComparison.Ordinal) || metadata.Channels is null)
            throw new InvalidDataException(Text("M_MetadataInvalid"));
        var name = channel.ToString().ToLowerInvariant();
        return metadata.Channels.TryGetValue(name, out var entry) && !string.IsNullOrWhiteSpace(entry.Tag)
            ? entry.Tag
            : throw new InvalidDataException(string.Format(CultureInfo.CurrentUICulture, Text("M_MetadataChannelMissing"), name));
    }

    private async Task<byte[]> DownloadAssetAsync(UpdateSource source, string tag, string assetName, int maxBytes, CancellationToken cancellationToken)
    {
        if (source == UpdateSource.Sectl)
            return await new SECTL.Sdk.SoftwareClient(_httpClient).GetUpdateFileAsync(
                SectlSoftwareApi.ProjectSlug, tag, assetName, maxBytes, cancellationToken,
                maxBytes == MaxArtifactBytes ? TimeSpan.FromMinutes(30) : null);

        Uri uri = source switch
        {
            UpdateSource.GitHub => new Uri($"https://github.com/{Repository}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(assetName)}"),
            UpdateSource.GitHubMirror => new Uri($"{UpdateSourceResolver.GitHubMirrorPrefix}https://github.com/{Repository}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(assetName)}"),
            _ => throw new ArgumentOutOfRangeException(nameof(source))
        };
        return await BoundedContentReader.GetAsync(_httpClient, uri, maxBytes, cancellationToken,
            maxBytes == MaxArtifactBytes ? TimeSpan.FromMinutes(30) : null);
    }

    private UpdateManifest VerifyAndDeserializeManifest(byte[] manifestBytes, byte[] signatureBytes, string expectedTag, UpdateChannel expectedChannel)
    {
        var publicKey = ReadEmbeddedPublicKey();
        var signer = new Ed25519Signer();
        signer.Init(false, new Ed25519PublicKeyParameters(publicKey, 0));
        signer.BlockUpdate(manifestBytes, 0, manifestBytes.Length);
        if (!signer.VerifySignature(signatureBytes))
            throw new CryptographicException(Text("M_ManifestSignatureInvalid"));

        var manifest = JsonSerializer.Deserialize<UpdateManifest>(manifestBytes, JsonOptions)
                       ?? throw new InvalidDataException(Text("M_ManifestInvalid"));
        if (manifest.SchemaVersion != 1 || !string.Equals(manifest.Product, Product, StringComparison.Ordinal)
            || !string.Equals(manifest.Tag, expectedTag, StringComparison.Ordinal)
            || !string.Equals(manifest.Channel, expectedChannel.ToString().ToLowerInvariant(), StringComparison.Ordinal))
            throw new InvalidDataException(Text("M_ManifestMismatch"));
        return manifest;
    }

    private static byte[] ReadEmbeddedPublicKey()
    {
        using var stream = AssetLoader.Open(new Uri("avares://SecRandom/Assets/Updates/release-public-key.txt"));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var key = Convert.FromBase64String(reader.ReadToEnd().Trim());
        if (key.Length != Ed25519PublicKeyParameters.KeySize || key.All(static value => value == 0))
            throw new CryptographicException(Text("M_PublicKeyInvalid"));
        return key;
    }

    private bool IsCompatibleArtifact(UpdateArtifact artifact)
    {
        var os = GetCurrentOs();
        if (os is null || !string.Equals(artifact.Os, os, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(artifact.Arch, GetCurrentArchitecture(), StringComparison.OrdinalIgnoreCase))
            return false;

        if (string.Equals(artifact.RuntimeKind, "framework-dependent", StringComparison.OrdinalIgnoreCase)
            && !HasRequiredDesktopRuntime())
            return false;

        var currentMarker = ReadCurrentPackageMarker();
        return currentMarker is null || string.Equals(artifact.Kind, currentMarker.PackageKind, StringComparison.OrdinalIgnoreCase);
    }

    private UpdateArtifact? SelectDefaultArtifact(IEnumerable<UpdateArtifact> artifacts)
    {
        var marker = ReadCurrentPackageMarker();
        if (marker is not null)
        {
            var exact = artifacts.FirstOrDefault(artifact => string.Equals(artifact.Kind, marker.PackageKind, StringComparison.OrdinalIgnoreCase)
                                                              && string.Equals(artifact.RuntimeKind, marker.RuntimeKind, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
                return exact;
        }

        return artifacts.FirstOrDefault(artifact => string.Equals(artifact.RuntimeKind, "self-contained", StringComparison.OrdinalIgnoreCase))
               ?? artifacts.FirstOrDefault();
    }

    private static UpdatePackageMarker? ReadCurrentPackageMarker()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "SecRandom.package.json");
        if (!File.Exists(path))
            return null;
        try
        {
            var marker = JsonSerializer.Deserialize<UpdatePackageMarker>(File.ReadAllText(path), JsonOptions);
            return marker is { SchemaVersion: 1, Product: Product } ? marker : null;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task DeployPortableAsync(string packagePath, UpdateArtifact artifact, CancellationToken cancellationToken)
    {
        if (!Utils.TryGetPortableLauncherPath(out _))
            throw new InvalidOperationException(Text("M_PortableLauncherMissing"));

        // A data root that lives inside the running version directory would be replaced or orphaned by the
        // deployment below, so refuse to update until the user moves it somewhere stable.
        if (DataRootPaths.IsSameOrNested(AppContext.BaseDirectory, Utils.DataRoot))
            throw new InvalidOperationException(Text("M_DataRootInsidePayload"));

        if (_manifest is null)
            throw new InvalidDataException(Text("M_ManifestInvalid"));
        await DeployPortablePackageAsync(packagePath, Utils.PackageRoot, _manifest.Tag, GetCurrentRid(), artifact, cancellationToken);
    }

    internal static async Task DeployPortablePackageAsync(string packagePath, string packageRoot, string tag, string? rid,
        UpdateArtifact artifact, CancellationToken cancellationToken)
    {
        var stagingRoot = Path.Combine(packageRoot, ".update-staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingRoot);
        try
        {
            ExtractPortableZip(packagePath, stagingRoot);
            var appDirectory = Directory.EnumerateDirectories(stagingRoot, "app-*").SingleOrDefault();
            if (appDirectory is null)
                throw new InvalidDataException(Text("M_ZipAppDirectoryMissing"));

            var marker = JsonSerializer.Deserialize<UpdatePackageMarker>(File.ReadAllText(Path.Combine(appDirectory, "SecRandom.package.json")), JsonOptions)
                         ?? throw new InvalidDataException(Text("M_ZipMarkerMissing"));
            if (marker.SchemaVersion != 1 || !string.Equals(marker.Product, Product, StringComparison.Ordinal)
                || !string.Equals(marker.Rid, rid, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(marker.PackageKind, "portable-zip", StringComparison.Ordinal)
                || !string.Equals(marker.RuntimeKind, artifact.RuntimeKind, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Text("M_ZipMismatch"));

            var launcherName = Utils.LauncherFileName;
            var stagedLauncher = Path.Combine(stagingRoot, launcherName);
            if (!File.Exists(stagedLauncher))
                throw new InvalidDataException(Text("M_ZipLauncherMissing"));
            var desktopName = OperatingSystem.IsWindows() ? "SecRandom.Desktop.exe" : "SecRandom.Desktop";
            if (!File.Exists(Path.Combine(appDirectory, desktopName))
                || !string.Equals(Path.GetFileName(appDirectory), $"app-{tag}-0", StringComparison.Ordinal))
                throw new InvalidDataException(Text("M_ZipMismatch"));

            await File.WriteAllTextAsync(Path.Combine(appDirectory, ".partial"), string.Empty, cancellationToken);
            var baseName = $"app-{tag}-";
            var build = 0;
            string targetDirectory;
            do
            {
                targetDirectory = Path.Combine(packageRoot, baseName + build++);
            } while (Directory.Exists(targetDirectory));
            Directory.Move(appDirectory, targetDirectory);

            var targetLauncher = Path.Combine(packageRoot, launcherName);
            File.Move(stagedLauncher, targetLauncher, true);
            File.Delete(Path.Combine(targetDirectory, ".partial"));
        }
        finally
        {
            try { Directory.Delete(stagingRoot, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void VerifyArtifact(byte[] bytes, UpdateArtifact artifact)
    {
        if (bytes.LongLength != artifact.ByteLength)
            throw new CryptographicException(Text("M_ArtifactLengthMismatch"));
        var hash = Convert.ToHexString(SHA512.HashData(bytes));
        if (!string.Equals(hash, artifact.Sha512, StringComparison.OrdinalIgnoreCase))
            throw new CryptographicException(Text("M_ArtifactHashMismatch"));
    }

    private static void ExtractPortableZip(string packagePath, string stagingRoot)
    {
        const int maxEntries = 20_000;
        const long maxTotalBytes = 4L * 1024 * 1024 * 1024;
        using var archive = ZipFile.OpenRead(packagePath);
        if (archive.Entries.Count > maxEntries)
            throw new InvalidDataException(Text("M_ZipEntryLimit"));

        long totalBytes = 0;
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Name))
                continue;
            if (Path.IsPathRooted(entry.FullName) || entry.FullName.Contains("..", StringComparison.Ordinal))
                throw new InvalidDataException(Text("M_ZipInvalidPath"));
            totalBytes = checked(totalBytes + entry.Length);
            if (totalBytes > maxTotalBytes)
                throw new InvalidDataException(Text("M_ZipSizeLimit"));

            var targetPath = Path.GetFullPath(Path.Combine(stagingRoot, entry.FullName));
            if (!targetPath.StartsWith(Path.GetFullPath(stagingRoot) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal))
                throw new InvalidDataException(Text("M_ZipOutsidePath"));
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            entry.ExtractToFile(targetPath, overwrite: false);
            if (!OperatingSystem.IsWindows())
            {
                var mode = (UnixFileMode)((entry.ExternalAttributes >> 16) & 0x1FF);
                if (mode != 0)
                    File.SetUnixFileMode(targetPath, mode);
            }
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static void StartSystemInstaller(string packagePath, UpdatePackageKind packageKind)
    {
        ProcessStartInfo startInfo = packageKind switch
        {
            UpdatePackageKind.WindowsExe => new ProcessStartInfo(packagePath)
            {
                UseShellExecute = true,
                Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS"
            },
            UpdatePackageKind.LinuxDeb => new ProcessStartInfo("pkexec")
            {
                UseShellExecute = false,
                ArgumentList = { "apt", "install", "-y", packagePath }
            },
            UpdatePackageKind.MacosPkg => new ProcessStartInfo("open")
            {
                UseShellExecute = false,
                ArgumentList = { packagePath }
            },
            UpdatePackageKind.MacosApp => new ProcessStartInfo("open")
            {
                UseShellExecute = false,
                ArgumentList = { packagePath }
            },
            _ => throw new InvalidOperationException(Text("M_InstallerUnsupported"))
        };
        if (Process.Start(startInfo) is null)
            throw new InvalidOperationException(Text("M_InstallerStartFailed"));
    }

    private UpdateChannel GetChannel() => configHandler.Data.UpdateSettings.UpdateChannel;

    private async Task<(UpdateSource Source, UpdateManifest Manifest)> GetManifestAsync(
        UpdateChannel channel, CancellationToken cancellationToken)
    {
        Exception? lastException = null;
        foreach (var source in _sources)
        {
            try
            {
                var tag = await GetChannelTagAsync(source, channel, cancellationToken);
                if (tag is null)
                {
                    logger.LogInformation("更新源 {Source} 在该通道暂无版本。", source);
                    continue;
                }

                var manifestBytes = await DownloadAssetAsync(source, tag, ManifestFileName, MaxManifestBytes, cancellationToken);
                var signatureBytes = await DownloadAssetAsync(source, tag, SignatureFileName, MaxSignatureBytes, cancellationToken);
                return (source, VerifyAndDeserializeManifest(manifestBytes, signatureBytes, tag, channel));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                lastException = exception;
                logger.LogInformation(exception, "更新源 {Source} 不可用，尝试下一个来源。", source);
            }
        }

        if (lastException is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound })
            throw new InvalidOperationException(Text("M_ReleaseManifestMissing"), lastException);

        if (lastException is HttpRequestException or OperationCanceledException)
            throw new InvalidOperationException(Text("M_UpdateSourceUnavailable"), lastException);

        throw lastException ?? new InvalidOperationException(Text("M_NoUpdateSourceAvailable"));
    }

    internal async Task<byte[]> DownloadAssetWithFallbackAsync(string tag, UpdateArtifact artifact, CancellationToken cancellationToken)
    {
        Exception? lastException = null;
        foreach (var source in _sources.OrderBy(source => source == _activeSource ? 0 : 1))
        {
            try
            {
                var bytes = await DownloadAssetAsync(source, tag, artifact.AssetName, MaxArtifactBytes, cancellationToken);
                VerifyArtifact(bytes, artifact);
                return bytes;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                lastException = exception;
                logger.LogInformation(exception, "更新包来源 {Source} 不可用，尝试下一个来源。", source);
            }
        }

        if (lastException is OperationCanceledException)
            throw new InvalidOperationException(Text("M_UpdateSourceUnavailable"), lastException);
        throw lastException ?? new InvalidOperationException(Text("M_NoUpdateSourceAvailable"));
    }

    private static UpdatePackageKind ParsePackageKind(string value) => value.ToLowerInvariant() switch
    {
        "portable-zip" => UpdatePackageKind.PortableZip,
        "windows-exe" => UpdatePackageKind.WindowsExe,
        "linux-deb" => UpdatePackageKind.LinuxDeb,
        "macos-pkg" => UpdatePackageKind.MacosPkg,
        "macos-app" => UpdatePackageKind.MacosApp,
        _ => throw new InvalidDataException(Text("M_UnknownPackageKind"))
    };

    private static string? GetCurrentOs() => OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "macos" : null;
    private static string GetCurrentArchitecture() => RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
    private static string? GetCurrentRid() => OperatingSystem.IsWindows() ? $"win-{GetCurrentArchitecture()}" : OperatingSystem.IsLinux() ? $"linux-{GetCurrentArchitecture()}" : OperatingSystem.IsMacOS() ? $"osx-{GetCurrentArchitecture()}" : null;

    private static bool HasRequiredDesktopRuntime()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("dotnet", "--list-runtimes")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (process is null)
                return false;

            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(3000))
            {
                process.Kill(entireProcessTree: true);
                return false;
            }
            if (process.ExitCode != 0)
                return false;
            _ = errorTask.GetAwaiter().GetResult();
            return ContainsRequiredRuntime(outputTask.GetAwaiter().GetResult());
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static bool ContainsRequiredRuntime(string output) => output.Split('\n')
        .Any(line => line.StartsWith("Microsoft.NETCore.App 10.", StringComparison.Ordinal));

    private static string Text(string key) => UpdateResources.ResourceManager.GetString(key, CultureInfo.CurrentUICulture) ?? key;

    private void OnStateChanged()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(PrimaryActionText));
        OnPropertyChanged(nameof(CanCheck));
        OnPropertyChanged(nameof(CanDownloadAndInstall));
        OnPropertyChanged(nameof(CanApplyUpdate));
        OnPropertyChanged(nameof(HasAvailableArtifacts));
    }

    private void OnPropertyChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    private bool SetField<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(propertyName!);
        return true;
    }

    private sealed class MetadataDocument
    {
        [YamlDotNet.Serialization.YamlMember(Alias = "schema_version")]
        public int SchemaVersion { get; init; }

        [YamlDotNet.Serialization.YamlMember(Alias = "product")]
        public string Product { get; init; } = string.Empty;

        [YamlDotNet.Serialization.YamlMember(Alias = "channels")]
        public Dictionary<string, MetadataChannel>? Channels { get; init; }
    }

    private sealed class MetadataChannel
    {
        [YamlDotNet.Serialization.YamlMember(Alias = "tag")]
        public string Tag { get; init; } = string.Empty;
    }
}
