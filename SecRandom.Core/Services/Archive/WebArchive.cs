using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using Avalonia.Media;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models;
using SecRandom.Core.Services.Profiles;

namespace SecRandom.Core.Services.Archive;

// The Web document has its own schema. Never deserialize it as MainConfigModel or trust it as a v3 ZIP.
internal sealed record WebArchive(string Format, WebState State, WebRound[]? History = null)
{
    internal const string Settings = "SecRandom-Web/settings/1";
    internal const string All = "SecRandom-Web/1";
    internal const string Entry = "web/backup.json";
    internal const int MaxBytes = 32 * 1024 * 1024;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        NumberHandling = JsonNumberHandling.Strict,
        PropertyNameCaseInsensitive = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    internal static WebArchive Read(string path, bool all)
    {
        using var stream = File.OpenRead(path);
        WebArchive data;
        try
        {
            data = JsonSerializer.Deserialize<WebArchive>(stream, Json) ?? throw new InvalidDataException();
        }
        catch (JsonException) when (all)
        {
            stream.Position = 0;
            data = ReadLegacyBackup(stream);
        }
        data.Validate(all);
        return data;
    }

    // Web 0.2 shared the member and stock counters. Match the upgrade in SecRandom-Web/src/core/model.ts.
    private static WebArchive ReadLegacyBackup(Stream stream)
    {
        if (JsonNode.Parse(stream) is not JsonObject root || root["format"]?.ToString() != All ||
            root["state"] is not JsonObject state || state["lists"] is not JsonArray lists || lists.Count > 200)
            throw new InvalidDataException();
        if (!state.ContainsKey("defaultMethod"))
            state["defaultMethod"] = state["defaultFair"]?.GetValue<bool>() == true ? "fair" : "random";
        foreach (var node in lists)
        {
            if (node is not JsonObject list || list.ContainsKey("method")) continue;
            if (list["fair"] is not JsonValue flag || !flag.TryGetValue<bool>(out var fair) ||
                list["items"] is not JsonArray items || items.Count > 5000) throw new InvalidDataException();
            switch (list["kind"]?.ToString())
            {
                case "people":
                    list["method"] = fair ? "fair" : "random";
                    break;
                case "prizes":
                    var method = list["lottery"]?.ToString() ?? "stock";
                    if (method is not ("stock" or "weighted")) throw new InvalidDataException();
                    list["method"] = method;
                    foreach (var item in items.OfType<JsonObject>())
                    {
                        item["stockRound"] = item["round"]?.DeepClone();
                        item["round"] = 0;
                    }
                    break;
                default: throw new InvalidDataException();
            }
        }
        return root.Deserialize<WebArchive>(Json) ?? throw new InvalidDataException();
    }

    internal void Validate(bool all)
    {
        var s = State;
        var range = s.Range;
        if (Format != (all ? All : Settings) || s.Theme is not ("auto" or "light" or "dark") ||
            s.Lang is not ("zh" or "en" or "ja") || !WebState.Colors.ContainsKey(s.Accent) ||
            !WebState.ValidRule(s.DefaultMethod, s.DefaultRepeat) || range.Start < -9999999 || range.End > 9999999 ||
            range.Start > range.End || range.End - range.Start >= 10000)
            throw new InvalidDataException();
        if (!all)
        {
            if (s.Lists != null || History != null || s.Current != null || range.Used != null) throw new InvalidDataException();
            return;
        }
        if (s.Lists is not { Length: <= 200 } || s.Current == null || History == null || range.Used == null ||
            range.Used.Length > 10000 || range.Used.Any(n => n < range.Start || n > range.End) ||
            range.Used.Distinct().Count() != range.Used.Length) throw new InvalidDataException();
        var ids = new HashSet<Guid>();
        foreach (var list in s.Lists)
        {
            if (list == null || list.Id == Guid.Empty || !ids.Add(list.Id) || !Label(list.Name) ||
                !WebState.ValidRule(list.Method, list.Repeat) || list.Items.Length is < 1 or > 5000)
                throw new InvalidDataException();
            var members = new HashSet<Guid>();
            foreach (var m in list.Items)
                if (m == null || !members.Add(m.Id) || !Identity(m.Id, m.Name, m.Code) ||
                    m.Group.Length > 80 || m.Gender.Length > 80 || m.Tags.Length > 1000 || !double.IsFinite(m.Weight) ||
                    m.Stock is < 0 or > 100000 || !Count(m.Hits) || !Count(m.Round) || !Count(m.StockRound) || !Count(m.WeightedRound))
                    throw new InvalidDataException();
        }
        if (s.Current != "numbers" && (!Guid.TryParseExact(s.Current, "D", out var id) || !ids.Contains(id)))
            throw new InvalidDataException();
        var rounds = new HashSet<Guid>();
        foreach (var round in History)
            if (round == null || round.Id == Guid.Empty || !rounds.Add(round.Id) || round.ListId == Guid.Empty ||
                !Label(round.Title) || round.Time is < 0 or > 253402300799999 || round.Picks.Length is < 1 or > 100 ||
                round.Picks.Any(p => p == null || !Identity(p.Id, p.Name, p.Code))) throw new InvalidDataException();
    }

    private static bool Count(int n) => n is >= 0 and <= 1000000000;
    private static bool Label(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 100;
    private static bool Identity(Guid id, string name, string code) => id != Guid.Empty && name.Length <= 100 &&
        code.Length <= 80 && (!string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(code));
}

internal sealed record WebRange(int Start, int End, bool Repeat, int[]? Used = null);
internal sealed record WebState(string Theme, string Lang, bool Animate, bool ShowCode, WebRange Range,
    string DefaultMethod, string DefaultRepeat = "once", string Accent = "blue", WebList[]? Lists = null, string? Current = null)
{
    internal static readonly Dictionary<string, Color> Colors = new()
    {
        ["blue"] = Color.Parse("#0078d4"), ["teal"] = Color.Parse("#00786b"), ["violet"] = Color.Parse("#6b4bb8"),
        ["rose"] = Color.Parse("#b53065"), ["amber"] = Color.Parse("#a75404")
    };

    internal static bool ValidRule(string method, string repeat) =>
        method is "random" or "fair" or "stock" or "weighted" && repeat is "once" or "twice" or "always";

    internal static string Method(RosterRules rules, bool stock) => rules.AlgorithmId switch
    {
        "builtin.inventory" => "stock", "builtin.weighted" => "weighted", "builtin.fair" => "fair",
        _ => stock ? "stock" : "random"
    };

    internal static string Repeat(RosterRules rules) => rules.Repeat switch
    {
        DrawMode.Repeat => "always", DrawMode.HalfRepeat when rules.HalfRepeat >= 2 => "twice", _ => "once"
    };

    internal static StoredRosterRules Rules(MainConfigModel config, string method, string repeat)
    {
        var prize = method is "stock" or "weighted";
        var defaults = StoredRosterRules.FromConfig(config, prize);
        return defaults.Edit(defaults.Rules with
        {
            AlgorithmId = method == "stock" ? "builtin.inventory" : "builtin." + method,
            Repeat = repeat switch { "always" => DrawMode.Repeat, "twice" => DrawMode.HalfRepeat, _ => DrawMode.NoRepeat },
            HalfRepeat = 2
        }, prize);
    }

    internal static WebState From(MainConfigModel config)
    {
        var draw = config.DefaultDrawSettings;
        var numbers = config.RandomNumberSettings;
        var rules = config.NewListDefaults ?? StoredRosterRules.FromConfig(config, false).Rules;
        return new WebState(config.Appearance.Theme.ToString().ToLowerInvariant(),
            config.Basic.Language switch { LanguageMode.Japanese => "ja", LanguageMode.English => "en", _ => "zh" },
            draw.Animation != AnimationMode.NoAnimation, draw.DisplayFormat != DisplayFormatMode.Name,
            new WebRange(numbers.RollCallRangeStart, numbers.RollCallRangeEnd, config.RollCallSettings.DrawMode == DrawMode.Repeat),
            Method(rules, rules.UsePrizeOrchestration), Repeat(rules),
            Colors.FirstOrDefault(pair => pair.Value == config.Appearance.ThemeColor).Key ?? "blue");
    }

    internal void Apply(MainConfigModel config)
    {
        config.Basic.Language = Lang switch { "ja" => LanguageMode.Japanese, "en" => LanguageMode.English, _ => LanguageMode.ChineseSimplified };
        config.Appearance.Theme = Theme switch { "light" => ThemeMode.Light, "dark" => ThemeMode.Dark, _ => ThemeMode.Auto };
        config.Appearance.ThemeColorMode = ThemeColorMode.Custom;
        config.Appearance.ThemeColor = Colors[Accent];
        config.DefaultDrawSettings.Animation = Animate ? AnimationMode.AutoPlay : AnimationMode.NoAnimation;
        config.DefaultDrawSettings.DisplayFormat = ShowCode ? DisplayFormatMode.Both : DisplayFormatMode.Name;
        config.NewListDefaults = Rules(config, DefaultMethod, DefaultRepeat).Rules;
        if (!RosterSelection.IsValidRange(Range.Start, Range.End)) return;
        config.RandomNumberSettings.RollCallRangeStart = Range.Start;
        config.RandomNumberSettings.RollCallRangeEnd = Range.End;
        if (config.RollCallSettings.DrawMode != DrawMode.Orchestrated)
            config.RollCallSettings.DrawMode = Range.Repeat ? DrawMode.Repeat : DrawMode.NoRepeat;
    }
}

internal sealed record WebList(Guid Id, string Name, string Method, string Repeat, WebMember[] Items);
internal sealed record WebMember(Guid Id, string Name, string Code, string Gender, string Group, int Stock,
    int Hits, int Round, bool Enabled = true, string Tags = "", double Weight = 1, int WeightedRound = 0, int StockRound = 0);
internal sealed record WebRound(Guid Id, Guid ListId, string Title, long Time, WebPick[] Picks);
internal sealed record WebPick(Guid Id, string Name, string Code);
