using System.ComponentModel;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Platform;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using SecRandom.Core;
using SecRandom.Core.Services.Config;
using SecRandom.Shared.Updates;
using YamlDotNet.Serialization;
using SecRandom.Mobile;
using SecRandom.Services.Updates;
using LR = SecRandom.Langs.Mobile.Resources;

namespace SecRandom.Services.Mobile;

public sealed class MobileUpdateService(HttpClient httpClient, IMobileUpdateInstaller installer, MainConfigHandler configHandler) : INotifyPropertyChanged
{
    private const string Repository = "SECTL/SecRandom";
    private const string ManifestFileName = "SecRandom-update-manifest.json";
    private const string SignatureFileName = "SecRandom-update-manifest.sig";
    private const int MaxMetadataBytes = 256 * 1024;
    private const int MaxManifestBytes = 4 * 1024 * 1024;
    private const int MaxSignatureBytes = 64;
    private const int MaxArtifactBytes = 512 * 1024 * 1024;
    private readonly IDeserializer _yaml = new DeserializerBuilder().IgnoreUnmatchedProperties().Build();
    private readonly UpdateSourceResolver _sourceResolver = new(httpClient);
    private UpdateArtifact? _artifact;
    private string? _tag;
    private string _availableVersion = string.Empty;
    private string _status = string.Empty;
    private bool _isBusy;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string AvailableVersion
    {
        get => _availableVersion;
        private set => SetField(ref _availableVersion, value);
    }

    public string Status
    {
        get => _status;
        private set => SetField(ref _status, value);
    }

    public bool IsUpdateAvailable => _artifact is not null;
    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
    }

    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
            return;

        try
        {
            IsBusy = true;
            _artifact = null;
            _tag = null;
            AvailableVersion = string.Empty;
            OnPropertyChanged(nameof(IsUpdateAvailable));
            Status = LR.M_CheckingUpdates;
            var (tag, manifest) = await GetManifestAsync(cancellationToken);
            var artifact = manifest.Artifacts.SingleOrDefault(artifact =>
                string.Equals(artifact.Os, "android", StringComparison.OrdinalIgnoreCase)
                && string.Equals(artifact.Arch, RuntimeInformation.ProcessArchitecture.ToString(), StringComparison.OrdinalIgnoreCase)
                && string.Equals(artifact.Kind, "android-apk", StringComparison.OrdinalIgnoreCase));
            if (artifact is null || !UpdateVersionComparer.IsNewer(manifest.Version, GlobalConstants.Version))
            {
                _artifact = null;
                _tag = null;
                AvailableVersion = string.Empty;
                Status = LR.M_UpToDate;
                OnPropertyChanged(nameof(IsUpdateAvailable));
                return;
            }

            _artifact = artifact;
            _tag = tag;
            AvailableVersion = manifest.Version;
            Status = string.Format(CultureInfo.CurrentCulture, LR.M_UpdateAvailable, manifest.Version);
            OnPropertyChanged(nameof(IsUpdateAvailable));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Status = string.Format(CultureInfo.CurrentCulture, LR.M_CheckUpdatesFailed, exception.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task DownloadAndInstallAsync(CancellationToken cancellationToken = default)
    {
        if (_artifact is null || _tag is null || IsBusy)
            return;

        try
        {
            IsBusy = true;
            Status = LR.M_DownloadingUpdate;
            var bytes = await DownloadWithFallbackAsync(_tag, _artifact, cancellationToken);
            var path = await installer.StagePackageAsync(bytes, _artifact.AssetName, cancellationToken);
            Status = LR.M_OpeningInstaller;
            installer.OpenInstaller(path);
            Status = LR.M_InstallerOpened;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Status = string.Format(CultureInfo.CurrentCulture, LR.M_InstallUpdateFailed, exception.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<(string Tag, UpdateManifest Manifest)> GetManifestAsync(CancellationToken cancellationToken)
    {
        foreach (var source in await GetSourcesAsync(cancellationToken))
        {
            try
            {
                var tag = await GetReleaseTagAsync(source, cancellationToken);
                if (string.IsNullOrWhiteSpace(tag))
                    continue;

                var manifestBytes = await DownloadAsync(source, tag, ManifestFileName, MaxManifestBytes, cancellationToken);
                var signatureBytes = await DownloadAsync(source, tag, SignatureFileName, MaxSignatureBytes, cancellationToken);
                VerifyManifest(manifestBytes, signatureBytes, tag);
                var manifest = JsonSerializer.Deserialize(manifestBytes, MobileUpdateJsonContext.Default.UpdateManifest)
                                ?? throw new InvalidDataException(LR.M_ManifestInvalid);
                return (tag, manifest);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Try the next source in the resolver's order.
            }
        }

        throw new InvalidOperationException(LR.M_ManifestUnavailable);
    }

    private async Task<byte[]> DownloadWithFallbackAsync(string tag, UpdateArtifact artifact, CancellationToken cancellationToken)
    {
        foreach (var source in await GetSourcesAsync(cancellationToken))
        {
            try
            {
                var bytes = await DownloadAsync(source, tag, artifact.AssetName, MaxArtifactBytes, cancellationToken);
                VerifyArtifact(bytes, artifact);
                return bytes;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
            }
        }

        throw new InvalidOperationException(LR.M_PackageUnavailable);
    }

    // 手机端通道仍固定 release（stable）；更新源跟随同一份设置，自动模式按探测结果排序。
    private async Task<IReadOnlyList<UpdateSource>> GetSourcesAsync(CancellationToken cancellationToken) =>
        await _sourceResolver.ResolveAsync(
            configHandler.Data.UpdateSettings.UpdateSource, forceProbe: false, cancellationToken);

    private async Task<string?> GetReleaseTagAsync(UpdateSource source, CancellationToken cancellationToken)
    {
        if (source == UpdateSource.Sectl)
        {
            var release = await new SECTL.Sdk.SoftwareClient(httpClient).GetLatestAsync(
                SectlSoftwareApi.ProjectSlug, SectlSoftwareApi.ToApiChannel(UpdateChannel.Release), cancellationToken);
            return release.Tag;
        }

        var metadata = Encoding.UTF8.GetString(await BoundedContentReader.GetAsync(httpClient, GetMetadataUri(source), MaxMetadataBytes, cancellationToken));
        var document = _yaml.Deserialize<MetadataDocument>(metadata) ?? throw new InvalidDataException(LR.M_EmptyMetadata);
        var tag = document.Channels?.GetValueOrDefault("release")?.Tag;
        return string.IsNullOrWhiteSpace(tag) ? throw new InvalidDataException(LR.M_MissingReleaseChannel) : tag;
    }

    private static Uri GetMetadataUri(UpdateSource source) => source == UpdateSource.GitHub
        ? UpdateSourceResolver.GitHubRawMetadataUri
        : UpdateSourceResolver.MirroredMetadataUri();

    private Task<byte[]> DownloadAsync(UpdateSource source, string tag, string assetName, int maxBytes, CancellationToken cancellationToken)
    {
        if (source == UpdateSource.Sectl)
            return new SECTL.Sdk.SoftwareClient(httpClient).GetUpdateFileAsync(
                SectlSoftwareApi.ProjectSlug, tag, assetName, maxBytes, cancellationToken,
                maxBytes == MaxArtifactBytes ? TimeSpan.FromMinutes(30) : null);

        var direct = $"https://github.com/{Repository}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(assetName)}";
        var uri = source == UpdateSource.GitHub ? new Uri(direct) : new Uri($"{UpdateSourceResolver.GitHubMirrorPrefix}{direct}");
        return BoundedContentReader.GetAsync(httpClient, uri, maxBytes, cancellationToken,
            maxBytes == MaxArtifactBytes ? TimeSpan.FromMinutes(30) : null);
    }

    private static void VerifyArtifact(byte[] bytes, UpdateArtifact artifact)
    {
        if (bytes.LongLength != artifact.ByteLength)
            throw new CryptographicException(LR.M_PackageLengthInvalid);
        if (!string.Equals(Convert.ToHexString(SHA512.HashData(bytes)), artifact.Sha512, StringComparison.OrdinalIgnoreCase))
            throw new CryptographicException(LR.M_PackageHashInvalid);
    }

    private static void VerifyManifest(byte[] manifest, byte[] signature, string tag)
    {
        var signer = new Ed25519Signer();
        signer.Init(false, new Ed25519PublicKeyParameters(ReadPublicKey(), 0));
        signer.BlockUpdate(manifest, 0, manifest.Length);
        if (!signer.VerifySignature(signature))
            throw new CryptographicException(LR.M_ManifestSignatureInvalid);

        var parsed = JsonSerializer.Deserialize(manifest, MobileUpdateJsonContext.Default.UpdateManifest)
                      ?? throw new InvalidDataException(LR.M_ManifestInvalid);
        if (parsed.SchemaVersion != 1 || parsed.Product != "SecRandom" || parsed.Tag != tag)
            throw new InvalidDataException(LR.M_ManifestTagMismatch);
    }

    private static byte[] ReadPublicKey()
    {
        using var stream = AssetLoader.Open(new Uri("avares://SecRandom/Assets/Updates/release-public-key.txt"));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Convert.FromBase64String(reader.ReadToEnd().Trim());
    }

    // The installed version comes from the shared resolver: the GitInfo attributes live on the Android/iOS head
    // assemblies, and Android has no entry assembly for a local lookup.
    private void SetField<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private void OnPropertyChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private sealed class MetadataDocument
    {
        [YamlMember(Alias = "channels")]
        public Dictionary<string, MetadataChannel>? Channels { get; init; }
    }

    private sealed class MetadataChannel
    {
        [YamlMember(Alias = "tag")]
        public string Tag { get; init; } = string.Empty;
    }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(UpdateManifest))]
internal partial class MobileUpdateJsonContext : JsonSerializerContext;
