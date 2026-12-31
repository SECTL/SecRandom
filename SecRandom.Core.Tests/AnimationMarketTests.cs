using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Services.Configuration;
using SecRandom.Services.Notification;
using SecRandom.Services.RosterTransfer;

namespace SecRandom.Core.Tests;

public sealed class AnimationMarketTests
{
    [Fact]
    public void RejectsInvalidHeaderLengthSignatureAndCrossMarketPackages()
    {
        var bytes = new byte[128];
        var key = new byte[32];
        var publicKey = Convert.FromBase64String(AnimationMarketService.PublicKey);
        Assert.Throws<InvalidDataException>(() => AnimationMarketService.Open(bytes, key, publicKey));
        "SAM1"u8.CopyTo(bytes);
        Assert.Throws<InvalidDataException>(() => RosterMarketService.Open(bytes, key, publicKey));
        Assert.ThrowsAny<CryptographicException>(() => AnimationMarketService.Open(bytes, key, publicKey));
        foreach (var invalid in new[] { bytes[..96], new byte[2 * 1024 * 1024 + 1] })
            Assert.Throws<InvalidDataException>(() => AnimationMarketService.Open(invalid, key, publicKey));
    }

    [Fact]
    public async Task AuthenticatesSiteResponseAndInstallsOnlyVerifiedPacks()
    {
        var path = Environment.GetEnvironmentVariable("SECRANDOM_TEST_ANIMATION_MARKET_PACKAGE");
        if (string.IsNullOrEmpty(path)) Assert.Skip("Set SECRANDOM_TEST_ANIMATION_MARKET_PACKAGE to official.sam");
        var token = TestContext.Current.CancellationToken;
        var bytes = await File.ReadAllBytesAsync(path, token);
        using var client = new HttpClient(new SiteResponse(bytes));
        var market = new AnimationMarketService(client);
        var entries = await market.FetchAsync(token);
        Assert.Equal(["chalk", "cord", "flap", "period", "print", "roll", "strip"],
            entries.Select(p => p.Theme.Id.Split('.').Last()).Order(StringComparer.Ordinal));
        var dir = Directory.CreateTempSubdirectory("sr-animation-market-");
        try
        {
            var service = new FullscreenThemeService(NullLogger<FullscreenThemeService>.Instance, dir.FullName,
                asset => asset switch
                {
                    "host.html" or "stage.js" or "worker.js" => asset,
                    _ => throw new InvalidOperationException()
                });
            Assert.Empty(service.List());
            foreach (var entry in entries)
            {
                var pack = entry.Package;
                Assert.StartsWith("sectl.", pack.Id);
                Assert.Contains($"register('{entry.Theme.Id.Split('.').Last()}'", pack.Scripts[entry.Theme.Renderer]);
                service.Install(pack, false);
                Assert.True(service.IsInstalled(pack.Id));
                Assert.Throws<IOException>(() => service.Install(pack, false));
                var scene = service.CreateScene(entry.Theme.Id, new(default, [], 0, 0, ""), "Draw", "Esc", "");
                Assert.EndsWith(pack.Scripts[entry.Theme.Renderer], scene.WorkerScript);
                service.Remove(pack.Id);
                Assert.Empty(service.List());
            }
        }
        finally { dir.Delete(true); }
        var wrongKey = Base64Url.DecodeFromChars(ApiEndpointKeys.AnimationMarket!);
        wrongKey[0] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => AnimationMarketService.Open(bytes, wrongKey,
            Convert.FromBase64String(AnimationMarketService.PublicKey)));
        foreach (var index in new[] { 4, 16, 32, bytes.Length - 1 })
        {
            bytes[index] ^= 1;
            await Assert.ThrowsAnyAsync<CryptographicException>(() => market.FetchAsync(token));
            bytes[index] ^= 1;
        }
    }

    private sealed class SiteResponse(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://secrandom.sectl.cn/_secrandom/animations/official.sam", request.RequestUri?.AbsoluteUri);
            Assert.True(request.Headers.TryGetValues("X-SecRandom-Api-Key", out var keys) &&
                keys.Single() == ApiEndpointKeys.AnimationMarketApi && !string.IsNullOrEmpty(ApiEndpointKeys.AnimationMarketApi));
            Assert.Null(request.Content);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }
    }
}
