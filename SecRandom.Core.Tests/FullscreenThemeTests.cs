using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Platforms.Abstractions;
using SecRandom.Services.Notification;

namespace SecRandom.Core.Tests;

public sealed class FullscreenThemeTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("sr-themes-");
    private readonly FullscreenThemeService _themes;
    private readonly string _root;
    private const string Manifest = """
        {"formatVersion":1,"collectionId":"example.show","themes":[
          {"id":"example.show.one","name":"One","version":"1.0","renderer":"one.js"},
          {"id":"example.show.two","name":"Two","version":"1.0","renderer":"two.js"}]}
        """;

    public FullscreenThemeTests()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "SecRandom.sln"))) root = root.Parent;
        _root = Assert.IsType<DirectoryInfo>(root).FullName;
        _themes = new FullscreenThemeService(NullLogger<FullscreenThemeService>.Instance, _directory.FullName,
            file => File.ReadAllText(Path.Combine(_root, "SecRandom", "Assets", "FullscreenThemes", file)));
    }

    public void Dispose() => _directory.Delete(true);

    private static MemoryStream Zip(string manifest = Manifest, string second = "two.js", string? extra = null,
        byte[]? script = null)
    {
        var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
        {
            void Add(string name, byte[] content)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(content);
            }
            Add("manifest.json", Encoding.UTF8.GetBytes(manifest));
            Add("one.js", script ?? "// one"u8.ToArray());
            Add(second, "// two"u8.ToArray());
            if (extra is not null) Add(extra, [1]);
        }
        data.Position = 0;
        return data;
    }

    private FullscreenAnimationScene Scene(string id, params FullscreenResultItem[] items) =>
        _themes.CreateScene(id, new FullscreenPresentationSeed(NotificationSettingsType.RollCall, items,
            items.Length, items.Length, "private-scope"), "Draw", "Esc", "");

    [Fact]
    public void FreshInstallHasOnlyRuntimeAssetsAndNoThemes()
    {
        Assert.Empty(_themes.List());
        var assets = Path.Combine(_root, "SecRandom", "Assets", "FullscreenThemes");
        Assert.Equal(["host.html", "stage.js", "worker.js"],
            Directory.EnumerateFiles(assets, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(assets, path)).Order(StringComparer.Ordinal));
        Assert.Throws<InvalidDataException>(() => Scene("secrandom.orbit"));
        Assert.Throws<InvalidDataException>(() => Scene(""));
    }

    [Fact]
    public void DistributedExampleLoadsOnlyAfterImport()
    {
        using var file = File.OpenRead(Path.Combine(_root, "scripts", "FullscreenThemes", "aurora.sranim"));
        var pack = FullscreenThemeService.Inspect(file);
        _themes.Install(pack, false);
        var example = Scene(Assert.Single(pack.Themes).Id);
        Assert.Contains("connect-src 'none'", example.HostHtml);
        Assert.Equal("aurora", example.Renderer);
        Assert.Contains("register('aurora'", example.WorkerScript);
        Assert.DoesNotContain("register('aurora'", example.HostHtml);
    }

    [Fact]
    public void ReplaceRequiresConsentAndRemovingLastPackLeavesNoThemes()
    {
        using var first = Zip();
        using var replacement = Zip(Manifest.Replace("1.0", "1.1"));
        var pack = FullscreenThemeService.Inspect(first);
        var update = FullscreenThemeService.Inspect(replacement);
        _themes.Install(pack, false);
        Assert.True(_themes.IsInstalled(pack.Id));
        Assert.Throws<IOException>(() => _themes.Install(update, false));
        Assert.Equal("1.0", _themes.List().Last().Version);
        _themes.Install(update, true);
        Assert.Equal(2, _themes.List().Count(t => t.PackageId == pack.Id && t.Version == "1.1"));
        Assert.EndsWith("// two", Scene("example.show.two").WorkerScript);
        Assert.Throws<InvalidDataException>(() => _themes.Remove("secrandom"));
        Assert.Throws<InvalidDataException>(() => _themes.Remove("../example.show"));
        _themes.Remove(pack.Id);
        Assert.False(_themes.IsInstalled(pack.Id));
        Assert.Empty(_themes.List());
        Assert.Empty(_directory.GetFiles());
        Assert.Throws<FileNotFoundException>(() => Scene("example.show.one"));
    }

    [Theory]
    [InlineData("example.show", "secrandom.pack")]
    [InlineData("example.show", "con.pack")]
    [InlineData("example.show", "../escape")]
    [InlineData("example.show.two", "example.show.one")]
    [InlineData("example.show.two", "other.show.two")]
    [InlineData("two.js", "ONE.js")]
    [InlineData("two.js", "../two.js")]
    [InlineData("two.js", "host.html")]
    [InlineData("Two", "\u202eTwo")]
    [InlineData("formatVersion\":1", "formatVersion\":2")]
    public void RejectsInvalidManifests(string from, string to)
    {
        using var stream = Zip(Manifest.Replace(from, to));
        Assert.Throws<InvalidDataException>(() => FullscreenThemeService.Inspect(stream));
    }

    [Fact]
    public void RejectsExtraMissingDuplicateOversizedAndNonUtf8Entries()
    {
        foreach (var bad in new[] { Zip(extra: "../file"), Zip(second: "one.js"), Zip(second: "missing.js"),
                     Zip(script: new byte[256 * 1024 + 1]), Zip(Manifest + new string(' ', 16384)),
                     new MemoryStream(new byte[1024 * 1024 + 1]) })
        {
            using (bad) Assert.Throws<InvalidDataException>(() => FullscreenThemeService.Inspect(bad));
        }
        using var invalid = Zip(script: [0xff, 0xff]);
        Assert.Throws<DecoderFallbackException>(() => FullscreenThemeService.Inspect(invalid));
        File.WriteAllText(Path.Combine(_directory.FullName, "example.broken.sranim"), "broken");
        Assert.Empty(_themes.List());
    }

    [Fact]
    public void OnlyProjectedDisplayTextIsSentAndOnlyTheCandidatePreviewIsCapped()
    {
        var item = new FullscreenResultItem("07\r\nA", "private-subtitle", "private-image")
        {
            RecordId = Guid.NewGuid(), Name = "private-name", Tags = "private-tag", SourceKey = "private-key"
        };
        var items = Enumerable.Repeat(item, 300).ToArray();
        using var file = Zip();
        _themes.Install(FullscreenThemeService.Inspect(file), false);
        var scene = Scene("example.show.one", items);
        Assert.Equal(256, scene.Candidates.Length);
        Assert.All(scene.Candidates, text => Assert.Equal("07 · A", text));
        var data = JsonSerializer.Serialize(scene);
        Assert.DoesNotContain("private-", data);
        Assert.DoesNotContain(item.RecordId.ToString(), data);
        Assert.Equal(300, FullscreenThemeService.DisplayTexts(items).Length);
    }

    [Fact]
    public void ThemeSurvivesConfigRoundTripAndLegacyWheelRemainsGrid()
    {
        var settings = new FullscreenNotificationSettings();
        Assert.Empty(settings.AnimationThemeId);
        Assert.Equal(FullscreenAnimationStyle.Typewriter, settings.AnimationStyle);
        settings.AnimationStyle = FullscreenAnimationStyle.Advanced;
        settings.AnimationThemeId = "example.show.two";
        var options = ConfigServiceBase.JsonOptions;
        var serialized = JsonSerializer.Serialize(settings, options);
        var loaded = JsonSerializer.Deserialize<FullscreenNotificationSettings>(serialized, options)!;
        Assert.Equal(4, (int)loaded.AnimationStyle);
        Assert.Equal(settings.AnimationThemeId, loaded.AnimationThemeId);
        Assert.Equal(FullscreenAnimationStyle.Grid,
            JsonSerializer.Deserialize<FullscreenNotificationSettings>("{\"animation_style\":2}", options)!.AnimationStyle);
    }
}
