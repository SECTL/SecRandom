using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SecRandom.Core.Tests;

/// <summary>检查界面短文案、各语言的资源键和格式占位符。</summary>
public sealed class LocalizationHygieneTests
{
    // 保留文件扩展名、域名、版本号、数字格式和进度省略号。
    internal static readonly Regex FullStop = new(@"[。．]|(?<!\.)\.(?=\s|$|[”」』）)])");
    private static readonly Regex Placeholder = new(@"(?<!\{)\{(?:\d+|[a-zA-Z_]\w*)(?:[,:][^{}]+)?\}(?!\})");

    private static readonly string[] AddedKeyPrefixes = ["RD_", "MA_"];

    private static readonly string[] AddedExtraKeys = ["N_RemoteDraw", "P_RemoteDraw"];

    [Fact]
    public void 界面简介不使用句号且短文案不带句末标点()
    {
        var failures = new List<string>();
        foreach (var file in ResxFiles())
        {
            foreach (var (key, value) in Entries(file))
            {
                var text = value.TrimEnd();
                if (FullStop.IsMatch(text) ||
                    (!key.EndsWith("_D", StringComparison.Ordinal) && text.Length > 0 && "！!？?".Contains(text[^1])))
                    failures.Add($"{RelativePath(file)} :: {key} = {value}");
            }
        }

        Assert.Empty(failures);
    }

    [Theory]
    [InlineData("介绍。还有下一步", true)]
    [InlineData("使用できます。", true)]
    [InlineData("Choose a list. Then draw", true)]
    [InlineData("Ready.", true)]
    [InlineData("Import .xlsx or .csv from example.org", false)]
    [InlineData("SecRandom.exe v3.3.0 ({0:0.##})...", false)]
    public void 只识别用作句号的点(string text, bool expected) => Assert.Equal(expected, FullStop.IsMatch(text));

    [Fact]
    public void 所有资源组的三语键和占位符一致()
    {
        var files = ResxFiles().ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(files);
        foreach (var file in files.Where(file => CultureOf(file) == "zh-CN").ToArray())
        {
            var source = Entries(file).ToDictionary();
            Assert.NotEmpty(source);
            foreach (var suffix in new[] { "", ".en-US", ".ja-JP" })
            {
                var path = Path.ChangeExtension(file, null) + suffix + ".resx";
                Assert.True(files.Remove(path), $"缺少语言文件 {RelativePath(path)}");
                var translated = Entries(path).ToDictionary();
                Assert.Equal(source.Keys.Order(StringComparer.Ordinal), translated.Keys.Order(StringComparer.Ordinal));
                foreach (var (key, value) in translated)
                {
                    Assert.False(string.IsNullOrWhiteSpace(value), $"{RelativePath(path)} :: {key} 为空");
                    Assert.True(Arguments(source[key]).SequenceEqual(Arguments(value)),
                        $"{RelativePath(path)} :: {key} 占位符不一致");
                }
            }
        }
        Assert.Empty(files);

        static IEnumerable<string> Arguments(string value) =>
            Placeholder.Matches(value).Select(match => match.Value).Order(StringComparer.Ordinal);
    }

    [Fact]
    public void 移动端新增键三语齐全且不是照抄中文()
    {
        var zh = Entries(Path.Combine(LangsRoot, "Mobile", "Resources.resx")).ToDictionary();
        var en = Entries(Path.Combine(LangsRoot, "Mobile", "Resources.en-US.resx")).ToDictionary();
        var ja = Entries(Path.Combine(LangsRoot, "Mobile", "Resources.ja-JP.resx")).ToDictionary();
        var designer = File.ReadAllText(Path.Combine(LangsRoot, "Mobile", "Resources.Designer.cs"));

        var added = zh.Keys
            .Where(key => AddedKeyPrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal))
                          || AddedExtraKeys.Contains(key, StringComparer.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(added.Length > 20, $"新增键只有 {added.Length} 个，键名前缀可能写错了");

        var failures = new List<string>();
        foreach (var key in added)
        {
            if (!en.ContainsKey(key))
                failures.Add($"{key}: 缺少 en-US");
            if (!ja.ContainsKey(key))
                failures.Add($"{key}: 缺少 ja-JP");
            if (!designer.Contains($"public static string {key} =>", StringComparison.Ordinal))
                failures.Add($"{key}: Resources.Designer.cs 里没有对应属性");

            if (en.TryGetValue(key, out var english) && string.IsNullOrWhiteSpace(english))
                failures.Add($"{key}: en-US 是空的");
            if (ja.TryGetValue(key, out var japanese) && string.IsNullOrWhiteSpace(japanese))
                failures.Add($"{key}: ja-JP 是空的");

            // 防"假翻译"：英文/日文与中文逐字相同，多半是没翻。
            if (en.TryGetValue(key, out var identical) && identical == zh[key])
                failures.Add($"{key}: en-US 与中文逐字相同（{identical}）");
            if (ja.TryGetValue(key, out var same) && same == zh[key])
                failures.Add($"{key}: ja-JP 与中文逐字相同（{same}）");
        }

        Assert.True(
            failures.Count == 0,
            $"新增键的三语/生成器问题（{failures.Count} 处）：{Environment.NewLine}"
            + string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void 文案库AI区块四键三语齐全并有生成器属性()
    {
        string directory = Path.Combine(LangsRoot, "SettingsPages", "Notification", "Texts");
        var zh = Entries(Path.Combine(directory, "Resources.resx")).ToDictionary();
        var en = Entries(Path.Combine(directory, "Resources.en-US.resx")).ToDictionary();
        var ja = Entries(Path.Combine(directory, "Resources.ja-JP.resx")).ToDictionary();
        var designer = File.ReadAllText(Path.Combine(directory, "Resources.Designer.cs"));
        string[] keys = ["M_JsonAiTitle", "M_JsonAiHint", "C_JsonAiCopy", "M_JsonAiCopied"];

        foreach (var key in keys)
        {
            Assert.True(zh.ContainsKey(key), $"Resources.resx 缺少 {key}");
            Assert.True(en.ContainsKey(key), $"Resources.en-US.resx 缺少 {key}");
            Assert.True(ja.ContainsKey(key), $"Resources.ja-JP.resx 缺少 {key}");
            Assert.Contains($"public static string {key} ", designer, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(zh[key]), $"{key} 的中文值为空");
            Assert.False(string.IsNullOrWhiteSpace(en[key]), $"{key} 的英文值为空");
            Assert.False(string.IsNullOrWhiteSpace(ja[key]), $"{key} 的日文值为空");
        }

        // 提示词正文是代码里的英文常量，不再占用 resx；这里只守住界面上的四个键。
        Assert.False(zh.ContainsKey("M_JsonAiPrompt"), "M_JsonAiPrompt 已移入代码，resx 不应再保留");
        Assert.False(en.ContainsKey("M_JsonAiPrompt"), "M_JsonAiPrompt 已移入代码，resx 不应再保留");
        Assert.False(ja.ContainsKey("M_JsonAiPrompt"), "M_JsonAiPrompt 已移入代码，resx 不应再保留");
    }

    /// <summary>语言标签：文件名带 <c>.en-US.</c>/<c>.ja-JP.</c>，其余文件的中文基资源视作 zh-CN。</summary>
    private static string CultureOf(string path) =>
        Path.GetFileName(path).Contains(".en-US.", StringComparison.OrdinalIgnoreCase) ? "en-US"
        : Path.GetFileName(path).Contains(".ja-JP.", StringComparison.OrdinalIgnoreCase) ? "ja-JP"
        : "zh-CN";

    private static IEnumerable<(string Key, string Value)> Entries(string path) =>
        XDocument.Load(path).Root!.Elements("data")
            .Select(element => (
                Key: element.Attribute("name")?.Value ?? string.Empty,
                Value: element.Element("value")?.Value ?? string.Empty))
            .Where(entry => entry.Key.Length > 0);

    private static IEnumerable<string> ResxFiles() =>
        new[] { LangsRoot, Path.Combine(RepositoryRoot, "SecRandom.Core", "Langs") }
            .SelectMany(root => Directory.EnumerateFiles(root, "*.resx", SearchOption.AllDirectories));

    private static string RelativePath(string path) => Path.GetRelativePath(RepositoryRoot, path);

    private static string LangsRoot => Path.Combine(RepositoryRoot, "SecRandom", "Langs");

    private static string RepositoryRoot { get; } =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
}

/// <summary>把 <c>(Key, Value)</c> 序列转成字典，便于三语对照。</summary>
internal static class LocalizationEntryExtensions
{
    public static Dictionary<string, string> ToDictionary(this IEnumerable<(string Key, string Value)> entries) =>
        entries.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
}
