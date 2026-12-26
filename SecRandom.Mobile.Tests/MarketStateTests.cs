using System.Net;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Services.Configuration;
using SecRandom.Services.Plugins;
using SecRandom.Views.SettingsPages;

namespace SecRandom.Mobile.Tests;

public sealed class MarketStateTests
{
    [AvaloniaFact]
    public async Task LoadingProgressErrorsRetryAndCloseAreMutuallyExclusive()
    {
        var refresh = new Button();
        var retry = new Button();
        var list = new ScrollViewer();
        var status = new TextBlock();
        var bar = new ProgressBar { Maximum = 100 };
        var transfer = new TextBlock { IsVisible = false };
        using var state = new MarketDrawerState(refresh, new Grid(), list, status, bar, transfer, retry);
        var pending = new TaskCompletionSource<string>();
        var task = state.RunAsync("loading", "offline", "bad", (progress, _) =>
        {
            progress.Report(new(1024, 4096));
            return pending.Task;
        });
        for (var i = 0; i < 50 && !transfer.IsVisible; i++) await Task.Delay(10);
        Dispatcher.UIThread.RunJobs();
        Assert.True(state.Busy);
        Assert.False(list.IsVisible);
        Assert.False(bar.IsIndeterminate);
        Assert.Equal(25, bar.Value);
        Assert.Contains("25%", transfer.Text);
        pending.SetException(new HttpRequestException());
        Assert.Null(await task);
        Assert.Equal("offline", status.Text);
        Assert.True(retry.IsVisible);
        Assert.False(transfer.IsVisible);
        Assert.False(state.Busy);
        Assert.Equal("ok", await state.RunAsync("loading", "offline", "bad", (_, _) => Task.FromResult("ok")));
        Assert.True(list.IsVisible);
        Assert.False(retry.IsVisible);
        Assert.Null(await state.RunAsync<string>("loading", "offline", "bad", (_, _) => throw new InvalidDataException()));
        Assert.Equal("bad", status.Text);
        var token = state.Token;
        var download = state.RunAsync("loading", "offline", "bad", async (_, closing) =>
        {
            await Task.Delay(Timeout.Infinite, closing);
            return "unreachable";
        });
        state.Dispose();
        Assert.True(token.IsCancellationRequested);
        Assert.Null(await download);
    }

    [AvaloniaFact]
    public async Task BothDrawersCenterAccessErrorsAndOfferRetry()
    {
        using var client = new HttpClient(new Denied());
        var lists = new SecRandom.Views.SettingsPages.ListManagement.RosterMarketDrawer(new(client), _ => Task.CompletedTask);
        var packs = new SecRandom.Views.SettingsPages.Notification.AnimationMarketDrawer(new(client), _ => false, (_, _) => Task.CompletedTask);
        foreach (var drawer in new UserControl[] { lists, packs })
        {
            var window = new Window { Width = 360, Height = 640, Content = drawer };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var retry = drawer.FindControl<Button>("RetryButton")!;
                for (var i = 0; i < 50 && !retry.IsVisible; i++) await Task.Delay(10);
                var status = drawer.FindControl<TextBlock>("Status")!;
                Assert.True(retry.IsVisible);
                Assert.False(string.IsNullOrWhiteSpace(status.Text));
                Assert.Equal(TextAlignment.Center, status.TextAlignment);
                Assert.Equal(VerticalAlignment.Center, ((Control)status.Parent!).VerticalAlignment);
                Assert.False(drawer.FindControl<ScrollViewer>("ListScroll")!.IsVisible);
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaFact]
    public async Task SignedSiteIndexContainsOnlyHideSecRandomAndRejectsChangedBytes()
    {
        var root = Environment.GetEnvironmentVariable("SECRANDOM_TEST_MARKET_ROOT");
        if (string.IsNullOrEmpty(root)) Assert.Skip("Set SECRANDOM_TEST_MARKET_ROOT to output/markets");
        var site = new PluginSite(root);
        using var client = new HttpClient(site);
        var market = new PluginMarketService(NullLogger<PluginMarketService>.Instance, client, null!);
        await market.RefreshAsync();
        var entry = Assert.Single(market.Entries);
        Assert.Equal("secrandom.hidesecrandom", entry.Id);
        Assert.Equal("1.1.0", entry.Version);
        var path = Path.Combine(root, "plugins", entry.Id + ".srpx");
        var manifest = PluginManager.ReadLocalPackage(path).Manifest;
        Assert.Equal(entry.Id, manifest.Id);
        Assert.Equal(entry.Version, manifest.Version);
        Assert.Equal(entry.ApiVersion, manifest.ApiVersion);
        Assert.Equal(entry.Size, new FileInfo(path).Length);
        Assert.Equal(entry.Sha256, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))));
        Assert.Equal(OperatingSystem.IsWindowsVersionAtLeast(10), PluginMarketService.IsCompatible(entry, "3.3.0"));
        Assert.False(PluginMarketService.IsCompatible(entry, "3.1.4"));
        site.Tamper = true;
        await Assert.ThrowsAsync<System.Security.Cryptography.CryptographicException>(() => market.RefreshAsync());
    }

    private sealed class Denied : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
    }

    private sealed class PluginSite(string root) : HttpMessageHandler
    {
        internal bool Tamper { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.StartsWith(MarketCatalog.Root + "plugins/", request.RequestUri!.AbsoluteUri);
            Assert.True(request.Headers.GetValues("X-SecRandom-Api-Key").Single() == ApiEndpointKeys.PluginMarketApi);
            var file = Path.GetFileName(request.RequestUri.AbsolutePath);
            var bytes = File.ReadAllBytes(Path.Combine(root, "plugins", file));
            if (Tamper && file == "index.json") bytes[0] ^= 1;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }
    }
}
