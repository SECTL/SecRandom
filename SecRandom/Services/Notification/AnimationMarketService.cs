using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SecRandom.Services.Configuration;
using SecRandom.Services.Updates;

namespace SecRandom.Services.Notification;

internal sealed record OfficialAnimation(FullscreenThemeService.Package Package, string TitleEn, string DescriptionEn)
{
    public FullscreenTheme Theme => Package.Themes[0];
}

internal sealed class AnimationMarketService(HttpClient httpClient)
{
    private static readonly Uri Endpoint = new("https://secrandom.sectl.cn/_secrandom/animations/official.sam");
    internal const string PublicKey = "Xet+hZ1KXDgBqpZdG1RNZi9BYuRUO5Ewz5aC8UMzk6I=";
    private const int MaxBytes = MarketCatalog.MaxBytes;
    internal MarketCatalog Catalog { get; } = new(httpClient, MarketKind.Animation, PublicKey);

    internal async Task<OfficialAnimation> DownloadAsync(MarketItem item, string host, IProgress<MarketProgress> progress,
        CancellationToken token)
    {
        var bytes = await Catalog.DownloadAsync(item, host, progress, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var items = Open(bytes, Base64Url.DecodeFromChars(ApiEndpointKeys.AnimationMarket!), Convert.FromBase64String(PublicKey));
        if (items.Length != 1 || items[0].Package.Id != "sectl." + item.Id || items[0].Theme.Version != item.Version)
            throw new InvalidDataException();
        return items[0];
    }

    private sealed record Entry(byte[] Pack, string TitleEn, string DescriptionEn);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 4
    };

    public async Task<OfficialAnimation[]> FetchAsync(CancellationToken cancellationToken)
    {
        var apiKey = ApiEndpointKeys.AnimationMarketApi ?? throw new InvalidOperationException("Missing animation API key");
        var key = ApiEndpointKeys.AnimationMarket ?? throw new InvalidOperationException("Missing animation market key");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.Add("X-SecRandom-Api-Key", apiKey);
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var bytes = await BoundedContentReader.ReadAsync(response.Content, MaxBytes, timeout.Token).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return Open(bytes, Base64Url.DecodeFromChars(key), Convert.FromBase64String(PublicKey));
    }

    // 仅请求官网静态封面，不携带市场接口凭据，也不使用包内提供的地址。
    internal async Task<byte[]> FetchCoverAsync(MarketItem entry, CancellationToken cancellationToken)
    {
        var id = entry.Id;
        var uri = new Uri(Endpoint, $"/animation-previews/{Uri.EscapeDataString(id)}.webp");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var response = await httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var bytes = await BoundedContentReader.ReadAsync(response.Content, 512 * 1024, timeout.Token).ConfigureAwait(false);
        if (bytes.Length < 12 || !bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) ||
            !bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8)) throw new InvalidDataException();
        return bytes;
    }

    internal static OfficialAnimation[] Open(byte[] bytes, byte[] key, byte[] verificationKey)
    {
        var json = MarketPackage.Open(bytes, key, verificationKey, "SAM1"u8, MaxBytes);
        var entries = JsonSerializer.Deserialize<Entry[]>(json, JsonOptions);
        if (entries is not { Length: > 0 and <= 32 }) throw new InvalidDataException();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var results = new List<OfficialAnimation>();
        foreach (var entry in entries)
        {
            if (entry?.Pack is not { Length: > 0 } || !FullscreenThemeService.IsText(entry.TitleEn, 60) ||
                !FullscreenThemeService.IsText(entry.DescriptionEn, 180)) throw new InvalidDataException();
            using var input = new MemoryStream(entry.Pack, writable: false);
            var package = FullscreenThemeService.Inspect(input);
            if (!package.Id.StartsWith("sectl.", StringComparison.Ordinal) || !ids.Add(package.Id) ||
                package.Themes.Length != 1) throw new InvalidDataException();
            results.Add(new OfficialAnimation(package, entry.TitleEn, entry.DescriptionEn));
        }
        return results.ToArray();
    }
}
