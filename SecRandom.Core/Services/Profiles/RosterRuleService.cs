using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Models.Orchestration;
using SecRandom.Shared.Abstraction;

namespace SecRandom.Core.Services.Profiles;

/// <summary>同名旧名单可共存。种类标识字段布局，不参与显示名称的解析。</summary>
public readonly record struct DrawListKey(string Name, bool IsPrize)
{
    internal ProfileRosterKind Kind => IsPrize ? ProfileRosterKind.Lottery : ProfileRosterKind.RollCall;
}

/// <summary>新建名单的初始条目。记录身份由本机分配，不接受外部身份或附加设置。</summary>
public sealed record RosterSeedRow(string Name, string? Group = null, int? Count = null, int? Weight = null);

/// <summary>编排由 AlgorithmId 表达；Repeat 始终是离开编排后恢复的普通重复规则。</summary>
public sealed record RosterRules(string AlgorithmId, DrawMode Repeat, int HalfRepeat, FairDrawMode FairMode,
    ClearRecordMode ClearRecord)
{
    // 旧模板需要保留原名单布局。已有名单以 DrawListKey 为准。
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal bool UsePrizeOrchestration { get; init; }
}

/// <summary>编排时保留原采样算法和库存语义。旧闪抽与点名配置有差异时保留到首次显式编辑。</summary>
internal sealed record StoredRosterRules(RosterRules Rules, string SampledAlgorithmId, LotteryDrawType PrizeType,
    bool KeepQuickDrawDefaults = false)
{
    internal static readonly Guid AttachmentId = new("b9e48678-2750-42be-95c9-f2764f813920");
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal RosterSchedule? Schedule { get; init; }

    internal DrawMode Mode => DrawModeCatalog.IsScheduled(Rules.AlgorithmId) ? DrawMode.Orchestrated : Rules.Repeat;
    internal DrawType StudentType => SampledAlgorithmId.Equals("builtin.random", StringComparison.OrdinalIgnoreCase)
        ? DrawType.Random : DrawType.Fair;

    internal static StoredRosterRules FromConfig(MainConfigModel model, bool isPrize)
    {
        var roll = model.RollCallSettings;
        var prize = model.LotterySettings;
        var quick = model.QuickDrawSettings;
        var mode = isPrize ? prize.DrawMode : roll.DrawMode;
        var repeat = DrawModeSelection.ResolveRepeatPolicy(isPrize ? prize : roll);
        var algorithm = isPrize ? prize.AlgorithmId : roll.AlgorithmId;
        if (string.IsNullOrWhiteSpace(algorithm) || algorithm == DrawModeCatalog.OrchestratedOptionId)
            algorithm = isPrize
                ? prize.DrawType == LotteryDrawType.Count ? "builtin.inventory" : "builtin.weighted"
                : roll.DrawType == DrawType.Random ? "builtin.random" : "builtin.fair";
        // 旧版尚未支持插件时只有 DrawType，反序列化时 AlgorithmId 可能仍是构造器默认值。
        if (isPrize && algorithm is "builtin.inventory" or "builtin.weighted")
            algorithm = prize.DrawType == LotteryDrawType.Count ? "builtin.inventory" : "builtin.weighted";
        var rules = new RosterRules(mode == DrawMode.Orchestrated ? DrawModeCatalog.OrchestratedOptionId : algorithm, repeat,
            Math.Max(1, isPrize ? prize.HalfRepeat : roll.HalfRepeat), model.FairDrawSettings.Mode,
            isPrize ? prize.ClearRecord : roll.ClearRecord);
        return new StoredRosterRules(rules, algorithm, prize.DrawType,
            !isPrize && (quick.DrawMode != roll.DrawMode || quick.HalfRepeat != roll.HalfRepeat ||
                         quick.AlgorithmId != roll.AlgorithmId || quick.SampledDrawMode != roll.SampledDrawMode));
    }

    internal StoredRosterRules Edit(RosterRules rules, bool isPrize)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentException.ThrowIfNullOrWhiteSpace(rules.AlgorithmId);
        if (rules.Repeat is not (DrawMode.Repeat or DrawMode.NoRepeat or DrawMode.HalfRepeat) ||
            rules.HalfRepeat < 1 || !Enum.IsDefined(rules.FairMode) || !Enum.IsDefined(rules.ClearRecord))
            throw new ArgumentOutOfRangeException(nameof(rules));
        var algorithm = DrawModeCatalog.IsScheduled(rules.AlgorithmId) ? SampledAlgorithmId : rules.AlgorithmId;
        if (isPrize ? algorithm is "builtin.fair" or "builtin.random" : algorithm is "builtin.inventory" or "builtin.weighted")
            throw new ArgumentException("抽取算法与名单不兼容。", nameof(rules));
        return new StoredRosterRules(rules, algorithm, algorithm switch
        {
            "builtin.inventory" => LotteryDrawType.Count,
            "builtin.weighted" => LotteryDrawType.Pan,
            _ => PrizeType
        })
        {
            Schedule = Schedule ?? (DrawModeCatalog.IsScheduled(rules.AlgorithmId) &&
                rules.AlgorithmId != DrawModeCatalog.OrchestratedOptionId ? RosterSchedule.Empty() : null)
        };
    }
}

/// <summary>规则是名单级附加设置，随名单重命名、删除、版本还原和数据库备份。</summary>
public sealed class RosterRuleService(MainConfigHandler config, IProfileService profiles,
    IProfileCatalogManager catalog, ILogger<RosterRuleService> logger)
{
    internal RosterSchedule? GetSchedule(DrawListKey key) => Read(key)?.Schedule?.Copy();

    internal void SaveSchedule(DrawListKey key, string method, RosterSchedule draft)
    {
        var current = Read(key) ?? throw new InvalidOperationException("名单不存在");
        if (current.Rules.AlgorithmId != method || !DrawModeCatalog.IsScheduled(method) ||
            current.Schedule?.Id != draft.Id || draft.RoundCount is < 1 or > OrchestrationProfile.MaxRounds)
            throw new InvalidOperationException("名单规则已更改");
        Persist(key, current with { Schedule = draft.Copy() });
    }

    public RosterRules GetDefaults(bool isPrize) => StoredRosterRules.FromConfig(config.Data, isPrize).Rules;

    // 只用于新建；切勿把模板当作旧名单缺少附加设置时的运行规则。
    public RosterRules GetNewListDefaults()
    {
        var defaults = config.Data.NewListDefaults ?? GetDefaults(false);
        return defaults.AlgorithmId == DrawModeCatalog.OrchestratedOptionId
            ? defaults with { AlgorithmId = DrawModeCatalog.OrderId } : defaults;
    }

    public RosterRules Get(DrawListKey key) => Read(key)?.Rules ?? GetDefaults(key.IsPrize);

    public IDisposable Use(DrawListKey key) => config.Data.UseDrawRules(key.IsPrize, Read(key));

    /// <summary>在 Use 作用域内未找到可用编排时调用。点名与闪抽各自恢复编排前的重复规则。</summary>
    public IDisposable UseSampledFallback(DrawListKey key) => config.Data.UseSampledFallback(key.IsPrize);

    /// <summary>首个名单版本已含自定义规则，创建失败不留下空壳。</summary>
    public bool Create(DrawListKey key, RosterRules rules) => Create(key, rules, []);

    public bool Create(DrawListKey key, RosterRules rules, IReadOnlyList<RosterSeedRow> rows) =>
        Create(key, rules, rows, key.IsPrize);

    // 市场副本按模板校验来源字段，再按用户选定的抽取方式创建名单。
    internal bool Create(DrawListKey key, RosterRules rules, IReadOnlyList<RosterSeedRow> rows, bool sourceIsPrize)
    {
        if (rows.Any(row => string.IsNullOrWhiteSpace(row.Name) || row.Count is <= 0 || row.Weight is <= 0 ||
                (sourceIsPrize ? row.Group != null : row.Count != null || row.Weight != null)))
            return false;
        if (!RosterSelection.IsUsable(key.Name))
            return false;
        key = key with { Name = key.Name.Trim() };
        if (!ProfileConfigBase.IsValidProfileName(key.Name) || RosterSelection.IsNone(key.Name) ||
            (key.IsPrize ? catalog.PrizeListExists(key.Name) : catalog.StudentListExists(key.Name)))
            return false;
        var stored = StoredRosterRules.FromConfig(config.Data, key.IsPrize).Edit(rules, key.IsPrize);
        if (!ProfileRosterDatabase.CreateWithRules(key, stored, rows, logger)) return false;
        RosterOrder.Append(catalog, config.Data, key);
        return true;
    }

    /// <summary>字段布局由算法决定，旧协议仍根据存储位置选择证明通道。</summary>
    public bool ChangeLayout(DrawListKey from, DrawListKey to, RosterRules rules) =>
        catalog is ProfileCatalogManager manager &&
        manager.MoveLayout(from, to, (StoredRosterRules.FromConfig(config.Data, to.IsPrize) with
        {
            Schedule = Read(from)?.Schedule
        }).Edit(rules, to.IsPrize));

    public void Save(DrawListKey key, RosterRules rules)
    {
        if (!RosterSelection.IsUsable(key.Name))
            throw new ArgumentException("请选择实际名单。", nameof(key));
        var stored = (Read(key) ?? StoredRosterRules.FromConfig(config.Data, key.IsPrize)).Edit(rules, key.IsPrize);
        Persist(key, stored);
    }

    private void Persist(DrawListKey key, StoredRosterRules stored)
    {
        ProfileRosterDatabase.UpdateRules(key, stored, logger);
        if (ActiveSettings(key) is { } settings)
            settings[StoredRosterRules.AttachmentId] = stored;
    }

    private Dictionary<Guid, object?>? ActiveSettings(DrawListKey key) => key.IsPrize
        ? profiles.CurrentPrizeList is { } p && p.Name == key.Name ? p.AttachedObjects : null
        : profiles.CurrentStudentList is { } s && s.Name == key.Name ? s.AttachedObjects : null;

    private StoredRosterRules? Read(DrawListKey key)
    {
        if (!RosterSelection.IsUsable(key.Name) || !ProfileConfigBase.IsValidProfileName(key.Name))
            return null;
        try
        {
            var value = ActiveSettings(key) is { } active
                ? active.GetValueOrDefault(StoredRosterRules.AttachmentId)
                : ProfileRosterDatabase.ReadRules(key);
            var stored = value switch
            {
                StoredRosterRules record => record,
                JsonElement element => element.Deserialize<StoredRosterRules>(ConfigServiceBase.JsonOptions),
                _ => null
            };
            if (stored?.Rules is null || string.IsNullOrWhiteSpace(stored.SampledAlgorithmId))
                return null;
            return stored.Edit(stored.Rules, key.IsPrize) with { KeepQuickDrawDefaults = stored.KeepQuickDrawDefaults };
        }
        catch (Exception error) when (error is JsonException or ArgumentException or SqliteException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "名单规则不可用，本次沿用原抽取设置，未修改原数据。");
            return null;
        }
    }
}
