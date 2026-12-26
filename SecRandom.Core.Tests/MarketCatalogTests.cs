using System.Net;
using System.Security.Cryptography;
using SecRandom.Services.Configuration;
using SecRandom.Services.Notification;
using SecRandom.Services.Plugins;
using SecRandom.Services.RosterTransfer;
using SecRandom.Shared.Models.Plugins;

namespace SecRandom.Core.Tests;

public sealed class MarketCatalogTests
{
    [Fact]
    public async Task DownloadEnforcesVersionSizeHashAndReportsBytes()
    {
        var token = TestContext.Current.CancellationToken;
        var bytes = new byte[20000];
        var handler = new Site(_ => bytes);
        using var http = new HttpClient(handler);
        var catalog = new RosterMarketService(http).Catalog;
        var progress = new Transfer();
        var entry = new MarketItem("one", "List", "List", "Details", "Details", "3.3.0", bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)), null, "random", 1, ["Alice"]);
        Assert.True(entry.Supports("v3.3.0-beta.1+123"));
        Assert.False(entry.Supports("v3.2.9"));
        Assert.False(entry.Supports("invalid"));
        Task<byte[]> Download(MarketItem item, string host = "v3.3.0") => catalog.DownloadAsync(item, host, progress, token);
        await Assert.ThrowsAsync<InvalidDataException>(() => Download(entry, "3.2.0"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Download(entry with { Id = "index" }));
        await Assert.ThrowsAsync<InvalidDataException>(() => Download(entry with { Id = "../other" }));
        Assert.Empty(handler.Paths);
        Assert.Equal(bytes, await Download(entry));
        Assert.Equal("rosters/one.srm", Assert.Single(handler.Paths));
        Assert.Equal(0, progress.Events[0].Received);
        Assert.Contains(progress.Events, e => e.Received > 0 && e.Received < bytes.Length);
        Assert.Equal(new MarketProgress(bytes.Length, bytes.Length), progress.Events[^1]);
        await Assert.ThrowsAsync<InvalidDataException>(() => Download(entry with { Sha256 = new string('a', 64) }));
        await Assert.ThrowsAsync<InvalidDataException>(() => Download(entry with { Size = bytes.Length - 1 }));
        await Assert.ThrowsAsync<InvalidDataException>(() => Download(entry with { Size = bytes.Length + 1 }));
    }

    [Fact]
    public void PluginDownloadsAreBoundToTheOfficialSiteAndEntry()
    {
        var entry = new PluginCatalogEntry { Id = "demo.one", Sha256 = new string('0', 64), Size = 500,
            DownloadUrl = MarketCatalog.Root + "plugins/demo.one.srpx" };
        Assert.True(PluginMarketService.IsOfficialPackage(entry));
        entry.DownloadUrl = "https://example.com/plugins/demo.one.srpx";
        Assert.False(PluginMarketService.IsOfficialPackage(entry));
        entry.DownloadUrl = MarketCatalog.Root + "plugins/demo.two.srpx";
        Assert.False(PluginMarketService.IsOfficialPackage(entry));
        entry.Id = "../other";
        entry.DownloadUrl = MarketCatalog.Root + "plugins/../other.srpx";
        Assert.False(PluginMarketService.IsOfficialPackage(entry));
    }

    [Fact]
    public async Task SiteBuildCanDownloadEveryIndividualItemEvenWhenStatisticsAreOffline()
    {
        var root = Environment.GetEnvironmentVariable("SECRANDOM_TEST_MARKET_ROOT");
        if (string.IsNullOrEmpty(root)) Assert.Skip("Set SECRANDOM_TEST_MARKET_ROOT to the website output/markets directory");
        var token = TestContext.Current.CancellationToken;
        using var http = new HttpClient(new Site(path => path == "counts.json"
            ? throw new HttpRequestException() : File.ReadAllBytes(Path.Combine(root, path))));
        var progress = new Transfer();
        var lists = new RosterMarketService(http);
        var animations = new AnimationMarketService(http);
        foreach (var entry in await lists.Catalog.LoadAsync(progress, token))
        {
            Assert.Null(entry.Downloads);
            var list = await lists.DownloadAsync(entry, "3.3.0", progress, token);
            Assert.Equal(entry.Names, list.Rows.Select(row => row.Name));
        }
        foreach (var entry in await animations.Catalog.LoadAsync(progress, token))
        {
            Assert.Null(entry.Downloads);
            var pack = await animations.DownloadAsync(entry, "3.3.0", progress, token);
            Assert.Equal("sectl." + entry.Id, pack.Package.Id);
        }
    }

    private sealed class Transfer : IProgress<MarketProgress>
    {
        public List<MarketProgress> Events { get; } = [];
        public void Report(MarketProgress value) => Events.Add(value);
    }

    private sealed class Site(Func<string, byte[]> response) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.StartsWith(MarketCatalog.Root, request.RequestUri!.AbsoluteUri);
            var path = request.RequestUri.AbsoluteUri[MarketCatalog.Root.Length..];
            Paths.Add(path);
            if (path.StartsWith("animations/", StringComparison.Ordinal))
                Assert.True(request.Headers.GetValues("X-SecRandom-Api-Key").Single() == ApiEndpointKeys.AnimationMarketApi);
            else Assert.False(request.Headers.Contains("X-SecRandom-Api-Key"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(response(path)) });
        }
    }
}
