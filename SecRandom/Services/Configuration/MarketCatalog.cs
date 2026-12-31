using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using SecRandom.Services.Updates;

namespace SecRandom.Services.Configuration;

internal enum MarketKind { Roster, Animation, Sound }

internal sealed record MarketItem(string Id, string Title, string TitleEn, string Description, string DescriptionEn,
    string MinimumHostVersion, int Size, string Sha256, string? Version, string? Method, int Count, string[]? Names,
    string? TitleJa = null, string? Author = null, SoundClipInfo[]? Sounds = null)
{
    internal long? Downloads { get; set; }

    internal bool Supports(string host)
    {
        var core = host.Trim().TrimStart('v', 'V').Split('-', '+')[0];
        return System.Version.TryParse(core, out var current) &&
               System.Version.TryParse(MinimumHostVersion, out var minimum) && current >= minimum;
    }

    internal bool Valid(MarketKind kind)
    {
        if (!ValidId(Id) || Size is <= 96 or > MarketCatalog.MaxBytes || !ValidHash(Sha256) ||
            !ValidText(Title) || !ValidText(TitleEn) || !System.Version.TryParse(MinimumHostVersion, out _)) return false;
        if (kind == MarketKind.Sound)
            return ValidText(TitleJa) && ValidText(Author) && SoundClipInfo.ValidVersion(Version) &&
                Sounds is { Length: 1 or 5 } && Sounds.All(clip => clip is not null && clip.Valid()) &&
                (Sounds.Length == 1 ? Sounds[0].Id == Id && Sounds[0].Version == Version :
                    Sounds.DistinctBy(clip => clip.Id).Count() == 5 && Sounds.DistinctBy(clip => clip.Trigger).Count() == 5);
        if (!ValidText(Description) || !ValidText(DescriptionEn)) return false;
        return kind == MarketKind.Animation
            ? Id.Length <= 31 && Version is { Length: > 0 and <= 24 } && Names is null && Method is null
            : (Method is "random" or "fair" or "inventory" or "weighted") && Count is > 0 and <= 2000 &&
              Names?.Length == Count && Names.All(n => n is { Length: > 0 and <= 128 });
    }

    internal static bool ValidId(string? id) => id is not null and not "index" &&
        Regex.IsMatch(id, @"\A[a-z][a-z0-9-]{0,47}\z");
    internal static bool ValidHash(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit);
    internal static bool ValidText(string? text) => !string.IsNullOrWhiteSpace(text) && text.Length <= 180;
}

internal readonly record struct MarketProgress(long Received, long? Total);

internal sealed class MarketCatalog(HttpClient http, MarketKind kind, string publicKey)
{
    // Debug builds of the first market release still report the preceding Git tag.
    internal static string HostVersion => Core.GlobalConstants.IsDevelopment && Core.GlobalConstants.Version == "v3.2.0"
        ? "3.3.0" : Core.GlobalConstants.Version;

    internal const int MaxBytes = 2 * 1024 * 1024;
    internal const string Root = "https://secrandom.sectl.cn/_secrandom/markets/";
    private readonly (string Group, string Extension, string Magic) _route = kind switch
    {
        MarketKind.Animation => ("animations", ".sam", "SAI1"),
        MarketKind.Roster => ("rosters", ".srm", "SRI1"),
        MarketKind.Sound => ("sounds", ".ssm", "SSI1"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false, MaxDepth = 5
    };

    internal async Task<MarketItem[]> LoadAsync(IProgress<MarketProgress> progress, CancellationToken token)
    {
        var key = kind switch
        {
            MarketKind.Animation => ApiEndpointKeys.AnimationMarket,
            MarketKind.Sound => ApiEndpointKeys.RequireMarketKey(ApiEndpointKeys.SoundMarket),
            _ => ApiEndpointKeys.RosterMarket
        };
        if (key is null) throw new InvalidOperationException();
        var bytes = await GetAsync("index", null, progress, token).ConfigureAwait(false);
        var json = MarketPackage.Open(bytes, Base64Url.DecodeFromChars(key), Convert.FromBase64String(publicKey),
            System.Text.Encoding.ASCII.GetBytes(_route.Magic), MaxBytes);
        var items = JsonSerializer.Deserialize<MarketItem[]>(json, JsonOptions);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (items is not { Length: > 0 } || items.Length > (kind == MarketKind.Animation ? 32 : 100) ||
            items.Any(item => item is null || !item.Valid(kind) || !ids.Add(item.Id)))
            throw new InvalidDataException();
        await LoadCountsAsync(items, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return items;
    }

    private async Task LoadCountsAsync(MarketItem[] items, CancellationToken token)
    {
        try
        {
            var bytes = await BoundedContentReader.GetAsync(http, new Uri(Root + "counts.json"), 64 * 1024,
                token, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            var counts = JsonSerializer.Deserialize<Dictionary<string, long>>(bytes, JsonOptions);
            if (counts is null) return;
            foreach (var item in items)
            {
                var count = counts.GetValueOrDefault(_route.Group + "/" + item.Id);
                item.Downloads = count >= 0 ? count : null;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or
                                   JsonException or OperationCanceledException)
        {
            // Statistics are optional and never participate in package verification.
            token.ThrowIfCancellationRequested();
        }
    }

    internal async Task<byte[]> DownloadAsync(MarketItem item, string host, IProgress<MarketProgress> progress,
        CancellationToken token, bool preview = false)
    {
        if (!item.Valid(kind) || !item.Supports(host)) throw new InvalidDataException();
        var bytes = await GetAsync(item.Id, item.Size, progress, token, preview).ConfigureAwait(false);
        if (bytes.Length != item.Size || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(item.Sha256,
                StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        return bytes;
    }

    private async Task<byte[]> GetAsync(string id, int? size, IProgress<MarketProgress> progress, CancellationToken token, bool preview = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var group = kind == MarketKind.Sound && preview ? "sound-previews" : _route.Group;
        using var request = new HttpRequestMessage(HttpMethod.Get, Root + group + "/" + id + _route.Extension);
        if (kind != MarketKind.Roster)
        {
            var apiKey = kind == MarketKind.Sound ? ApiEndpointKeys.RequireMarketKey(ApiEndpointKeys.SoundMarketApi)
                : ApiEndpointKeys.AnimationMarketApi ?? throw new InvalidOperationException();
            request.Headers.Add("X-SecRandom-Api-Key", apiKey);
        }
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = size ?? response.Content.Headers.ContentLength;
        if (total > MaxBytes || (size.HasValue && response.Content.Headers.ContentLength is { } length && length != size))
            throw new InvalidDataException();
        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        progress.Report(new(0, total));
        while (true)
        {
            var read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
            if (read == 0) break;
            if (output.Length + read > (total ?? MaxBytes)) throw new InvalidDataException();
            output.Write(buffer, 0, read);
            progress.Report(new(output.Length, total));
        }
        return output.ToArray();
    }
}
