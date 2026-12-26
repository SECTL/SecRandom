using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Platform;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Models.Notification;
using SecRandom.Platforms.Abstractions;
using SecRandom.Shared;

namespace SecRandom.Services.Notification;

internal sealed record FullscreenTheme(string Id, string Name, string Version, string Renderer,
    string Description = "", string? PackageId = null);

/// <summary>只从已安装的动画包读取主题。只读 ZIP，不解压文件或导航到包内页面。</summary>
internal sealed partial class FullscreenThemeService
{
    private const int MaxPackage = 1024 * 1024;
    private const int MaxScript = 256 * 1024;
    private const int MaxManifest = 16 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 8, AllowDuplicateProperties = false
    };
    private readonly ILogger<FullscreenThemeService> _logger;
    private readonly Func<string, string> _asset;
    private readonly string? _directory;
    private string DirectoryPath => _directory ?? Utils.GetDirectoryPath("animations");

    public FullscreenThemeService(ILogger<FullscreenThemeService> logger) : this(logger, null, ReadAsset) { }

    internal FullscreenThemeService(ILogger<FullscreenThemeService> logger, string? directory, Func<string, string> asset)
        => (_logger, _directory, _asset) = (logger, directory, asset);

    private static string ReadAsset(string file)
    {
        using var stream = AssetLoader.Open(new Uri($"avares://SecRandom/Assets/FullscreenThemes/{file}"));
        using var reader = new StreamReader(stream, Utf8);
        return reader.ReadToEnd();
    }

    private sealed record Manifest(int FormatVersion, string CollectionId, FullscreenTheme[] Themes);
    internal sealed record Package(string Id, FullscreenTheme[] Themes, byte[] Bytes,
        IReadOnlyDictionary<string, string> Scripts);

    [GeneratedRegex(@"\A[a-z][a-z0-9-]{0,30}(?:\.[a-z][a-z0-9-]{0,30})+\z")]
    private static partial Regex Identifier();
    [GeneratedRegex(@"\A[a-zA-Z0-9_-]{1,64}\.js\z")]
    private static partial Regex ScriptName();
    [GeneratedRegex(@"\A(?:con|prn|aux|nul|com[0-9]|lpt[0-9])\.")]
    private static partial Regex ReservedName();

    private static bool IsPackageId(string? id) => id is { Length: <= 80 } && Identifier().IsMatch(id)
        && !id.StartsWith("secrandom.", StringComparison.Ordinal) && !ReservedName().IsMatch(id);

    internal static bool IsText(string? text, int limit) => !string.IsNullOrWhiteSpace(text) && text.Length <= limit
        && !text.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);

    private static Manifest ReadManifest(string json)
    {
        var manifest = JsonSerializer.Deserialize<Manifest>(json, Json) ?? throw new InvalidDataException();
        if (manifest.FormatVersion != 1 || manifest.Themes is not { Length: > 0 and <= 12 } ||
            !IsPackageId(manifest.CollectionId))
            throw new InvalidDataException();

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var renderers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var theme in manifest.Themes)
        {
            if (theme is null || theme.Id is not { Length: <= 112 } || !Identifier().IsMatch(theme.Id) ||
                !theme.Id.StartsWith(manifest.CollectionId + ".", StringComparison.Ordinal) ||
                theme.Id.LastIndexOf('.') != manifest.CollectionId.Length || !ids.Add(theme.Id) ||
                !IsText(theme.Name, 60) || !IsText(theme.Version, 24) ||
                theme.Description is not "" && !IsText(theme.Description, 180) ||
                theme.PackageId is not null || theme.Renderer is null || !ScriptName().IsMatch(theme.Renderer) ||
                !renderers.Add(theme.Renderer)) throw new InvalidDataException();
        }
        return manifest;
    }

    private static string ReadEntry(ZipArchive archive, string name, int limit)
    {
        var entry = archive.GetEntry(name) ?? throw new InvalidDataException();
        if (entry.Length < 1 || entry.Length > limit) throw new InvalidDataException();
        using var stream = entry.Open();
        var bytes = new byte[(int)entry.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException();
        var text = Utf8.GetString(bytes).TrimStart('\uFEFF');
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException();
        return text;
    }

    internal static Package Inspect(Stream input)
    {
        using var copy = new MemoryStream();
        Span<byte> buffer = stackalloc byte[8192];
        int count;
        while ((count = input.Read(buffer)) > 0)
        {
            if (copy.Length + count > MaxPackage) throw new InvalidDataException();
            copy.Write(buffer[..count]);
        }
        var bytes = copy.ToArray();
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        if (archive.Entries.Count is < 2 or > 13) throw new InvalidDataException();
        var manifest = ReadManifest(ReadEntry(archive, "manifest.json", MaxManifest));
        if (archive.Entries.Count != manifest.Themes.Length + 1 || archive.Entries.Sum(x => x.Length) > MaxPackage)
            throw new InvalidDataException();
        // 精确匹配全部声明，重复条目、额外文件、目录和相对路径都不可入包。
        var scripts = manifest.Themes.ToDictionary(t => t.Renderer, t => ReadEntry(archive, t.Renderer, MaxScript));
        return new Package(manifest.CollectionId,
            manifest.Themes.Select(t => t with { PackageId = manifest.CollectionId }).ToArray(), bytes, scripts);
    }

    private string PackagePath(string id)
    {
        if (!IsPackageId(id)) throw new InvalidDataException();
        return Path.Combine(DirectoryPath, id + ".sranim");
    }

    internal bool IsInstalled(string id) => File.Exists(PackagePath(id));

    internal void Install(Package package, bool replace)
    {
        var path = PackagePath(package.Id);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(package.Bytes);
                file.Flush(true);
            }
            File.Move(temporary, path, replace);
        }
        finally { File.Delete(temporary); }
    }

    internal void Remove(string id) => File.Delete(PackagePath(id));

    private Package ReadPackage(string id)
    {
        using var stream = File.OpenRead(PackagePath(id));
        var package = Inspect(stream);
        return package.Id == id ? package : throw new InvalidDataException();
    }

    internal IReadOnlyList<FullscreenTheme> List()
    {
        var themes = new List<FullscreenTheme>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(DirectoryPath, "*.sranim").Order(StringComparer.Ordinal))
            {
                try { themes.AddRange(ReadPackage(Path.GetFileNameWithoutExtension(path)).Themes); }
                catch (Exception ex) { _logger.LogWarning(ex, "跳过无效的全屏动画包 {File}", Path.GetFileName(path)); }
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "未能读取全部全屏动画主题"); }
        return themes;
    }

    // 只传投影后的文字。编号、标签等是否显示由 Composer 决定，不从原条目补全。
    internal static string[] DisplayTexts(IEnumerable<FullscreenResultItem> items) =>
        items.Select(item => item.DisplayText.ReplaceLineEndings(" · ")).ToArray();

    internal FullscreenAnimationScene CreateScene(string id, FullscreenPresentationSeed seed,
        string label, string closeHint, string remaining)
    {
        if (id is not { Length: <= 112 } || !Identifier().IsMatch(id)) throw new InvalidDataException();
        var collection = id[..id.LastIndexOf('.')];
        var package = ReadPackage(collection);
        var theme = package.Themes.Single(t => t.Id == id);
        var script = package.Scripts[theme.Renderer];
        return new FullscreenAnimationScene(_asset("host.html"),
            string.Join("\n;\n", _asset("stage.js"), _asset("worker.js"), script),
            id[(collection.Length + 1)..], DisplayTexts(seed.FrozenPool.Take(256)), label, closeHint, remaining);
    }
}
