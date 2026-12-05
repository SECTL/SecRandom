using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Profiles;
using SecRandom.Shared;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Tests;

/// <summary>
///     Group catalog CRUD over a real profile: naming rules, per-kind isolation, the registered-list ∪ record-value
///     union, rename / delete rewrites, derived record counts, and persistence through the normal per-file save path.
/// </summary>
public sealed class HistoryGroupCatalogTests : IDisposable
{
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "SecRandom", "history-group-catalog-tests", Guid.NewGuid().ToString("N"));

    public HistoryGroupCatalogTests()
    {
        ResetDataRootForTests();
        ConfigureDataRootForTests(_dataRoot);
    }

    [Fact]
    public void TryCreate_RegistersOnlyTheRequestedKind()
    {
        using var provider = CreateProvider();
        var profile = provider.GetRequiredService<IProfileService>();
        var catalog = CreateCatalog(provider);

        Assert.True(catalog.TryCreate(HistoryGroupKind.RollCall, "课堂", out var error), error);
        Assert.Equal(string.Empty, error);

        // 点名与抽奖是两个独立的档案文件、两套独立的候选池，所以组名不跨种类共享：
        // 否则抽奖侧的选择器里会冒出一个「只有点名记录」的空组。
        Assert.True(profile.CurrentStudentHistory!.HistoryGroups.ContainsKey("课堂"));
        Assert.False(profile.CurrentPrizeHistory!.HistoryGroups.ContainsKey("课堂"));
        Assert.Equal(["课堂"], catalog.GetGroupNames(HistoryGroupKind.RollCall));
        Assert.Empty(catalog.GetGroupNames(HistoryGroupKind.Lottery));

        Assert.True(catalog.TryCreate(HistoryGroupKind.Lottery, "课堂", out _));
        Assert.True(profile.CurrentPrizeHistory.HistoryGroups.ContainsKey("课堂"));
        Assert.Equal(["课堂"], catalog.GetGroupNames(HistoryGroupKind.Lottery));
    }

    [Fact]
    public void TryCreate_NormalizesNamesAndRejectsInvalidOnes()
    {
        using var provider = CreateProvider();
        var catalog = CreateCatalog(provider);
        const HistoryGroupKind kind = HistoryGroupKind.RollCall;

        Assert.True(catalog.TryCreate(kind, "  课堂  ", out _));
        Assert.Equal(["课堂"], catalog.GetGroupNames(kind));

        Assert.False(catalog.TryCreate(kind, "课堂", out var duplicateError));
        Assert.Equal(HistoryGroupName.ErrorNameExists, duplicateError);

        Assert.False(catalog.TryCreate(kind, "   ", out var emptyError));
        Assert.Equal(HistoryGroupName.ErrorNameEmpty, emptyError);

        Assert.False(catalog.TryCreate(kind, new string('x', HistoryGroupName.MaxLength + 1), out var longError));
        Assert.Equal(HistoryGroupName.ErrorNameTooLong, longError);

        Assert.True(catalog.TryCreate(kind, new string('x', HistoryGroupName.MaxLength), out _));

        // 课程侧 __break__ 哨兵先例：任何以 __ 包裹的名字都会被导出/日志误读，一律拒绝。
        Assert.False(catalog.TryCreate(kind, "__break__", out var breakError));
        Assert.Equal(HistoryGroupName.ErrorNameReserved, breakError);

        Assert.False(catalog.TryCreate(kind, "__x", out var wrappedError));
        Assert.Equal(HistoryGroupName.ErrorNameReserved, wrappedError);
    }

    [Fact]
    public void GetGroupNames_IsTheOrdinalSortedUnionOfRegisteredAndRecordCarriedNames()
    {
        using var provider = CreateProvider();
        var profile = provider.GetRequiredService<IProfileService>();
        var catalog = CreateCatalog(provider);
        const HistoryGroupKind kind = HistoryGroupKind.RollCall;

        Assert.True(catalog.TryCreate(kind, "beta", out _));
        Assert.True(catalog.TryCreate(kind, "alpha", out _));
        // 记录上带着一个从未登记过的名字（降级版本抹掉清单、或外部编辑过档案）：并集里必须仍然可见。
        profile.RecordStudentHistory([new Student { Name = "Lin", RecordId = Guid.NewGuid() }], DateTime.Now, 1,
            historyGroup: "gamma");

        Assert.Equal(["alpha", "beta", "gamma"], catalog.GetGroupNames(kind));
        // 默认组（空串）永不列出。
        Assert.DoesNotContain(string.Empty, catalog.GetGroupNames(kind));
        // 另一种类看不到点名侧的名字。
        Assert.Empty(catalog.GetGroupNames(HistoryGroupKind.Lottery));
    }

    [Fact]
    public void TryRename_RewritesEveryRecordOfTheGroupAndDropsTheOldName()
    {
        using var provider = CreateProvider();
        var profile = provider.GetRequiredService<IProfileService>();
        var catalog = CreateCatalog(provider);
        const HistoryGroupKind kind = HistoryGroupKind.RollCall;
        var first = new Student { Name = "Ada", RecordId = Guid.NewGuid() };
        var second = new Student { Name = "Bob", RecordId = Guid.NewGuid() };
        profile.RecordStudentHistory([first], DateTime.Now, 1, historyGroup: "旧");
        profile.RecordStudentHistory([second], DateTime.Now, 1, historyGroup: "旧");
        profile.RecordStudentHistory([first], DateTime.Now, 1);

        Assert.True(catalog.TryRename(kind, "旧", "新", out var error), error);

        var items = profile.CurrentStudentHistory!.Students.Values.SelectMany(history => history.Histories).ToArray();
        Assert.Equal(2, items.Count(item => item.HistoryGroup == "新"));
        Assert.DoesNotContain(items, item => item.HistoryGroup == "旧");
        // 默认组的记录不受改名影响。
        Assert.Single(items, item => item.HistoryGroup == string.Empty);
        Assert.Equal(["新"], catalog.GetGroupNames(kind));
        Assert.True(profile.CurrentStudentHistory.HistoryGroups.ContainsKey("新"));
    }

    [Fact]
    public void TryRename_RejectsUnchangedUnknownAndDuplicateTargets()
    {
        using var provider = CreateProvider();
        var catalog = CreateCatalog(provider);
        const HistoryGroupKind kind = HistoryGroupKind.RollCall;
        Assert.True(catalog.TryCreate(kind, "课堂", out _));
        Assert.True(catalog.TryCreate(kind, "抽奖", out _));

        Assert.False(catalog.TryRename(kind, "课堂", "课堂", out var unchangedError));
        Assert.Equal(HistoryGroupName.ErrorNameUnchanged, unchangedError);

        Assert.False(catalog.TryRename(kind, "不存在", "新名", out var missingError));
        Assert.Equal(HistoryGroupName.ErrorNameNotFound, missingError);

        Assert.False(catalog.TryRename(kind, "课堂", "抽奖", out var duplicateError));
        Assert.Equal(HistoryGroupName.ErrorNameExists, duplicateError);
    }

    [Fact]
    public void Delete_MovesTheGroupsRecordsBackToTheDefaultGroupAndKeepsEveryRecord()
    {
        using var provider = CreateProvider();
        var profile = provider.GetRequiredService<IProfileService>();
        var catalog = CreateCatalog(provider);
        const HistoryGroupKind kind = HistoryGroupKind.RollCall;
        var first = new Student { Name = "Ada", RecordId = Guid.NewGuid() };
        var second = new Student { Name = "Bob", RecordId = Guid.NewGuid() };
        profile.RecordStudentHistory([first], DateTime.Now, 1, historyGroup: "旧");
        profile.RecordStudentHistory([second], DateTime.Now, 1, historyGroup: "旧");
        var before = profile.CurrentStudentHistory!.Students.Values.SelectMany(history => history.Histories).Count();

        catalog.Delete(kind, "旧");

        var items = profile.CurrentStudentHistory.Students.Values.SelectMany(history => history.Histories).ToArray();
        // 删除组绝不删除记录：全部落回默认组。
        Assert.Equal(before, items.Length);
        Assert.All(items, item => Assert.Equal(string.Empty, item.HistoryGroup));
        Assert.Empty(catalog.GetGroupNames(kind));
    }

    [Fact]
    public void CountRecords_IsDerivedFromTheRecordsThemselves()
    {
        using var provider = CreateProvider();
        var profile = provider.GetRequiredService<IProfileService>();
        var catalog = CreateCatalog(provider);
        const HistoryGroupKind kind = HistoryGroupKind.RollCall;
        var first = new Student { Name = "Ada", RecordId = Guid.NewGuid() };
        var second = new Student { Name = "Bob", RecordId = Guid.NewGuid() };

        profile.RecordStudentHistory([first], DateTime.Now, 1, historyGroup: "旧");
        profile.RecordStudentHistory([second], DateTime.Now, 1, historyGroup: "旧");
        Assert.Equal(2, catalog.CountRecords(kind, "旧"));

        // 直接追加一条历史（不经过任何登记），计数必须立刻反映——记录数不是被存下来的第二份真相。
        profile.RecordStudentHistory([first], DateTime.Now, 1, historyGroup: "旧");
        Assert.Equal(3, catalog.CountRecords(kind, "旧"));

        profile.RecordStudentHistory([second], DateTime.Now, 1);
        Assert.Equal(1, catalog.CountRecords(kind, string.Empty));
        Assert.Equal(0, catalog.CountRecords(kind, "从未出现"));
    }

    [Fact]
    public void Touch_StampsLastUsedAtAndRegistersAnUnknownInUseGroup()
    {
        using var provider = CreateProvider();
        var profile = provider.GetRequiredService<IProfileService>();
        var catalog = CreateCatalog(provider);
        const HistoryGroupKind kind = HistoryGroupKind.RollCall;
        profile.RecordStudentHistory([new Student { Name = "Lin", RecordId = Guid.NewGuid() }], DateTime.Now, 1,
            historyGroup: "自发");

        catalog.Touch(kind, "自发");

        Assert.True(profile.CurrentStudentHistory!.HistoryGroups.TryGetValue("自发", out var info));
        Assert.NotEqual(DateTime.MinValue, info!.LastUsedAt);

        // 没有任何记录、也没有登记的组不该被 Touch 凭空造出来。
        catalog.Touch(kind, "空名");
        Assert.False(profile.CurrentStudentHistory.HistoryGroups.ContainsKey("空名"));
    }

    [Fact]
    public void LotteryKind_OperatesOnlyOnThePrizeHistory()
    {
        using var provider = CreateProvider();
        var profile = provider.GetRequiredService<IProfileService>();
        var catalog = CreateCatalog(provider);
        var prize = new Prize { Name = "Cup", RecordId = Guid.NewGuid() };
        profile.RecordPrizeHistory([prize], DateTime.Now, 1, historyGroup: "旧");

        Assert.True(catalog.TryRename(HistoryGroupKind.Lottery, "旧", "新", out var error), error);

        var prizeItem = profile.CurrentPrizeHistory!.Prizes.Values.SelectMany(history => history.Histories).Single();
        Assert.Equal("新", prizeItem.HistoryGroup);
        Assert.Equal(["新"], catalog.GetGroupNames(HistoryGroupKind.Lottery));
        // 点名侧完全没被触碰。
        Assert.Empty(catalog.GetGroupNames(HistoryGroupKind.RollCall));
        Assert.Empty(profile.CurrentStudentHistory!.HistoryGroups);
    }

    [Fact]
    public void GroupChanges_SurviveReloadFromDisk()
    {
        using var provider = CreateProvider();
        var profile = provider.GetRequiredService<IProfileService>();
        var catalog = CreateCatalog(provider);
        var student = new Student { Name = "Lin", RecordId = Guid.NewGuid() };
        Assert.True(catalog.TryCreate(HistoryGroupKind.RollCall, "课堂", out _));
        profile.RecordStudentHistory([student], DateTime.Now, 1, historyGroup: "课堂");

        var reloaded = provider.GetRequiredService<IHistoryQueryService>()
            .LoadStudentHistory(profile.StudentHistoryConfig!.Name);

        Assert.NotNull(reloaded);
        Assert.True(reloaded!.HistoryGroups.ContainsKey("课堂"));
        Assert.Equal("课堂", reloaded.Students.Values.SelectMany(history => history.Histories).Single().HistoryGroup);
    }

    // 查看器按班级读历史，那个班级未必是活跃档案：按名成员必须只回答被问的那个档案，
    // 且绝不能为了回答而切换活跃档案（否则正在进行的抽取会看到另一份历史）。
    [Fact]
    public void NamedMembers_AnswerForThatProfileWithoutSwitchingTheActiveOne()
    {
        using var provider = CreateProvider();
        var profile = provider.GetRequiredService<IProfileService>();
        var catalog = CreateCatalog(provider);
        const HistoryGroupKind kind = HistoryGroupKind.RollCall;
        var activeName = profile.StudentHistoryConfig!.Name;
        Assert.True(catalog.TryCreate(kind, "active", out _));
        SeedNamedRollCallHistory(provider, "其他班", ("beta", 2), ("alpha", 1));

        var summaries = catalog.GetGroupSummaries(kind, "其他班");

        // 一次读取同时给出名字与计数，顺序与 GetGroupNames 的 Ordinal 排序一致。
        Assert.Equal([("alpha", 1), ("beta", 2)],
            summaries.Select(summary => (summary.Name, summary.Count)));
        // 活跃档案既没被切换，也没有多出别的班级的组。
        Assert.Equal(activeName, profile.StudentHistoryConfig!.Name);
        Assert.Equal(["active"], catalog.GetGroupNames(kind));
        // 不可用的档案名只会读不到东西，不会抛到查看器里。
        Assert.Empty(catalog.GetGroupSummaries(kind, "bad/name"));
    }

    [Fact]
    public void NamedMutations_TargetOnlyThatProfile()
    {
        using var provider = CreateProvider();
        var profile = provider.GetRequiredService<IProfileService>();
        var catalog = CreateCatalog(provider);
        const HistoryGroupKind kind = HistoryGroupKind.RollCall;
        const string other = "其他班";

        // 这个班只有名单、还没有历史文件：「先建组、后抽取」必须成立，所以按名路径不套 Exists 门禁。
        Assert.True(catalog.TryCreate(kind, other, "课前", out var createError), createError);
        Assert.Equal([("课前", 0)], catalog.GetGroupSummaries(kind, other).Select(s => (s.Name, s.Count)));
        Assert.Empty(profile.CurrentStudentHistory!.HistoryGroups);

        SeedNamedRollCallHistory(provider, other, ("课前", 2));
        Assert.True(catalog.TryRename(kind, other, "课前", "课后", out var renameError), renameError);
        Assert.Equal([("课后", 2)], catalog.GetGroupSummaries(kind, other).Select(s => (s.Name, s.Count)));

        catalog.Delete(kind, other, "课后");
        Assert.Empty(catalog.GetGroupSummaries(kind, other));
        Assert.Empty(profile.CurrentStudentHistory.HistoryGroups);
    }

    public void Dispose()
    {
        ResetDataRootForTests();
        if (Directory.Exists(_dataRoot))
            Directory.Delete(_dataRoot, recursive: true);
    }

    private static IHistoryGroupCatalog CreateCatalog(IServiceProvider provider) =>
        new HistoryGroupCatalog(
            NullLogger<HistoryGroupCatalog>.Instance,
            provider.GetRequiredService<IProfileService>(),
            provider.GetRequiredService<ConfigServiceBase>());

    /// <summary>
    ///     零名单语义下，全新数据目录不会有任何活动档案。这组测试的断言都建立在
    ///     「存在活动档案」的前提上，所以先建一份名单/奖池并显式挂载——与真实应用首次建名单后的状态一致。
    /// </summary>
    private static void AttachActiveProfiles(IServiceProvider provider)
    {
        var manager = provider.GetRequiredService<IProfileCatalogManager>();
        var profile = provider.GetRequiredService<IProfileService>();
        manager.CreateStudentList("active");
        profile.LoadStudentProfile("active", saveCurrent: false);
        manager.CreatePrizeList("active");
        profile.LoadPrizeProfile("active", saveCurrent: false);
    }

    /// <summary>
    ///     Writes a named profile's roll-call history directly through its own config handler, bypassing the
    ///     active-profile path: the named-view tests need a file that exists on disk but is not the active profile.
    /// </summary>
    private static void SeedNamedRollCallHistory(
        IServiceProvider provider,
        string profileName,
        params (string Group, int Count)[] groups)
    {
        var logger = provider.GetRequiredService<ILogger<StudentHistoryConfig>>();
        var config = provider.GetRequiredService<ConfigServiceBase>();
        var handler = new StudentHistoryConfig(profileName, logger, config);

        for (var index = 0; index < groups.Length; index++)
        {
            var (group, count) = groups[index];
            handler.Data.HistoryGroups[group] = new HistoryGroupInfo();
            handler.Data.Students[index.ToString("D", System.Globalization.CultureInfo.InvariantCulture)] =
                new History
                {
                    Histories = [.. Enumerable.Range(0, count).Select(_ => new HistoryItem
                    {
                        RecordId = Guid.NewGuid().ToString("N"),
                        HistoryGroup = group
                    })]
                };
        }

        handler.Save();
    }

    private static ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));
        services.AddCoreRuntimeServices();
        var provider = services.BuildServiceProvider();
        AttachActiveProfiles(provider);
        return provider;
    }

    private static void ConfigureDataRootForTests(string dataRoot)
    {
        GetUtilsMethod("ConfigureDataRoot").Invoke(null, [dataRoot]);
    }

    private static void ResetDataRootForTests()
    {
        GetUtilsMethod("ResetDataRootForTests").Invoke(null, null);
    }

    private static MethodInfo GetUtilsMethod(string name)
    {
        return typeof(Utils).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)
               ?? throw new InvalidOperationException($"Utils.{name} was not found.");
    }
}
