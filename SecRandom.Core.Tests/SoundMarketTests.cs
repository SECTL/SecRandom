using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Models;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Services.Config;
using SecRandom.Services.Configuration;
using SecRandom.Services.Music;
using SecRandom.Views.SettingsPages.Personalized;

namespace SecRandom.Core.Tests;

public sealed class SoundMarketTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void RequireCanonicalClientKeys()
    {
        foreach (var key in new string?[] { null, "", "invalid", new string('A', 42), new string('x', 43), new string('A', 43) + "\n" })
            Assert.Throws<InvalidOperationException>(() => ApiEndpointKeys.RequireMarketKey(key));
        Assert.Equal(new string('A', 43), ApiEndpointKeys.RequireMarketKey(new string('A', 43)));
    }

    private static (SoundClipInfo Clip, byte[] Wav) Example(string id, string trigger)
    {
        var wav = new byte[44 + 48];
        Convert.FromHexString("524946465400000057415645666D74201000000001000100C05D000080BB0000020010006461746130000000").CopyTo(wav, 0);
        return (new(id, "敲击", "Tap", "タップ", trigger, 1, Convert.ToHexString(SHA256.HashData(wav)), "1.0.0"), wav);
    }

    [Fact]
    public void OnlyCanonicalShortPcmAndRecognizedEventsAreAccepted()
    {
        var (clip, wav) = Example("wood-tap", "ButtonClick");
        Assert.True(clip.Matches(wav));
        Assert.False((clip with { Id = "../escape" }).Valid());
        Assert.False((clip with { Version = "../other" }).Valid());
        Assert.False((clip with { Trigger = "0" }).Valid());
        Assert.False((clip with { DurationMs = 10001 }).Valid());
        Assert.False((clip with { DurationMs = 2 }).Matches(wav));
        Assert.False(clip.Matches(wav[..^2]));
        wav[24]++;
        Assert.False((clip with { Sha256 = Convert.ToHexString(SHA256.HashData(wav)) }).Matches(wav));
        var entry = new MarketItem(clip.Id, clip.Title, clip.TitleEn, "", "", "3.3.0", 120, clip.Sha256, clip.Version,
            null, 0, null, clip.TitleJa, "SecRandom", [clip]);
        Assert.True(entry.Valid(MarketKind.Sound));
        Assert.False((entry with { Sounds = [clip, clip, clip, clip, clip] }).Valid(MarketKind.Sound));
        Assert.False((entry with { Sounds = [] }).Valid(MarketKind.Sound));
        var card = new SoundMarketCard(entry, SoundInstallState.Available);
        Assert.True(card.Matches(3, "tap"));
        Assert.False(card.Matches(1, null));
        Assert.False(card.Matches(2, null));
        card.Update(SoundInstallState.Installed);
        Assert.True(card.Matches(2, "敲击"));
    }

    [Fact]
    public async Task InstallIsIdempotentAndConflictsRollBackWithoutReplacingLocalFiles()
    {
        var root = Directory.CreateTempSubdirectory("sr-sounds-");
        try
        {
            var config = new MainConfigModel();
            var store = new Store(config);
            var library = new MusicLibraryService(new MainConfigHandler(NullLogger<MainConfigHandler>.Instance, store),
                NullLogger<MusicLibraryService>.Instance, root.FullName, effectDirectory: root.FullName);
            var clips = Enum.GetNames<SoundEffectEvent>().Select((name, i) => Example("test-" + i, name)).ToArray();
            var sounds = clips.Select(item => item.Clip).ToArray();
            var wavs = clips.Select(item => item.Wav).ToArray();
            var conflict = Path.Combine(root.FullName, sounds[3].FileName);
            await File.WriteAllTextAsync(conflict, "local", Token);
            await Assert.ThrowsAnyAsync<IOException>(() => library.InstallSoundsAsync(sounds, wavs, Token));
            Assert.Single(root.GetFiles());
            Assert.Equal("local", await File.ReadAllTextAsync(conflict, Token));
            File.Delete(conflict);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => library.InstallSoundsAsync(sounds, wavs, new CancellationToken(true)));
            Assert.Empty(root.GetFiles());
            config.SoundEffects.Bindings["FutureEvent"] = "custom.wav";
            config.SoundEffects.Volume = 37;
            await library.InstallSoundsAsync(sounds, wavs, Token);
            await library.InstallSoundsAsync(sounds, wavs, Token);
            Assert.Equal(5, root.GetFiles().Length);
            Assert.Equal("$chime", config.SoundEffects.GetBinding(SoundEffectEvent.DrawResult));
            Assert.Equal(SoundInstallState.Installed, library.GetSoundState(sounds));
            Assert.Equal(SoundInstallState.Update, library.GetSoundState([sounds[0] with { Version = "1.1.0" }]));
            library.ApplySounds(sounds, null);
            Assert.All(sounds, sound => Assert.Equal(sound.FileName, config.SoundEffects.Bindings[sound.Trigger]));
            Assert.False(config.SoundEffects.Enabled);
            Assert.Equal(37, config.SoundEffects.Volume);
            Assert.Equal("custom.wav", config.SoundEffects.Bindings["FutureEvent"]);
            library.ApplySounds([sounds[1]], SoundEffectEvent.TimerEnd);
            Assert.Equal(sounds[1].FileName, config.SoundEffects.GetBinding(SoundEffectEvent.TimerEnd));
            Assert.True(library.DeleteEffect(sounds[1].FileName));
            Assert.Empty(config.SoundEffects.GetBinding(SoundEffectEvent.TimerEnd)!);
            Assert.Throws<InvalidDataException>(() => library.ApplySounds(sounds, null));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task WebsitePackagesRoundTripAndRejectTampering()
    {
        var root = Environment.GetEnvironmentVariable("SECRANDOM_TEST_MARKET_ROOT");
        if (string.IsNullOrWhiteSpace(root)) Assert.Skip("Set SECRANDOM_TEST_MARKET_ROOT to the site output/markets directory");
        var site = new Site(Path.Combine(root, "sounds"));
        using var client = new HttpClient(site);
        var market = new SoundMarketService(client);
        var progress = new Progress<MarketProgress>();
        var catalog = await market.Catalog.LoadAsync(progress, Token);
        Assert.Equal(30, catalog.Count(item => item.Sounds!.Length == 1));
        Assert.Equal(4, catalog.Count(item => item.Sounds!.Length == 5));
        foreach (var item in catalog)
        {
            Assert.Equal(7L, item.Downloads);
            var clips = await market.DownloadAsync(item, "3.3.0", false, progress, Token);
            Assert.Equal(item.Sounds!.Length, clips.Length);
            Assert.All(clips, (wav, i) => Assert.True(item.Sounds[i].Matches(wav)));
        }
        var pack = catalog.First(item => item.Sounds!.Length == 5);
        await market.DownloadAsync(pack, "3.3.0", true, progress, Token);
        Assert.True(site.Previewed);
        var bytes = File.ReadAllBytes(Path.Combine(root, "sounds", pack.Id + ".ssm"));
        var key = Base64Url.DecodeFromChars(ApiEndpointKeys.SoundMarket!);
        var pub = Convert.FromBase64String(SoundMarketService.PublicKey);
        var wrong = key.ToArray();
        wrong[0] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => SoundMarketService.Open(pack, bytes, wrong, pub));
        Assert.Throws<InvalidDataException>(() => SoundMarketService.Open(pack with { Id = "other" }, bytes, key, pub));
        foreach (var offset in new[] { 4, 16, 32, bytes.Length - 1 })
        {
            bytes[offset] ^= 1;
            Assert.ThrowsAny<CryptographicException>(() => SoundMarketService.Open(pack, bytes, key, pub));
            bytes[offset] ^= 1;
        }
        site.Corrupt = true;
        await Assert.ThrowsAnyAsync<CryptographicException>(() => market.Catalog.LoadAsync(progress, Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => market.DownloadAsync(pack, "3.3.0", false, progress, Token));
    }

    private sealed class Site(string directory) : HttpMessageHandler
    {
        public bool Corrupt, Previewed;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Assert.StartsWith(MarketCatalog.Root, url);
            var path = url[MarketCatalog.Root.Length..];
            if (path == "counts.json")
            {
                Assert.False(request.Headers.Contains("X-SecRandom-Api-Key"));
                var counts = Directory.GetFiles(directory, "*.ssm").ToDictionary(f => "sounds/" + Path.GetFileNameWithoutExtension(f), _ => 7);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(counts)) });
            }
            Assert.True(request.Headers.GetValues("X-SecRandom-Api-Key").Single() == ApiEndpointKeys.SoundMarketApi);
            Previewed |= path.StartsWith("sound-previews/", StringComparison.Ordinal);
            Assert.True(path.StartsWith("sounds/", StringComparison.Ordinal) || Previewed);
            var bytes = File.ReadAllBytes(Path.Combine(directory, Path.GetFileName(path)));
            if (Corrupt) bytes[^1] ^= 1;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }
    }

    private sealed class Store(MainConfigModel config) : ConfigServiceBase
    {
        public override bool IsConfigExists<T>(T fallback) => true;
        public override T LoadConfig<T>(T fallback) => config is T typed ? typed : fallback;
        public override void SaveConfig<T>(T value) { }
        public override void DeleteConfig<T>(T value) { }
    }
}
