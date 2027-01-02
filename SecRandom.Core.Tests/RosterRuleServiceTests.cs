using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Verification;
using SecRandom.Core.Models.Orchestration;
using SecRandom.Core.Services.Orchestration;
using SecRandom.Core.Services.Stats;
using SecRandom.Core.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Profiles;
using SecRandom.Core.Tests.DataRoot;
using SecRandom.Shared;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Tests;

public sealed class RosterRuleServiceTests : IDisposable
{
    private readonly DataRootTestEnvironment _root = new();
    private static readonly DrawListKey People = new("同名", false);
    private static readonly DrawListKey Items = new("同名", true);
    private static readonly RosterRules Random = new("builtin.random", DrawMode.HalfRepeat, 3,
        FairDrawMode.RandomFirst, ClearRecordMode.Cleared);

    public RosterRuleServiceTests()
    {
        DataRootMethod("ResetDataRootForTests").Invoke(null, null);
        DataRootMethod("ConfigureDataRoot").Invoke(null, [_root.Root]);
    }

    [Fact]
    public void SharedOrderSurvivesRestartAndTracksRosterKeysAcrossCatalogChanges()
    {
        var tail = new DrawListKey("A", false);
        using (var provider = Provider())
        {
            var config = provider.GetRequiredService<MainConfigHandler>().Data;
            var rules = provider.GetRequiredService<RosterRuleService>();
            var catalog = provider.GetRequiredService<IProfileCatalogManager>();
            Assert.True(rules.Create(People, Random));
            Assert.True(catalog.CreatePrizeList(Items.Name));
            Assert.True(catalog.ReplaceStudents(tail.Name, [new Student { Name = "甲" }]));
            Assert.Equal(new[] { People, Items, tail }, config.DrawListOrder);
            config.DrawListOrder = [Items, Items, new("missing", false), new(RosterSelection.None, false), People];
            Assert.Equal(new[] { Items, People, tail }, RosterOrder.Load(catalog, config));
            var saved = config.DrawListOrder;
            RosterOrder.Load(catalog, config);
            Assert.Same(saved, config.DrawListOrder);
            Assert.Null(config.DefaultDrawList);
        }

        using var restarted = Provider();
        var restored = restarted.GetRequiredService<MainConfigHandler>().Data;
        var lists = restarted.GetRequiredService<IProfileCatalogManager>();
        Assert.Equal(new[] { Items, People, tail }, restored.DrawListOrder);
        var renamed = People with { Name = "renamed" };
        Assert.True(lists.RenameStudentList(People.Name, renamed.Name));
        Assert.Equal(new[] { Items, renamed, tail }, restored.DrawListOrder);
        var stock = renamed with { IsPrize = true };
        Assert.True(restarted.GetRequiredService<RosterRuleService>().ChangeLayout(renamed, stock,
            Random with { AlgorithmId = "builtin.weighted" }));
        Assert.Equal(new[] { Items, stock, tail }, restored.DrawListOrder);
        Assert.True(lists.DeletePrizeList(Items.Name, false));
        Assert.Equal(new[] { stock, tail }, restored.DrawListOrder);
        Assert.True(lists.CreatePrizeList(Items.Name));
        Assert.Equal(new[] { stock, tail, Items }, restored.DrawListOrder);
    }

    [Fact]
    public void FirstEditKeepsExistingOrderAndAnUnreadableStoreDoesNotPruneIt()
    {
        using var provider = Provider();
        var catalog = provider.GetRequiredService<IProfileCatalogManager>();
        var config = provider.GetRequiredService<MainConfigHandler>().Data;
        var a = new DrawListKey("A", false);
        var b = new DrawListKey("B", false);
        Assert.True(catalog.CreateStudentList(b.Name));
        Assert.True(catalog.CreateStudentList(a.Name));
        config.DrawListOrder = [];
        Assert.True(catalog.ReplaceStudents(a.Name, [new Student { Name = "Alice" }]));
        Assert.Equal(new[] { a, b }, config.DrawListOrder);

        config.DrawListOrder = [b, Items, a];
        var path = ProfileRosterPaths.DatabasePath(ProfileRosterKind.Lottery);
        File.WriteAllText(path, "unreadable");
        Assert.Empty(RosterOrder.Load(catalog, config));
        Assert.Equal(new[] { b, Items, a }, config.DrawListOrder);
    }

    [Fact]
    public void MarketCopiesPreserveRowsAndRulesInOneVersionWithoutOverwriting()
    {
        using var provider = Provider();
        var service = provider.GetRequiredService<RosterRuleService>();
        var catalog = provider.GetRequiredService<IProfileCatalogManager>();
        RosterSeedRow[] rows = [new("甲", "A"), new("乙", "B")];
        Assert.False(service.Create(People, Random, [rows[0], new(" ")]));
        Assert.False(catalog.StudentListExists(People.Name));
        Assert.True(service.Create(People, Random, rows));
        Assert.False(service.Create(People, Random, [new("丙")]));
        Assert.Equal(Random, service.Get(People));
        Assert.Equal(RosterChangeSource.Import, Assert.Single(catalog.GetStudentListVersions(People.Name)).Source);
        var first = catalog.LoadStudentList(People.Name)!.Students;
        Assert.Equal(new[] { ("甲", "A"), ("乙", "B") }, first.Select(row => (row.Name, row.Group)));
        var copy = People with { Name = "副本" };
        Assert.True(service.Create(copy, Random, rows));
        var ids = first.Concat(catalog.LoadStudentList(copy.Name)!.Students).Select(row => row.RecordId).ToArray();
        Assert.DoesNotContain(Guid.Empty, ids);
        Assert.Equal(4, ids.Distinct().Count());

        var stock = Random with { AlgorithmId = "builtin.inventory", Repeat = DrawMode.Repeat, HalfRepeat = 1 };
        Assert.False(service.Create(Items, stock, rows));
        Assert.True(service.Create(Items, stock, [new("分组签", Count: 4)]));
        Assert.Equal(4, Assert.Single(catalog.LoadPrizeList(Items.Name)!.Prizes).Count);
        Assert.Equal(RosterChangeSource.Import, Assert.Single(catalog.GetPrizeListVersions(Items.Name)).Source);
        var rewards = Items with { Name = "奖励" };
        Assert.True(service.Create(rewards, stock with { AlgorithmId = "builtin.weighted" }, [new("书", Weight: 5)]));
        Assert.Equal(5, Assert.Single(catalog.LoadPrizeList(rewards.Name)!.Prizes).Weight);
    }

    [Fact]
    public void TemplateCopiesKeepHiddenFieldsThroughEditsAndUseTheChosenLotteryRules()
    {
        using var provider = Provider();
        var service = provider.GetRequiredService<RosterRuleService>();
        var catalog = provider.GetRequiredService<IProfileCatalogManager>();
        var config = provider.GetRequiredService<MainConfigHandler>().Data;
        var stock = Random with { AlgorithmId = "builtin.inventory" };
        var weighted = Random with { AlgorithmId = "builtin.weighted" };
        Assert.False(service.Create(Items, stock, [new("甲", "A", Count: 2)], sourceIsPrize: false));
        Assert.True(service.Create(Items, stock, [new("甲", "A")], sourceIsPrize: false));
        Assert.False(service.Create(Items, stock, [new("乙", "B")], sourceIsPrize: false));
        Assert.Equal(RosterChangeSource.Import, Assert.Single(catalog.GetPrizeListVersions(Items.Name)).Source);
        using (service.Use(Items))
            Assert.Equal(LotteryDrawType.Count, config.EffectiveLotterySettings.DrawType);
        var prizes = catalog.LoadPrizeList(Items.Name)!;
        var prize = Assert.Single(prizes.Prizes);
        Assert.Equal((1, 1d), (prize.Count, prize.Weight));
        prize.Count = 6;
        Assert.True(catalog.SavePrizeList(prizes));
        service.Save(Items, weighted);
        using (service.Use(Items))
            Assert.Equal(LotteryDrawType.Pan, config.EffectiveLotterySettings.DrawType);
        Assert.True(service.ChangeLayout(Items, People, Random));
        var student = Assert.Single(catalog.LoadStudentList(People.Name)!.Students);
        Assert.Equal((prize.RecordId, "甲", "A"), (student.RecordId, student.Name, student.Group));

        var copy = People with { Name = "副本" };
        Assert.True(service.Create(copy, Random, [new("书", Count: 3, Weight: 5)], sourceIsPrize: true));
        Assert.Equal(RosterChangeSource.Import, Assert.Single(catalog.GetStudentListVersions(copy.Name)).Source);
        var students = catalog.LoadStudentList(copy.Name)!;
        Assert.Single(students.Students).Group = "C";
        Assert.True(catalog.SaveStudentList(students));
        var restored = copy with { IsPrize = true };
        Assert.True(service.ChangeLayout(copy, restored, weighted));
        var book = Assert.Single(catalog.LoadPrizeList(restored.Name)!.Prizes);
        Assert.Equal(("书", 3, 5d), (book.Name, book.Count, book.Weight));
    }

    [Fact]
    public void Migration_IsIdempotentAndPreservesLegacyQuickDrawAndRecordIdentity()
    {
        var id = Guid.NewGuid();
        var attachment = Guid.NewGuid();
        using (var first = Provider())
        {
            var config = first.GetRequiredService<MainConfigHandler>();
            config.Data.RollCallSettings.DrawMode = DrawMode.Orchestrated;
            config.Data.RollCallSettings.SampledDrawMode = DrawMode.HalfRepeat;
            config.Data.RollCallSettings.HalfRepeat = 7;
            config.Data.RollCallSettings.AlgorithmId = "plugin.example";
            config.Data.LotterySettings.DrawType = LotteryDrawType.Pan;
            config.Data.LotterySettings.AlgorithmId = "builtin.weighted";
            config.Data.QuickDrawSettings.DrawMode = DrawMode.Repeat;
            config.Save();
            var catalog = first.GetRequiredService<IProfileCatalogManager>();
            var list = new StudentList(People.Name);
            list.Students.Add(new Student { Name = "甲", RecordId = id });
            list.AttachedObjects[attachment] = "existing";
            Assert.True(catalog.SaveStudentList(list));
            Assert.True(catalog.ReplacePrizes(Items.Name, [new Prize { Name = "书", Count = 13 }]));
        }

        using (var second = Provider())
        {
            var service = second.GetRequiredService<RosterRuleService>();
            var config = second.GetRequiredService<MainConfigHandler>();
            var versions = second.GetRequiredService<IProfileCatalogManager>().GetStudentListVersions(People.Name);
            Assert.True(Assert.Single(versions).IsCurrent);
            config.Data.RollCallSettings.DrawMode = DrawMode.Repeat;
            config.Data.RollCallSettings.AlgorithmId = "builtin.fair";
            config.Data.LotterySettings.AlgorithmId = "builtin.inventory";
            config.Save();
            using (service.Use(People))
            {
                Assert.Equal(DrawMode.Orchestrated, config.Data.EffectiveRollCallSettings.DrawMode);
                Assert.Equal("plugin.example", config.Data.EffectiveRollCallSettings.AlgorithmId);
                Assert.Equal(DrawMode.Repeat, config.Data.EffectiveQuickDrawSettings.DrawMode);
                using (service.UseSampledFallback(People))
                {
                    Assert.Equal(DrawMode.HalfRepeat, config.Data.EffectiveRollCallSettings.DrawMode);
                    Assert.Equal(DrawMode.Repeat, config.Data.EffectiveQuickDrawSettings.DrawMode);
                }
                Assert.Equal(DrawMode.Orchestrated, config.Data.EffectiveRollCallSettings.DrawMode);
            }
        }

        using var third = Provider();
        var rules = third.GetRequiredService<RosterRuleService>();
        Assert.Equal(DrawModeCatalog.OrchestratedOptionId, rules.Get(People).AlgorithmId);
        Assert.Equal(DrawMode.HalfRepeat, rules.Get(People).Repeat);
        Assert.Equal(7, rules.Get(People).HalfRepeat);
        Assert.Equal("builtin.weighted", rules.Get(Items).AlgorithmId);
        var loaded = third.GetRequiredService<IProfileService>();
        Assert.Equal(id, Assert.Single(loaded.CurrentStudentList!.Students).RecordId);
        Assert.Equal("existing", loaded.CurrentStudentList.AttachedObjects[attachment]?.ToString());
        Assert.Equal(13, Assert.Single(loaded.CurrentPrizeList!.Prizes).Count);
    }

    [Fact]
    public async Task Use_IsolatesNestedAndConcurrentRulesAndEngineVerificationWithoutPersistingThem()
    {
        using var provider = Provider();
        var service = provider.GetRequiredService<RosterRuleService>();
        var config = provider.GetRequiredService<MainConfigHandler>().Data;
        var engine = provider.GetRequiredService<DrawEngine>();
        var other = new DrawListKey("乙班", false);
        Assert.True(service.Create(People, Random));
        Assert.True(service.Create(other, Random with { AlgorithmId = DrawModeCatalog.OrchestratedOptionId }));
        Assert.True(service.Create(Items, Random with { AlgorithmId = "builtin.weighted" }));
        config.QuickDrawSettings.DisableAfterClick = 8;
        var before = JsonSerializer.Serialize(config, ConfigServiceBase.JsonOptions);
        using (service.Use(People))
        {
            Assert.Equal(DrawMode.HalfRepeat, config.EffectiveQuickDrawSettings.DrawMode);
            Assert.Equal(8, config.EffectiveQuickDrawSettings.DisableAfterClick);
            Assert.Equal(FairDrawMode.RandomFirst, config.EffectiveFairDrawSettings.Mode);
            using (service.Use(Items))
            {
                await Task.Yield();
                Assert.Equal(LotteryDrawType.Pan, config.EffectiveLotterySettings.DrawType);
                Assert.Equal(3, config.EffectiveRollCallSettings.HalfRepeat);
                Assert.Equal(ClearRecordMode.Cleared, config.EffectiveRollCallSettings.ClearRecord);
                Assert.Equal(before, JsonSerializer.Serialize(config, ConfigServiceBase.JsonOptions));
            }
            Assert.Same(config.LotterySettings, config.EffectiveLotterySettings);
            await Task.Run(() =>
            {
                using var child = service.Use(other);
                Assert.True(engine.IsStudentOrchestratedMode(DrawSettingsType.RollCall));
            }, TestContext.Current.CancellationToken);
            Assert.False(engine.IsStudentOrchestratedMode(DrawSettingsType.RollCall));
            var input = engine.CreateStudentVerificationInput(1, [new Student { Name = "甲", RecordId = Guid.NewGuid() }],
                DrawSettingsType.RollCall);
            Assert.Equal(DrawModeCatalog.HalfRepeat, input.DrawModeToken);
            Assert.Equal(VerificationSamplingMode.WeightedWithoutReplacement, input.SamplingMode);
        }
        Assert.Same(config.RollCallSettings, config.EffectiveRollCallSettings);
        Assert.Same(config.QuickDrawSettings, config.EffectiveQuickDrawSettings);
        Assert.Same(config.FairDrawSettings, config.EffectiveFairDrawSettings);
    }

    [Fact]
    public void Rules_FollowRenameAndVersionRestoreAndSurviveStaleEditorSaves()
    {
        using var provider = Provider();
        var service = provider.GetRequiredService<RosterRuleService>();
        var catalog = provider.GetRequiredService<IProfileCatalogManager>();
        var profile = provider.GetRequiredService<IProfileService>();
        Assert.False(service.Create(new DrawListKey(RosterSelection.None, false), Random));
        Assert.Throws<InvalidOperationException>(() => service.Save(People, Random));
        Assert.Empty(catalog.GetStudentListNames());
        Assert.True(service.Create(People, Random));
        Assert.False(service.Create(People, Random));
        profile.LoadStudentProfile(People.Name);
        var stale = catalog.LoadStudentList(People.Name)!;
        var first = Assert.Single(catalog.GetStudentListVersions(People.Name));
        var changed = Random with { AlgorithmId = "builtin.fair", Repeat = DrawMode.NoRepeat };
        service.Save(People, changed);
        Assert.Equal(changed, service.Get(People));
        stale.Students.Add(new Student { Name = "甲" });
        Assert.True(catalog.SaveStudentList(stale));
        Assert.Equal(changed, service.Get(People));
        var renamed = People with { Name = "新名字" };
        Assert.True(catalog.RenameStudentList(People.Name, renamed.Name));
        Assert.Equal(changed, service.Get(renamed));
        Assert.True(catalog.RestoreStudentListVersion(renamed.Name, first.VersionId));
        Assert.Equal(Random, service.Get(renamed));
        Assert.True(catalog.DeleteStudentList(renamed.Name, false));
        Assert.Equal(service.GetDefaults(false), service.Get(renamed));
        Assert.Empty(catalog.GetStudentListNames());
    }

    [Fact]
    public void NewListTemplateUpgradesTheLegacyMethodWithoutChangingLayout()
    {
        var template = Random with { AlgorithmId = DrawModeCatalog.OrchestratedOptionId, UsePrizeOrchestration = true };
        using (var provider = Provider())
        {
            var config = provider.GetRequiredService<MainConfigHandler>();
            config.Data.NewListDefaults = template;
            config.Save();
        }
        using var restarted = Provider();
        Assert.Equal(template with { AlgorithmId = DrawModeCatalog.OrderId }, restarted.GetRequiredService<RosterRuleService>().GetNewListDefaults());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void QuickDrawMigratesOnceInManagementOrderAndPreservesExplicitNumbers(bool hasLists)
    {
        var numbers = new DrawListKey(RosterSelection.None, false);
        using (var old = Provider())
        {
            var catalog = old.GetRequiredService<IProfileCatalogManager>();
            var handler = old.GetRequiredService<MainConfigHandler>();
            if (hasLists)
            {
                Assert.True(catalog.CreateStudentList(People.Name));
                Assert.True(catalog.CreatePrizeList(Items.Name));
                handler.Data.DrawListOrder = [Items, People];
            }
            handler.Save();
            var path = handler.Data.ConfigFilePath;
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
            if (hasLists) json["quick_draw_settings"] = new System.Text.Json.Nodes.JsonObject { ["default_class"] = People.Name };
            else json.AsObject().Remove("quick_draw_settings");
            File.WriteAllText(path, json.ToJsonString());
        }
        using (var upgraded = Provider())
        {
            var catalog = upgraded.GetRequiredService<IProfileCatalogManager>();
            var handler = upgraded.GetRequiredService<MainConfigHandler>();
            handler.Reload();
            var settings = handler.Data.QuickDrawSettings;
            Assert.Equal(hasLists ? Items : numbers, settings.DefaultList);
            if (hasLists)
            {
                var renamed = new DrawListKey("renamed", true);
                handler.Data.LinkageSettings.CourseRosterBindings = [new() { CourseName = "Math", QuickDrawList = Items }];
                Assert.True(catalog.RenamePrizeList(Items.Name, renamed.Name));
                Assert.Equal(renamed, settings.DefaultList);
                var member = renamed with { IsPrize = false };
                Assert.True(upgraded.GetRequiredService<RosterRuleService>().ChangeLayout(renamed, member, Random));
                Assert.Equal(member, settings.DefaultList);
                Assert.Equal(member, Assert.Single(handler.Data.LinkageSettings.CourseRosterBindings).QuickDrawList);
                settings.DefaultList = numbers;
                handler.Save();
            }
            else Assert.True(catalog.CreateStudentList(People.Name));
        }
        using var next = Provider();
        _ = next.GetRequiredService<IProfileCatalogManager>();
        Assert.Equal(numbers, next.GetRequiredService<MainConfigHandler>().Data.QuickDrawSettings.DefaultList);
    }

    [Fact]
    public void QuickDrawReturnsToNumbersWhenLastRemainingListIsDeletedAfterItsDefault()
    {
        var numbers = new DrawListKey(RosterSelection.None, false);
        using (var provider = Provider())
        {
            var catalog = provider.GetRequiredService<IProfileCatalogManager>();
            var handler = provider.GetRequiredService<MainConfigHandler>();
            Assert.True(catalog.CreatePrizeList(Items.Name));
            Assert.True(catalog.CreateStudentList(People.Name));
            handler.Data.QuickDrawSettings.DefaultList = Items;
            handler.Save();

            Assert.True(catalog.DeletePrizeList(Items.Name, false));
            Assert.Equal(Items, handler.Data.QuickDrawSettings.DefaultList);
            Assert.True(catalog.DeleteStudentList(People.Name, false));
            Assert.Equal(numbers, handler.Data.QuickDrawSettings.DefaultList);
        }
        using var restarted = Provider();
        Assert.Equal(numbers, restarted.GetRequiredService<MainConfigHandler>().Data.QuickDrawSettings.DefaultList);
    }

    [Fact]
    public void DefaultSelectionSurvivesRestartAndFollowsOnlyTheMatchingList()
    {
        using (var provider = Provider())
        {
            var config = provider.GetRequiredService<MainConfigHandler>();
            var service = provider.GetRequiredService<RosterRuleService>();
            Assert.True(service.Create(People, Random));
            Assert.True(service.Create(Items, Random with { AlgorithmId = "builtin.inventory" }));
            config.Data.RollCallSettings.DefaultClass = People.Name;
            Assert.Equal(People, RosterSelection.ResolveDefault(config.Data, [Items, People]));
            config.Data.DefaultDrawList = Items;
            config.Data.NewListDefaults = Random;
            config.Save();
        }

        var renamed = Items with { Name = "新名称" };
        using (var provider = Provider())
        {
            var catalog = provider.GetRequiredService<IProfileCatalogManager>();
            var config = provider.GetRequiredService<MainConfigHandler>().Data;
            Assert.Equal(Items, RosterSelection.ResolveDefault(config, [People, Items]));
            Assert.Equal(Random, provider.GetRequiredService<RosterRuleService>().GetNewListDefaults());
            Assert.True(catalog.DeleteStudentList(People.Name, false));
            Assert.Equal(Items, config.DefaultDrawList);
            Assert.True(catalog.RenamePrizeList(Items.Name, renamed.Name));
            Assert.Equal(renamed, config.DefaultDrawList);
        }

        using var restarted = Provider();
        var profiles = restarted.GetRequiredService<IProfileCatalogManager>();
        var data = restarted.GetRequiredService<MainConfigHandler>().Data;
        Assert.Equal(renamed, data.DefaultDrawList);
        Assert.Equal(renamed.Name, Assert.Single(profiles.GetPrizeListNames()));
        Assert.True(profiles.DeletePrizeList(renamed.Name, false));
        Assert.Null(data.DefaultDrawList);
        Assert.Equal(RosterSelection.None, RosterSelection.ResolveDefault(data, []).Name);
    }

    [Fact]
    public void LayoutRoundTripPreservesHiddenFieldsHistoryVersionsAndProgress()
    {
        using var provider = Provider();
        var config = provider.GetRequiredService<MainConfigHandler>().Data;
        var service = provider.GetRequiredService<RosterRuleService>();
        var catalog = provider.GetRequiredService<IProfileCatalogManager>();
        var profiles = provider.GetRequiredService<IProfileService>();
        var temporary = provider.GetRequiredService<IDrawTemporaryRecordService>();
        var overview = provider.GetRequiredService<IOverviewStatisticsService>();
        var arrangements = provider.GetRequiredService<IOrchestrationStore>();
        var identity = Guid.NewGuid();
        var attachment = Guid.NewGuid();
        var stock = Items with { Name = "新名字" };
        var weighted = Random with { AlgorithmId = "builtin.weighted" };
        Assert.True(service.Create(People, Random));
        var student = new Student { RecordId = identity, Name = "甲", Id = "12", Group = "A", Gender = "女" };
        student.AttachedObjects[attachment] = "picture";
        Assert.True(catalog.ReplaceStudents(People.Name, [student]));
        profiles.LoadStudentProfile(People.Name);
        config.DefaultDrawList = People;
        config.LinkageSettings.CourseRosterBindings.Add(new() { CourseName = "课", DrawList = People });
        arrangements.Save(new OrchestrationProfile { Name = "顺序", Id = Guid.NewGuid().ToString("N"),
            SourceListName = People.Name, IsActive = true });
        profiles.RecordStudentHistory([student], DateTime.Now, 1, drawRoundId: "original");
        temporary.RecordStudents(People.Name, "", "", [student]);
        temporary.RecordGroups(People.Name, ["A"]);
        Assert.True(service.ChangeLayout(People, stock, weighted));
        Assert.False(catalog.StudentListExists(People.Name));
        Assert.Equal(stock, config.DefaultDrawList);
        Assert.Equal(stock, config.LinkageSettings.CourseRosterBindings.Single().DrawList);
        Assert.Single(arrangements.FindActive(OrchestrationTarget.Lottery, stock.Name));
        Assert.Equal(weighted, service.Get(stock));
        var list = catalog.LoadPrizeList(stock.Name)!;
        var prize = Assert.Single(list.Prizes);
        Assert.Equal(identity, prize.RecordId);
        Assert.Equal("picture", prize.AttachedObjects[attachment]?.ToString());
        Assert.Equal(1, prize.Count);
        Assert.Equal(1, prize.Weight);
        Assert.Equal(1, overview.Load().Lottery[stock.Name].TotalDrawnCount);
        Assert.Equal("original", Assert.Single(Assert.Single(profiles.CurrentPrizeHistory!.Prizes).Value.Histories).DrawRoundId);
        temporary.ClearPrizeListOnce(stock.Name);
        Assert.Equal(1, Assert.Single(temporary.GetPrizeCounts(stock.Name)).Value);
        prize.Count = 8;
        prize.Weight = 2.5;
        Assert.True(catalog.SavePrizeList(list));
        Assert.True(service.ChangeLayout(stock, People, Random));
        var roster = catalog.LoadStudentList(People.Name)!;
        var back = Assert.Single(roster.Students);
        Assert.Equal((identity, "A", "女"), (back.RecordId, back.Group, back.Gender));
        Assert.Equal(1, temporary.GetGroupCounts(People.Name)["A"]);
        Assert.Equal(1, Assert.Single(temporary.GetStudentCounts(People.Name, "", "")).Value);
        Assert.Equal(1, profiles.CurrentStudentHistory!.TotalStats);
        back.Name = "乙";
        Assert.True(catalog.SaveStudentList(roster));
        Assert.True(service.ChangeLayout(People, Items, weighted));
        Assert.Equal((8, 2.5), (profiles.CurrentPrizeList!.Prizes[0].Count, profiles.CurrentPrizeList.Prizes[0].Weight));
        var versions = catalog.GetPrizeListVersions(Items.Name);
        Assert.True(versions[0].IsCurrent);
        Assert.Equal(versions[1].VersionId, versions[0].PreviousVersionId);
        var preview = catalog.PreviewRosterRestore(Items.Name, ProfileRosterKind.Lottery, versions[1].VersionId)!;
        Assert.False(catalog.RestorePrizeListVersion(Items.Name, versions[1].VersionId, "stale"));
        Assert.True(catalog.RestorePrizeListVersion(Items.Name, versions[1].VersionId, preview.CurrentHash));
        Assert.Equal(Random, service.Get(People));
        Assert.Equal("乙", profiles.CurrentStudentList!.Students[0].Name);
        Assert.Equal(1, profiles.CurrentStudentHistory!.TotalStats);
        var restored = catalog.GetStudentListVersions(People.Name);
        Assert.Equal(restored[2].VersionId, restored[0].RelatedVersionId);
        Assert.Equal(RosterChangeSource.Restore, restored[0].Source);
    }

    [Fact]
    public void LayoutRefusesConflictsAndCompensatesMovedHistoryAndTemporaryRecords()
    {
        using var provider = Provider();
        var service = provider.GetRequiredService<RosterRuleService>();
        var catalog = provider.GetRequiredService<IProfileCatalogManager>();
        var profiles = provider.GetRequiredService<IProfileService>();
        var temporary = provider.GetRequiredService<IDrawTemporaryRecordService>();
        var weighted = Random with { AlgorithmId = "builtin.weighted" };
        Assert.True(service.Create(People, Random));
        Assert.True(service.Create(Items, weighted));
        Assert.False(service.ChangeLayout(People, Items, weighted));
        var student = new Student { Name = "甲", RecordId = Guid.NewGuid() };
        Assert.True(catalog.ReplaceStudents(People.Name, [student]));
        profiles.LoadStudentProfile(People.Name);
        profiles.RecordStudentHistory([student], DateTime.Now, 1);
        temporary.RecordStudents(People.Name, "", "", [student]);
        var target = Items with { Name = "已有关联统计" };
        provider.GetRequiredService<IOverviewStatisticsService>().RecordPrizeDraw(target.Name, 2, DateTime.Now);
        Assert.False(service.ChangeLayout(People, target, weighted));
        Assert.False(catalog.PrizeListExists(target.Name));
        Assert.True(catalog.PrizeListExists(Items.Name));
        profiles.LoadStudentProfile(People.Name, false);
        Assert.Equal(1, profiles.CurrentStudentHistory!.TotalStats);
        Assert.Equal(1, Assert.Single(temporary.GetStudentCounts(People.Name, "", "")).Value);
        Assert.Empty(temporary.GetPrizeCounts(target.Name));
        Assert.Equal(Random, service.Get(People));
    }

    [Fact]
    public void LayoutAllowsDestinationNameUsedByAnotherSourceKindList()
    {
        using var provider = Provider();
        var service = provider.GetRequiredService<RosterRuleService>();
        var catalog = provider.GetRequiredService<IProfileCatalogManager>();
        var source = new DrawListKey("source", false);
        var destination = new DrawListKey("other", true);
        var existingSourceKindList = new DrawListKey("other", false);
        var weighted = new RosterRules("builtin.weighted", DrawMode.NoRepeat, 1,
            FairDrawMode.UniformFirst, ClearRecordMode.Restarted);
        Assert.True(service.Create(source, Random));
        Assert.True(service.Create(existingSourceKindList, Random));

        Assert.True(service.ChangeLayout(source, destination, weighted));

        Assert.False(catalog.StudentListExists(source.Name));
        Assert.True(catalog.StudentListExists(existingSourceKindList.Name));
        Assert.True(catalog.PrizeListExists(destination.Name));
    }

    private static ServiceProvider Provider() => new ServiceCollection().AddLogging().AddCoreRuntimeServices().BuildServiceProvider();

    private static MethodInfo DataRootMethod(string name) =>
        typeof(Utils).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!;

    public void Dispose()
    {
        DataRootMethod("ResetDataRootForTests").Invoke(null, null);
        _root.Dispose();
    }
}
