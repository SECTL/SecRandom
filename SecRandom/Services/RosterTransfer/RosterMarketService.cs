using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Services.Profiles;
using SecRandom.Services.Configuration;
using SecRandom.Services.Updates;

namespace SecRandom.Services.RosterTransfer;

internal sealed record OfficialRoster(string Id, string Title, string TitleEn, string Description, string DescriptionEn,
    string Method, RosterSeedRow[] Rows)
{
    public bool IsPrize => Method is "inventory" or "weighted";

    public RosterRules InitialRules(RosterRules defaults) => defaults with
    {
        AlgorithmId = "builtin." + Method,
        Repeat = IsPrize ? DrawMode.Repeat : DrawMode.NoRepeat,
        HalfRepeat = 1
    };

    internal bool IsValid()
    {
        static bool Text(string? value) => value is { Length: > 0 and <= 128 } && value.Trim() == value &&
            !value.Any(char.IsControl);
        return Text(Id) && Text(Title) && Text(TitleEn) && Text(Description) && Text(DescriptionEn) &&
            Rows is { Length: > 0 and <= 2000 } && Rows.All(row => row != null && Text(row.Name) && Method switch
            {
                "random" or "fair" => row.Count == null && row.Weight == null && (row.Group == null || Text(row.Group)),
                "inventory" => row.Group == null && row.Weight == null && row.Count is > 0 and <= 100000,
                "weighted" => row.Group == null && row.Count == null && row.Weight is > 0 and <= 100000,
                _ => false
            });
    }
}

internal sealed class RosterMarketService(HttpClient httpClient)
{
    private const string PublicKey = "BdE6y+XOrhzd494cGLcdipCLwmzCSHosqxUt/xCx3KQ=";
    private static readonly Uri Endpoint = new("https://secrandom.sectl.cn/market/official.srm");
    private const int MaxBytes = MarketCatalog.MaxBytes;
    internal MarketCatalog Catalog { get; } = new(httpClient, MarketKind.Roster, PublicKey);

    internal async Task<OfficialRoster> DownloadAsync(MarketItem item, string host, IProgress<MarketProgress> progress,
        CancellationToken token)
    {
        var bytes = await Catalog.DownloadAsync(item, host, progress, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var items = Open(bytes, Base64Url.DecodeFromChars(ApiEndpointKeys.RosterMarket!), Convert.FromBase64String(PublicKey));
        if (items.Length != 1 || items[0].Id != item.Id || items[0].Method != item.Method || items[0].Rows.Length != item.Count)
            throw new InvalidDataException();
        return items[0];
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8
    };

    public async Task<OfficialRoster[]> FetchAsync(CancellationToken cancellationToken)
    {
        var key = ApiEndpointKeys.RosterMarket ?? throw new InvalidOperationException("Missing roster market key");
        var content = await BoundedContentReader.GetAsync(httpClient, Endpoint, MaxBytes, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return Open(content, Base64Url.DecodeFromChars(key), Convert.FromBase64String(PublicKey));
    }

    internal static OfficialRoster[] Open(byte[] package, byte[] key, byte[] verificationKey)
    {
        var plaintext = MarketPackage.Open(package, key, verificationKey, "SRM1"u8, MaxBytes);
        var lists = JsonSerializer.Deserialize<OfficialRoster[]>(plaintext, JsonOptions);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (lists is not { Length: > 0 and <= 100 } || lists.Any(list => list == null || !list.IsValid() || !ids.Add(list.Id)))
            throw new InvalidDataException("Invalid roster market entries");
        return lists;
    }
}
