using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Orchestration;
using SecRandom.Core.Services.Orchestration;
using SecRandom.Core.Services;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Profiles;
using SecRandom.Core.Services.Stats;
using SecRandom.Core.Tests.DataRoot;
using SecRandom.Services;
using SecRandom.Services.Config;
using SecRandom.Services.Draw;
using SecRandom.Services.Verification;
using SecRandom.Shared;
using SecRandom.Shared.Models.Profile;
using SecRandom.ViewModels.MainPages;

namespace SecRandom.Core.Tests;

public sealed partial class MultiListDrawServiceTests : IDisposable
{
    private readonly DataRootTestEnvironment _root = new();
    private readonly ServiceProvider _provider;
    private readonly IProfileCatalogManager _catalog;
    private readonly MultiListDrawService _service;
    private readonly RosterRuleService _rules;

    public MultiListDrawServiceTests()
    {
        SetRoot("ResetDataRootForTests");
        SetRoot("ConfigureDataRoot", _root.Root);
        _provider = new ServiceCollection().AddLogging().AddCoreRuntimeServices()
            .AddSingleton<DeviceUuidStore>().AddSingleton<PlatformUsageReportService>()
            .AddSecRandomVerificationServices().AddSecRandomDrawServices().BuildServiceProvider();
        _provider.GetRequiredService<MainConfigHandler>().Data.General.PrivacySettings.OnlineStatusMode = OnlineStatusMode.Off;
        _catalog = _provider.GetRequiredService<IProfileCatalogManager>();
        _service = _provider.GetRequiredService<MultiListDrawService>();
        _rules = _provider.GetRequiredService<RosterRuleService>();
    }

    [Fact]
    public async Task InvalidDrawCount_DoesNotIssueProofOrConsumeStockOrNumbers()
    {
        var list = AddPrizes("untouched");
        var roll = _provider.GetRequiredService<RollCallDrawService>();
        var lottery = _provider.GetRequiredService<LotteryDrawService>();
        var token = TestContext.Current.CancellationToken;
        Assert.Null(await lottery.DrawAsync(new(list.Name, "", "", "", 0, ""), token));
        Assert.Null(await lottery.DrawNumbersAsync(new(1, 2, -1, "", "", "", ""), token));
        Assert.Null(await roll.DrawNumbersAsync(new(1, 2, 0, ""), token));
        Assert.Empty(_provider.GetRequiredService<DrawProofExportService>().EnumerateProofPaths());
        Assert.Equal(2, _service.Remaining(list));
        Assert.Equal(2, lottery.GetNumberSnapshot(1, 2).RemainingCount);
        Assert.Equal(2, roll.GetNumberSnapshot(1, 2).RemainingCount);
    }

    [Fact]
    public async Task ActiveOrchestration_AllExcludedNeverFallsBackToSampling()
    {
        var people = AddStudents("excluded");
        _rules.Save(people, _rules.Get(people) with { AlgorithmId = DrawModeCatalog.OrchestratedOptionId });
        var profile = new OrchestrationProfile
        {
            Id = OrchestrationStore.NewId(), Name = "blocked", Target = OrchestrationTarget.RollCall,
            SourceListName = people.Name, IsActive = true,
            Members = _catalog.LoadStudentList(people.Name)!.Students.Select(student => new OrchestrationMember
                { RecordId = student.RecordId, Name = student.Name, IsExcluded = true }).ToList()
        };
        _provider.GetRequiredService<IOrchestrationStore>().Save(profile);
        Assert.Empty(await _service.DrawAsync([people], 1, "", TestContext.Current.CancellationToken));
        Assert.Empty(_provider.GetRequiredService<DrawProofExportService>().EnumerateProofPaths());
    }

    [Fact]
    public async Task NumberDraw_UsesSavedRepeatRuleWhenTheChannelIsOrchestrated()
    {
        var config = _provider.GetRequiredService<MainConfigHandler>().Data;
        config.RollCallSettings.DrawMode = config.LotterySettings.DrawMode = DrawMode.Orchestrated;
        config.RollCallSettings.SampledDrawMode = config.LotterySettings.SampledDrawMode = DrawMode.NoRepeat;
        config.LotterySettings.DrawType = LotteryDrawType.Pan;
        var roll = _provider.GetRequiredService<RollCallDrawService>();
        var lottery = _provider.GetRequiredService<LotteryDrawService>();
        var token = TestContext.Current.CancellationToken;
        var picked = await roll.DrawNumbersAsync(new(1, 2, 1, ""), token);
        Assert.NotNull(picked);
        Assert.NotEqual(Assert.Single(picked.Numbers).RecordId, Assert.Single(roll.GetNumberSnapshot(1, 2).Remaining).RecordId);
        var prize = await lottery.DrawNumbersAsync(new(1, 2, 1, "", "", "", ""), token);
        Assert.NotNull(prize);
        Assert.NotEqual(Assert.Single(prize.Numbers).RecordId, Assert.Single(lottery.GetNumberSnapshot(1, 2).Remaining).RecordId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LotteryAssignment_UsesTheRecipientListsSavedRepeatRule(bool numbers)
    {
        var people = AddStudents("recipients");
        var prizes = AddPrizes("gifts");
        _rules.Save(people, _rules.Get(people) with { AlgorithmId = DrawModeCatalog.OrchestratedOptionId });
        var config = _provider.GetRequiredService<MainConfigHandler>().Data;
        config.RollCallSettings.DrawMode = DrawMode.Repeat;
        var lottery = _provider.GetRequiredService<LotteryDrawService>();
        var token = TestContext.Current.CancellationToken;
        for (var i = 0; i < 2; i++)
        {
            var available = lottery.GetSnapshot(people.Name, "", "", "", prizes.Name).EligibleStudents;
            Assert.Equal(2 - i, available.Count);
            var assigned = numbers
                ? (await lottery.DrawNumbersAsync(new(1, 2, 1, "", people.Name, "", ""), token))?.AssignedStudents
                : (await lottery.DrawAsync(new(prizes.Name, people.Name, "", "", 1, ""), token))?.AssignedStudents;
            Assert.NotNull(assigned);
            Assert.Contains(Assert.Single(assigned).RecordId, available.Select(student => student.RecordId));
        }
        Assert.Empty(lottery.GetSnapshot(people.Name, "", "", "", prizes.Name).EligibleStudents);
    }

    [Fact]
    public async Task MissingOrchestration_RestoresRepeatPolicyForPeopleAndInventory()
    {
        var people = AddStudents("people");
        var stock = AddPrizes("stock");
        foreach (var list in new[] { people, stock })
            _rules.Save(list, _rules.Get(list) with { AlgorithmId = DrawModeCatalog.OrchestratedOptionId });

        var result = await _service.DrawAsync([people, stock], 1, "", TestContext.Current.CancellationToken);
        Assert.Equal(2, result.Count);
        Assert.Equal(1, _service.Remaining(people));
        Assert.Equal(1, _service.Remaining(stock));
        Assert.Equal(DrawModeCatalog.OrchestratedOptionId, _rules.Get(people).AlgorithmId);
        Assert.Equal(DrawModeCatalog.OrchestratedOptionId, _rules.Get(stock).AlgorithmId);
    }

    [Fact]
    public async Task MissingOrchestration_QuickDrawUsesRepeatPolicy()
    {
        var people = AddStudents("quick");
        _rules.Save(people, _rules.Get(people) with { AlgorithmId = DrawModeCatalog.OrchestratedOptionId });
        var quick = _provider.GetRequiredService<QuickDrawDrawService>();
        quick.SwitchList(people.Name);
        var candidates = quick.GetCandidatesForDraw(people.Name, "");
        Assert.Null(quick.PrepareOrchestrationPlan(people.Name, candidates, "", null));
        var draw = await quick.DrawAsync(new(people.Name, candidates, 1, "", null), TestContext.Current.CancellationToken);
        Assert.NotNull(draw);
        var remaining = Assert.Single(quick.GetEligibleCandidates(people.Name, ""));
        Assert.NotEqual(Assert.Single(draw.Students).RecordId, remaining.RecordId);
    }

    [Theory]
    [InlineData("builtin.inventory", 1)]
    [InlineData("builtin.inventory", 2)]
    [InlineData("builtin.weighted", 1)]
    public async Task PrizeProof_OnlySamplesFilteredCandidates(string algorithm, int count)
    {
        var list = AddPrizes("filtered");
        _rules.Save(list, _rules.Get(list) with { AlgorithmId = algorithm, Repeat = DrawMode.NoRepeat });
        Assert.True(_catalog.ReplacePrizes(list.Name, [new Prize { Name = "keep", Count = 2 }, new Prize { Name = "skip" }]));
        var profiles = _provider.GetRequiredService<IProfileService>();
        profiles.LoadPrizeProfile(list.Name);
        using var scope = _rules.Use(list);
        var keep = Assert.Single(profiles.CurrentPrizeList!.Prizes, p => p.Name == "keep");
        var outcome = await _provider.GetRequiredService<VerificationDrawCoordinator>().DrawPrizesAsync(count,
            new Dictionary<string, int>(), [keep], DrawProofExportContext.ForPrizes(list.Name),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(outcome);
        Assert.Equal(keep.RecordId, Assert.Single(outcome.FrozenWeights).Key);
        Assert.Equal(count, outcome.Winners.Count);
        Assert.All(outcome.Winners, winner => Assert.Equal(keep.RecordId, winner.RecordId));
    }

    [Fact]
    public void PrizeEligibility_DisablingTheOnlyPositiveWeightLeavesOnlyInventoryDrawable()
    {
        var key = AddPrizes("weights");
        var active = new Prize { Name = "active", Weight = 1 };
        var pool = new PrizeList { Prizes = [active, new Prize { Name = "stock", Weight = 0, Count = 2 }] };
        var guard = _provider.GetRequiredService<IRosterEligibilityGuard>();
        var stock = guard.AssessPrizes(key.Name, pool, RosterChangeKind.Disable, active);
        Assert.Equal(EligibilityStatus.Allow, stock.Status);

        _rules.Save(key, _rules.Get(key) with { AlgorithmId = "builtin.weighted", Repeat = DrawMode.Repeat });
        var weighted = guard.AssessPrizes(key.Name, pool, RosterChangeKind.Disable, active);
        Assert.Equal(EligibilityStatus.Block, weighted.Status);
        Assert.Equal(EligibilityReason.NoUsableCandidate, weighted.Reason);
    }

    [Fact]
    public async Task WeightedPrize_ZeroWeightDoesNotInflateRemainingOrBlockReset()
    {
        var list = AddPrizes("pan");
        _rules.Save(list, _rules.Get(list) with { AlgorithmId = "builtin.weighted", Repeat = DrawMode.NoRepeat });
        Assert.True(_catalog.ReplacePrizes(list.Name, [new Prize { Name = "yes" }, new Prize { Name = "never", Weight = 0 }]));
        Assert.Equal(1, _service.Remaining(list));
        var draw = Assert.Single(await _service.DrawAsync([list], 1, "", TestContext.Current.CancellationToken));
        Assert.Equal("yes", Assert.Single(draw.Prizes).Name);
        Assert.Equal(0, _service.Remaining(list));
    }

    [Fact]
    public async Task MixedColumns_KeepOrderShareRoundAndLeaveActiveAndDefaultListsUntouched()
    {
        var original = AddStudents("original");
        var originalPrize = AddPrizes("original");
        var profiles = _provider.GetRequiredService<IProfileService>();
        profiles.LoadStudentProfile(original.Name);
        profiles.LoadPrizeProfile(originalPrize.Name);
        _catalog.SetDefaultStudentList(original.Name);
        _catalog.SetDefaultPrizePool(originalPrize.Name);
        DrawListKey[] selection = [AddStudents("A"), AddPrizes("A"), AddStudents("B"), AddPrizes("B")];

        var result = await _service.DrawAsync(selection, 2, "Math", TestContext.Current.CancellationToken);

        Assert.Equal(selection, result.Select(column => column.List));
        Assert.All(result, column => Assert.Equal(2, column.List.IsPrize ? column.Prizes.Count : column.Students.Count));
        Assert.Single(result.Select(column => column.DrawRoundId).Distinct());
        Assert.Equal(4, result.Select(column => column.ProofId).Distinct().Count());
        Assert.Equal(4, _provider.GetRequiredService<DrawProofExportService>().EnumerateProofPaths().Count());
        Assert.Equal(original.Name, profiles.StudentListConfig?.Name);
        Assert.Equal(originalPrize.Name, profiles.PrizeListConfig?.Name);
        var config = _provider.GetRequiredService<MainConfigHandler>().Data;
        Assert.Equal(original.Name, config.RollCallSettings.DefaultClass);
        Assert.Equal(originalPrize.Name, config.LotterySettings.DefaultPool);
        profiles.LoadStudentProfile("A");
        profiles.LoadPrizeProfile("B");
        Assert.All(profiles.CurrentStudentHistory!.Students.Values.SelectMany(h => h.Histories),
            item => Assert.Equal(result[0].DrawRoundId, item.DrawRoundId));
        Assert.Equal(2, profiles.CurrentPrizeHistory!.TotalStats);
        Assert.Equal(result[0].DrawRoundId, profiles.CurrentPrizeHistory.Prizes.Values.Single().Histories[0].DrawRoundId);
    }

    [Fact]
    public async Task InsufficientColumn_NeverPublishesOrConsumesOtherColumns_AndStockDoesNotRefill()
    {
        var roster = AddStudents("A");
        var stock = AddPrizes("A", count: 1);
        Assert.Empty(await _service.DrawAsync([roster, stock], 2, "", TestContext.Current.CancellationToken));
        Assert.Equal(2, _service.Remaining(roster));
        Assert.Empty(_provider.GetRequiredService<DrawProofExportService>().EnumerateProofPaths());
        var column = Assert.Single(await _service.DrawAsync([stock], 1, "", TestContext.Current.CancellationToken));
        Assert.Single(column.Prizes);
        _service.Prepare(stock);
        Assert.Equal(0, _service.Remaining(stock));
        _service.Reset(stock);
        Assert.Equal(1, _service.Remaining(stock));
        Assert.Null(_provider.GetRequiredService<IProfileService>().PrizeListConfig);
    }

    [Fact]
    public async Task EachColumnUsesItsOwnRepeatRule()
    {
        var limited = AddStudents("limited");
        var repeat = AddStudents("repeat");
        _rules.Save(repeat, _rules.Get(repeat) with { Repeat = DrawMode.Repeat });
        var columns = await _service.DrawAsync([limited, repeat], 1, "", TestContext.Current.CancellationToken);
        Assert.Equal(2, columns.Count);
        Assert.Single(_service.Preview(limited).Students);
        Assert.Equal(2, _service.Remaining(repeat));
        Assert.Equal(1, _service.Remaining(limited));
        _service.Reset(limited);
        Assert.Equal(2, _service.Remaining(limited));
        Assert.Single(_provider.GetRequiredService<IDrawTemporaryRecordService>().GetStudentCounts("repeat", "", ""));
    }

    [Fact]
    public async Task FirstListFiltersLimitPreviewCapacityDrawAndResetOnlyForThatList()
    {
        var first = AddStudents("first");
        var other = AddStudents("other");
        var stock = AddPrizes("first");
        Assert.True(_catalog.ReplaceStudents(first.Name, [
            new Student { Name = "match", Group = "A", Gender = "F" },
            new Student { Name = "other gender", Group = "A", Gender = "M" },
            new Student { Name = "other group", Group = "B", Gender = "F" }
        ]));
        var columns = DrawColumnSelection.Create([first, other, stock], "A", "F", "lesson");
        Assert.Equal([1, 2, 2], columns.Select(column => _service.Remaining(column, "")));
        Assert.Equal("match", Assert.Single(_service.Preview(columns[0], "").Students).Name);
        Assert.Equal(2, _service.Preview(columns[1], "").Students.Count);
        Assert.Empty(await _service.DrawSelectedAsync(columns, 2, "", TestContext.Current.CancellationToken));
        Assert.Empty(_provider.GetRequiredService<DrawProofExportService>().EnumerateProofPaths());

        var drawn = await _service.DrawSelectedAsync(columns, 1, "", TestContext.Current.CancellationToken);
        Assert.Equal(3, drawn.Count);
        Assert.Equal("match", Assert.Single(drawn[0].Students).Name);
        Assert.Single(drawn[1].Students);
        Assert.Single(drawn[2].Prizes);
        Assert.Equal([0, 1, 1], columns.Select(column => _service.Remaining(column, "")));
        Assert.Empty(await _service.DrawSelectedAsync(columns, 1, "", TestContext.Current.CancellationToken));
        Assert.Equal(1, _service.Remaining(stock));
        var profiles = _provider.GetRequiredService<IProfileService>();
        profiles.LoadStudentProfile(first.Name);
        var item = Assert.Single(profiles.CurrentStudentHistory!.Students.Values.SelectMany(h => h.Histories));
        Assert.Equal(("A", "F", "lesson"), (item.DrawGroup, item.DrawGender, item.HistoryGroup));
        profiles.LoadStudentProfile(other.Name);
        item = Assert.Single(profiles.CurrentStudentHistory!.Students.Values.SelectMany(h => h.Histories));
        Assert.Equal(("", "", ""), (item.DrawGroup, item.DrawGender, item.HistoryGroup));
        profiles.LoadPrizeProfile(stock.Name);
        Assert.Empty(Assert.Single(profiles.CurrentPrizeHistory!.Prizes.Values.SelectMany(h => h.Histories)).HistoryGroup);

        var alternate = DrawColumnSelection.Create([first, other], "A", "M");
        Assert.Equal(2, (await _service.DrawSelectedAsync(alternate, 1, "", TestContext.Current.CancellationToken)).Count);
        _service.Reset(columns[0]);
        Assert.Equal(1, _service.Remaining(columns[0], ""));
        Assert.Equal(0, _service.Remaining(alternate[0], ""));
        Assert.Equal(2, _service.Remaining(first));
    }

    [Fact]
    public async Task TagsRestrictGroupsAndMembersWithoutStartingANewRoundOrClearingOtherEntries()
    {
        var first = AddStudents("tagged");
        var other = AddStudents("untagged");
        Assert.True(_catalog.ReplaceStudents(first.Name, [
            new Student { Name = "match", Group = "A", Gender = "F", Tags = "签到，摄影" },
            new Student { Name = "partial", Group = "A", Gender = "F", Tags = "摄影组" },
            new Student { Name = "other", Group = "B", Gender = "M", Tags = "摄影" }
        ]));
        var token = TestContext.Current.CancellationToken;
        var members = DrawColumnSelection.Create([first, other], "A", "F", tag: "摄影");
        Assert.Equal([1, 2], members.Select(column => _service.Remaining(column, "")));
        Assert.Equal("match", Assert.Single(_service.Preview(members[0], "").Students).Name);
        Assert.Empty(await _service.DrawSelectedAsync(members, 2, "", token));
        var result = await _service.DrawSelectedAsync(members, 1, "", token);
        Assert.Equal("match", Assert.Single(result[0].Students).Name);
        Assert.Single(result[1].Students);
        Assert.Empty(await _service.DrawSelectedAsync(DrawColumnSelection.Create([first], tag: "签到"), 1, "", token));
        Assert.Equal(2, _service.Remaining(first));
        var partial = DrawColumnSelection.Create([first], tag: "摄影组");
        Assert.Single(await _service.DrawSelectedAsync(partial, 1, "", token));
        _service.Reset(members[0]);
        Assert.Equal(1, _service.Remaining(members[0], ""));
        Assert.Equal(0, _service.Remaining(partial[0], ""));

        var groups = DrawColumnSelection.Create([first], gender: "F", drawGroups: true, tag: "摄影");
        Assert.Equal("match", Assert.Single(_service.Preview(groups[0], "").Students).Name);
        Assert.Equal("match", Assert.Single((await _service.DrawSelectedAsync(groups, 1, "", token))[0].Students).Name);
        Assert.Equal(0, _service.Remaining(groups[0], ""));
        _service.Reset(groups[0]);
        Assert.Equal(1, _service.Remaining(groups[0], ""));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExhaustingOneTagKeepsTheCurrentOrchestrationRound(bool weighted)
    {
        var key = weighted ? AddPrizes("tagged") : AddStudents("tagged");
        if (weighted)
        {
            _rules.Save(key, _rules.Get(key) with { AlgorithmId = "builtin.weighted", Repeat = DrawMode.NoRepeat });
            Assert.True(_catalog.ReplacePrizes(key.Name, [new Prize { Name = "yes", Tags = "red" }, new Prize { Name = "other" }]));
        }
        else
            Assert.True(_catalog.ReplaceStudents(key.Name, [new Student { Name = "yes", Tags = "red" }, new Student { Name = "other" }]));
        _rules.Save(key, _rules.Get(key) with { AlgorithmId = DrawModeCatalog.OrchestratedOptionId });
        var store = _provider.GetRequiredService<IOrchestrationStore>();
        var profile = new OrchestrationProfile
        {
            Id = OrchestrationStore.NewId(), Name = "rounds", SourceListName = key.Name, RoundCount = 2, IsActive = true,
            Target = weighted ? OrchestrationTarget.Lottery : OrchestrationTarget.RollCall,
            Members = weighted
                ? _catalog.LoadPrizeList(key.Name)!.Prizes.Select(p => new OrchestrationMember { RecordId = p.RecordId, Name = p.Name }).ToList()
                : _catalog.LoadStudentList(key.Name)!.Students.Select(s => new OrchestrationMember { RecordId = s.RecordId, Name = s.Name }).ToList()
        };
        store.Save(profile);
        var selection = DrawColumnSelection.Create([key], tag: "red");
        var result = Assert.Single(await _service.DrawSelectedAsync(selection, 1, "", TestContext.Current.CancellationToken));
        Assert.Equal("yes", weighted ? Assert.Single(result.Prizes).Name : Assert.Single(result.Students).Name);
        Assert.Equal(1, store.GetRuntime(profile).Round);
        Assert.Equal(0, _service.Remaining(selection[0], ""));
        Assert.Equal(1, _service.Remaining(key));
    }

    [Fact]
    public async Task TagLimitsFirstStockColumnAndRestoresOnlyMatchingInventory()
    {
        var stock = AddPrizes("prizes");
        var members = AddStudents("prizes");
        Assert.True(_catalog.ReplacePrizes(stock.Name, [
            new Prize { Name = "Book", Count = 2, Tags = "gift / book" },
            new Prize { Name = "Pen", Count = 1, Tags = "pen" }
        ]));
        var token = TestContext.Current.CancellationToken;
        var pens = DrawColumnSelection.Create([stock, members], tag: "pen");
        Assert.Equal([1, 2], pens.Select(column => _service.Remaining(column, "")));
        Assert.Equal("Pen", Assert.Single(_service.Preview(pens[0], "").Prizes).Name);
        Assert.Empty(await _service.DrawSelectedAsync(pens, 2, "", token));
        var result = await _service.DrawSelectedAsync(pens, 1, "", token);
        Assert.Equal("Pen", Assert.Single(result[0].Prizes).Name);
        Assert.Single(result[1].Students);
        Assert.Empty(await _service.DrawSelectedAsync(pens, 1, "", token));
        var books = DrawColumnSelection.Create([stock], tag: "book");
        Assert.Equal(2, _service.Remaining(books[0], ""));
        Assert.Single(await _service.DrawSelectedAsync(books, 1, "", token));
        _service.Reset(pens[0]);
        Assert.Equal(1, _service.Remaining(pens[0], ""));
        Assert.Equal(1, _service.Remaining(books[0], ""));
        Assert.Equal(2, _service.Remaining(stock));
    }

    [Fact]
    public async Task StockFirstUsesItsRecordGroupWithoutFilteringTheFollowingRoster()
    {
        var stock = AddPrizes("same");
        var roster = AddStudents("same");
        var selection = DrawColumnSelection.Create([stock, roster], "A", "F", "reward", drawGroups: true);
        Assert.Equal(2, _service.Remaining(selection[1], ""));
        var result = await _service.DrawSelectedAsync(selection, 1, "", TestContext.Current.CancellationToken);
        Assert.Equal(2, result.Count);
        Assert.Single(result[0].Prizes);
        Assert.Single(result[1].Students);
        var profiles = _provider.GetRequiredService<IProfileService>();
        profiles.LoadPrizeProfile(stock.Name);
        var prize = Assert.Single(profiles.CurrentPrizeHistory!.Prizes.Values.SelectMany(h => h.Histories));
        Assert.Equal("reward", prize.HistoryGroup);
        profiles.LoadStudentProfile(roster.Name);
        var student = Assert.Single(profiles.CurrentStudentHistory!.Students.Values.SelectMany(h => h.Histories));
        Assert.Equal(("", "", ""), (student.DrawGroup, student.DrawGender, student.HistoryGroup));
    }

    [Fact]
    public async Task FirstColumnCanDrawGroupsWithoutTurningLaterColumnsIntoGroupDraws()
    {
        var first = AddStudents("groups");
        var other = AddStudents("individuals");
        Assert.True(_catalog.ReplaceStudents(first.Name, [
            new Student { Name = "one", Group = "A", Gender = "F" },
            new Student { Name = "two", Group = "B", Gender = "M" }
        ]));
        var selection = DrawColumnSelection.Create([first, other], gender: "F", drawGroups: true);
        var preview = Assert.Single(_service.Preview(selection[0], "").Students);
        Assert.Equal(("A", "one"), (preview.Group, preview.Name));
        var result = await _service.DrawSelectedAsync(selection, 1, "", TestContext.Current.CancellationToken);
        Assert.Equal(2, result.Count);
        Assert.Equal("one", Assert.Single(result[0].Students).Name);
        Assert.Equal(result[0].DrawRoundId, result[1].DrawRoundId);
        var rows = RollCallPageViewModel.MapResultRows(result, 1);
        Assert.True(rows[0].IsGroupDraw);
        Assert.False(rows[1].IsGroupDraw);
        Assert.Equal(0, _service.Remaining(selection[0], ""));
        Assert.Equal(2, _service.Remaining(first));
        Assert.Equal(1, _service.Remaining(other));
        var allGroups = DrawColumnSelection.Create([first, other], drawGroups: true);
        Assert.Equal(1, _service.Remaining(allGroups[0], ""));
        var next = await _service.DrawSelectedAsync(allGroups, 1, "", TestContext.Current.CancellationToken);
        Assert.Equal("B", Assert.Single(next[0].Students).Group);
        _service.Reset(selection[0]);
        Assert.Equal("A", Assert.Single(_service.Preview(allGroups[0], "").Students).Group);
    }

    [Fact]
    public async Task GroupDrawIsRolledBackIfAnotherListCannotCommit()
    {
        var first = AddStudents("groups");
        Assert.True(_catalog.ReplaceStudents(first.Name, [new Student { Name = "one", Group = "A" }]));
        var selection = DrawColumnSelection.Create([first, AddPrizes("broken")], drawGroups: true);
        Directory.CreateDirectory(Utils.GetFilePath("TEMP", "draw_record_1_broken.json"));
        await Assert.ThrowsAnyAsync<Exception>(() => _service.DrawSelectedAsync(
            selection, 1, "", TestContext.Current.CancellationToken));
        Assert.Equal(1, _service.Remaining(selection[0], ""));
        var profiles = _provider.GetRequiredService<IProfileService>();
        profiles.LoadStudentProfile(first.Name);
        Assert.Equal(0, profiles.CurrentStudentHistory!.TotalStats);
        Assert.Empty(_provider.GetRequiredService<DrawProofExportService>().EnumerateProofPaths());
    }

    [Fact]
    public async Task LastColumnWriteFailure_RestoresEarlierProfilesAndDoesNotPublishOrCount()
    {
        var first = AddStudents("first");
        var second = AddStudents("second");
        var broken = AddPrizes("broken");
        // A directory in place of the temporary prize file fails the final atomic rename.
        Directory.CreateDirectory(Utils.GetFilePath("TEMP", "draw_record_1_broken.json"));
        await Assert.ThrowsAnyAsync<Exception>(() => _service.DrawAsync(
            [first, second, broken], 1, "", TestContext.Current.CancellationToken));

        var profiles = _provider.GetRequiredService<IProfileService>();
        Assert.Null(profiles.StudentListConfig);
        Assert.Null(profiles.PrizeListConfig);
        foreach (var roster in new[] { first, second })
        {
            Assert.Equal(2, _service.Remaining(roster));
            profiles.LoadStudentProfile(roster.Name);
            Assert.Equal(0, profiles.CurrentStudentHistory!.TotalStats);
        }
        Assert.Empty(_provider.GetRequiredService<IOverviewStatisticsService>().Load().RollCall);
        Assert.Empty(_provider.GetRequiredService<DrawProofExportService>().EnumerateProofPaths());
    }

    private DrawListKey AddStudents(string name)
    {
        var key = new DrawListKey(name, false);
        Assert.True(_rules.Create(key, _rules.GetDefaults(false) with
        {
            AlgorithmId = "builtin.random", Repeat = DrawMode.NoRepeat, ClearRecord = ClearRecordMode.Cleared
        }));
        Assert.True(_catalog.ReplaceStudents(name, [new Student { Name = "one" }, new Student { Name = "two" }]));
        return key;
    }

    private DrawListKey AddPrizes(string name, int count = 2)
    {
        var key = new DrawListKey(name, true);
        Assert.True(_rules.Create(key, _rules.GetDefaults(true) with
        {
            AlgorithmId = "builtin.inventory", ClearRecord = ClearRecordMode.Cleared
        }));
        Assert.True(_catalog.ReplacePrizes(name, [new Prize { Name = "prize", Count = count }]));
        return key;
    }

    private static void SetRoot(string method, params object[] args) =>
        typeof(Utils).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args);

    public void Dispose()
    {
        _provider.Dispose();
        SetRoot("ResetDataRootForTests");
        _root.Dispose();
    }
}
