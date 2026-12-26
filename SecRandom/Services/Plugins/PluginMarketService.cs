using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Platform;
using Microsoft.Extensions.Logging;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using SecRandom.Core;
using SecRandom.PluginSdk;
using SecRandom.Services.Configuration;
using SecRandom.Services.Updates;
using SecRandom.Shared.Models.Plugins;
using SR = SecRandom.Langs.SettingsPages.Plugins.Overview.Resources;

namespace SecRandom.Services.Plugins;

/// <summary>
///     Result of resolving a market install together with its dependency closure.
/// </summary>
public sealed record PluginMarketInstallPlan(
    IReadOnlyList<PluginCatalogEntry> Entries,
    bool HasDependencies)
{
    public PluginCatalogEntry Target => Entries[^1];
}

/// <summary>
///     Client for the signed SecRandom plugin market. The index is Ed25519-signed as a whole (including
///     each entry's SHA-256), downloaded from the official site, then every package is
///     SHA-256-verified before it is staged. Dependencies are resolved in topological order.
/// </summary>
public sealed class PluginMarketService(
    ILogger<PluginMarketService> logger,
    HttpClient httpClient,
    IPluginManager pluginManager)
{
    private const string Origin = MarketCatalog.Root + "plugins/";
    private const string IndexFileName = "index.json";
    private const string SignatureFileName = "index.json.sig";
    private const int MaxIndexBytes = 4 * 1024 * 1024;
    private const int MaxSignatureBytes = 64;
    private const int MaxPackageBytes = 64 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public IReadOnlyList<PluginCatalogEntry> Entries { get; private set; } = [];

    public bool IsBusy { get; private set; }

    /// <summary>
    ///     Refreshes the market index. Fetches the site catalog, verifies the Ed25519
    ///     signature over the raw index bytes, then replaces <see cref="Entries"/>.
    /// </summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        try
        {
            var (indexBytes, signatureBytes) = await DownloadIndexAsync(cancellationToken).ConfigureAwait(false);
            VerifyIndexSignature(indexBytes, signatureBytes);

            var document = JsonSerializer.Deserialize<PluginIndexDocument>(indexBytes, JsonOptions)
                           ?? throw new InvalidDataException(SR.M_IndexInvalid);
            if (document.SchemaVersion != 1
                || !string.Equals(document.Product, "SecRandom", StringComparison.Ordinal)
                || document.Plugins is null)
                throw new InvalidDataException(SR.M_IndexInvalid);

            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (document.Plugins.Any(entry => entry == null || !IsOfficialPackage(entry) || !ids.Add(entry.Id)))
                throw new InvalidDataException(SR.M_IndexInvalid);
            Entries = document.Plugins.ToArray();
            logger.LogInformation("Plugin market refreshed: {Count} entries.", Entries.Count);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to refresh the plugin market index.");
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    ///     Resolves the target entry together with its required dependency closure in install order
    ///     (dependencies first, target last). Throws on a missing or cyclic required dependency.
    /// </summary>
    public PluginMarketInstallPlan ResolveInstallPlan(PluginCatalogEntry target)
    {
        ArgumentNullException.ThrowIfNull(target);

        var byId = Entries.ToDictionary(entry => entry.Id, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<PluginCatalogEntry>();
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Visit(target);

        return new PluginMarketInstallPlan(ordered, ordered.Count > 1);

        void Visit(PluginCatalogEntry entry)
        {
            if (visited.Contains(entry.Id))
                return;
            if (!visiting.Add(entry.Id))
                throw new InvalidDataException(string.Format(SR.M_DependencyCycle, entry.Id));

            foreach (var dependency in entry.Dependencies)
            {
                if (!dependency.Required)
                    continue;
                if (!byId.TryGetValue(dependency.Id, out var dependencyEntry))
                    throw new InvalidDataException(string.Format(SR.M_DependencyMissing, dependency.Id, entry.Id));
                Visit(dependencyEntry);
            }

            visiting.Remove(entry.Id);
            visited.Add(entry.Id);
            ordered.Add(entry);
        }
    }

    /// <summary>
    ///     Downloads every entry in the plan, verifies its SHA-256, and stages it. Packages are processed
    ///     in dependency order so a failed dependency never leaves a partial target install.
    /// </summary>
    public async Task InstallAsync(PluginMarketInstallPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (plan.Entries.Any(entry => !Entries.Contains(entry) || !IsCompatible(entry, GlobalConstants.Version)))
            throw new InvalidDataException(SR.C_Incompatible);

        foreach (var entry in plan.Entries)
        {
            var packagePath = await DownloadPackageAsync(entry, cancellationToken).ConfigureAwait(false);
            try
            {
                VerifyPackageHash(packagePath, entry.Sha256);
                pluginManager.StagePackage(packagePath);
                logger.LogInformation("Staged plugin {PluginId} {Version}.", entry.Id, entry.Version);
            }
            finally
            {
                if (File.Exists(packagePath))
                    File.Delete(packagePath);
            }
        }
    }

    /// <summary>
    ///     True when the entry's apiVersion major is not below the host major and its minimum host
    ///     version is not above <paramref name="currentVersion" />. Pass the application version
    ///     (<see cref="GlobalConstants.Version" />), never just its major: a value that cannot be
    ///     parsed silently skips the minimum-host check.
    /// </summary>
    public static bool IsCompatible(PluginCatalogEntry entry, string currentVersion)
    {
        if (entry.SupportedPlatforms.Length > 0 && !entry.SupportedPlatforms.Any(platform => platform switch
            {
                "windows" => OperatingSystem.IsWindowsVersionAtLeast(10),
                "linux" => OperatingSystem.IsLinux(),
                "macos" => OperatingSystem.IsMacOS(),
                _ => false
            })) return false;

        if (!Version.TryParse(entry.ApiVersion, out var apiVersion)
            || apiVersion.Major < PluginApiVersions.Current.Major)
            return false;

        if (!string.IsNullOrWhiteSpace(entry.MinimumHostVersion)
            && TryParseHostVersion(entry.MinimumHostVersion, out var minimumHost)
            && TryParseHostVersion(currentVersion, out var current)
            && minimumHost > current)
            return false;

        return true;
    }

    /// <summary>
    ///     Parses an application version string. The raw <see cref="GlobalConstants.Version" /> keeps a
    ///     SemVer pre-release/build suffix (<c>v3.0.0-beta.1</c>) that <see cref="Version" /> rejects, so
    ///     the numeric core is compared instead; that keeps a pre-release host gating its market on the
    ///     same scale as the released versions advertised in plugin metadata.
    /// </summary>
    private static bool TryParseHostVersion(string text, out Version version)
    {
        var normalized = text.Trim().TrimStart('v', 'V');
        var metadataIndex = normalized.IndexOfAny(['-', '+']);
        if (metadataIndex >= 0)
            normalized = normalized[..metadataIndex];
        return Version.TryParse(normalized, out version!);
    }

    private async Task<(byte[] Index, byte[] Signature)> DownloadIndexAsync(CancellationToken cancellationToken)
    {
        var index = await DownloadAsync(IndexFileName, MaxIndexBytes, cancellationToken).ConfigureAwait(false);
        var signature = await DownloadAsync(SignatureFileName, MaxSignatureBytes, cancellationToken).ConfigureAwait(false);
        return (index, signature);
    }

    internal static bool IsOfficialPackage(PluginCatalogEntry entry) =>
        entry.Id != null && System.Text.RegularExpressions.Regex.IsMatch(entry.Id, @"\A[a-zA-Z0-9][a-zA-Z0-9._-]{0,127}\z") &&
        entry.DownloadUrl == Origin + entry.Id + ".srpx" && entry.Size is > 0 and <= MaxPackageBytes &&
        entry.Sha256 is { Length: 64 } && entry.Sha256.All(char.IsAsciiHexDigit) &&
        entry.SupportedPlatforms != null && entry.Dependencies != null &&
        (string.IsNullOrEmpty(entry.MinimumHostVersion) || TryParseHostVersion(entry.MinimumHostVersion, out _));

    private async Task<byte[]> DownloadAsync(string file, int limit, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Origin + file);
        request.Headers.Add("X-SecRandom-Api-Key", ApiEndpointKeys.PluginMarketApi ??
            throw new InvalidOperationException(Langs.Common.Resources.C_MarketAccess));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await BoundedContentReader.ReadAsync(response.Content, limit, timeout.Token).ConfigureAwait(false);
    }

    private async Task<string> DownloadPackageAsync(PluginCatalogEntry entry, CancellationToken cancellationToken)
    {
        if (!IsOfficialPackage(entry)) throw new InvalidDataException(SR.M_IndexInvalid);
        var bytes = await DownloadAsync(entry.Id + ".srpx", (int)entry.Size, cancellationToken).ConfigureAwait(false);
        if (bytes.Length != entry.Size) throw new InvalidDataException(SR.M_InvalidPluginPackage);

        var tempDirectory = Path.Combine(Path.GetTempPath(), "SecRandomPluginMarket");
        Directory.CreateDirectory(tempDirectory);
        var packagePath = Path.Combine(tempDirectory, $"{entry.Id}-{Guid.NewGuid():N}.srpx");
        try
        {
            await File.WriteAllBytesAsync(packagePath, bytes, cancellationToken).ConfigureAwait(false);
            return packagePath;
        }
        catch
        {
            File.Delete(packagePath);
            throw;
        }
    }

    private static void VerifyPackageHash(string packagePath, string expectedSha256)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256))
            throw new InvalidDataException("The plugin market entry does not provide a SHA-256.");

        using var stream = File.OpenRead(packagePath);
        var hash = Convert.ToHexString(SHA256.HashData(stream));
        if (!string.Equals(hash, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new CryptographicException(string.Format(SR.M_PackageHashMismatch, expectedSha256, hash));
    }

    private static void VerifyIndexSignature(byte[] indexBytes, byte[] signatureBytes)
    {
        var publicKey = ReadEmbeddedPublicKey();
        var signer = new Ed25519Signer();
        signer.Init(false, new Ed25519PublicKeyParameters(publicKey, 0));
        signer.BlockUpdate(indexBytes, 0, indexBytes.Length);
        if (!signer.VerifySignature(signatureBytes))
            throw new CryptographicException(SR.M_IndexSignatureInvalid);
    }

    private static byte[] ReadEmbeddedPublicKey()
    {
        using var stream = AssetLoader.Open(new Uri("avares://SecRandom/Assets/Plugins/plugin-market-public-key.txt"));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var key = Convert.FromBase64String(reader.ReadToEnd().Trim());
        if (key.Length != Ed25519PublicKeyParameters.KeySize || key.All(static value => value == 0))
            throw new CryptographicException(SR.M_PublicKeyInvalid);
        return key;
    }
}
