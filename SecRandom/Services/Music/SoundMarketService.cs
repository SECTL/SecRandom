using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SecRandom.Services.Configuration;

namespace SecRandom.Services.Music;

internal sealed class SoundMarketService(HttpClient httpClient)
{
    internal const string PublicKey = "PqL3E7G3bFXQ6C8rRWMw/+zB9NcMHtzYm0+6u/QKhq8=";
    internal MarketCatalog Catalog { get; } = new(httpClient, MarketKind.Sound, PublicKey);
    private sealed record Package(string Id, string Version, byte[][] Clips);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 4
    };

    internal async Task<byte[][]> DownloadAsync(MarketItem item, string host, bool preview,
        IProgress<MarketProgress> progress, CancellationToken token)
    {
        var key = ApiEndpointKeys.RequireMarketKey(ApiEndpointKeys.SoundMarket);
        var bytes = await Catalog.DownloadAsync(item, host, progress, token, preview).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return Open(item, bytes, Base64Url.DecodeFromChars(key), Convert.FromBase64String(PublicKey));
    }

    internal static byte[][] Open(MarketItem item, byte[] bytes, byte[] key, byte[] verificationKey)
    {
        var json = MarketPackage.Open(bytes, key, verificationKey, "SSM1"u8, MarketCatalog.MaxBytes);
        var entries = JsonSerializer.Deserialize<Package[]>(json, Options);
        if (!item.Valid(MarketKind.Sound) || entries is not [{ Clips: { } clips } package] ||
            package.Id != item.Id || package.Version != item.Version || clips.Length != item.Sounds!.Length)
            throw new InvalidDataException();
        for (var i = 0; i < clips.Length; i++)
            if (!item.Sounds[i].Matches(clips[i])) throw new InvalidDataException();
        return clips;
    }
}
