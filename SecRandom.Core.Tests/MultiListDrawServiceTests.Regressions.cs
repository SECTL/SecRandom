using Microsoft.Extensions.DependencyInjection;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Abstraction.Services.Messaging;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Orchestration;
using SecRandom.Core.Services.Orchestration;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Profiles;
using SecRandom.Services.Draw;
using SecRandom.Services.Verification;
using SecRandom.Services.ControlNode;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Core.Services.HistoryStore;
using SecRandom.Shared;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Tests;

public sealed partial class MultiListDrawServiceTests
{
    private IOrchestrationStore Store => _provider.GetRequiredService<IOrchestrationStore>();
    private IDrawTemporaryRecordService Records => _provider.GetRequiredService<IDrawTemporaryRecordService>();
    private RollCallDrawService Roll => _provider.GetRequiredService<RollCallDrawService>();
    private LotteryDrawService Lottery => _provider.GetRequiredService<LotteryDrawService>();
    private MainConfigHandler Config => _provider.GetRequiredService<MainConfigHandler>();
    private CancellationToken Token => TestContext.Current.CancellationToken;

    private OrchestrationProfile Arrange(DrawListKey key, bool excludeAll = false, bool deferAll = false)
    {
        _rules.Save(key, _rules.Get(key) with { AlgorithmId = DrawModeCatalog.OrchestratedOptionId });
        var profile = new OrchestrationProfile
        {
            Id = OrchestrationStore.NewId(),
            Name = "plan",
            RoundCount = 2,
            Target = key.IsPrize ? OrchestrationTarget.Lottery : OrchestrationTarget.RollCall,
            SourceListName = key.Name,
            IsActive = true,
            Members = key.IsPrize ? _catalog.LoadPrizeList(key.Name)!.Prizes.Select(p => new OrchestrationMember { RecordId = p.RecordId, Name = p.Name }).ToList()
                : _catalog.LoadStudentList(key.Name)!.Students.Select(s => new OrchestrationMember { RecordId = s.RecordId, Name = s.Name }).ToList()
        };
        foreach (var item in profile.Members)
        {
            if (excludeAll) profile.SetExcluded(item.RecordId, true);
            if (deferAll) profile.SetSkipped(profile.GetRound(1), item.RecordId, true);
        }
        Store.Save(profile);
        return profile;
    }

    [Fact]
    public async Task RenameKeepsOrchestrationExclusions()
    {
        var key = AddStudents("A");
        Arrange(key, excludeAll: true);
        Assert.Empty(await _service.DrawAsync([key], 1, "", Token));
        Assert.True(_catalog.RenameStudentList("A", "B"));
        Assert.Empty(await _service.DrawAsync([new("B", false)], 1, "", Token));
    }

    [Fact]
    public void RenameKeepsQuickDefault()
    {
        AddStudents("A");
        Config.Data.QuickDrawSettings.DefaultClass = "A";
        Assert.True(_catalog.RenameStudentList("A", "B"));
        Assert.Equal("B", Config.Data.QuickDrawSettings.DefaultClass);
    }

    [Fact]
    public void RenameKeepsCourseMapping()
    {
        var key = AddStudents("A");
        Config.Data.LinkageSettings.CourseRosterBindings = [new() { CourseName = "Math", DrawList = key, QuickDrawStudentListName = "A" }];
        Assert.True(_catalog.RenameStudentList("A", "B"));
        var match = SecRandom.Core.Services.Linkage.CourseRosterBindingResolver.ResolveDrawList(Config.Data.LinkageSettings.CourseRosterBindings, default, "Math");
        Assert.Equal("B", match?.Name);
    }

    [Fact]
    public async Task QuickAutoResetPreservesGroupProgress()
    {
        var key = AddStudents("A");
        Assert.True(_catalog.ReplaceStudents(key.Name, [new Student { Name = "one", Group = "G1" }, new Student { Name = "two", Group = "G2" }]));
        var quick = _provider.GetRequiredService<QuickDrawDrawService>();
        quick.SwitchList(key.Name);
        var drawn = await Roll.DrawAsync(new(key.Name, "", "", 1, "", null, true), Token);
        Assert.NotNull(drawn);
        Assert.Single(Records.GetGroupCounts(key.Name));
        Assert.NotNull(await quick.DrawAsync(new(key.Name, quick.GetCandidatesForDraw(key.Name, ""), 2, "", null), Token));
        Assert.True(quick.ResetRoundIfExhausted(key.Name, ""));
        Assert.Single(Records.GetGroupCounts(key.Name));
    }

    [Fact]
    public async Task AutomaticRoundResetsNotifyTheCorrectStoreEvenWithIdenticalNames()
    {
        var members = AddStudents("Same");
        var stock = AddPrizes("Same");
        var quick = _provider.GetRequiredService<QuickDrawDrawService>();
        quick.SwitchList(members.Name);
        var reset = new List<DrawListKey>();
        using var subscription = _provider.GetRequiredService<IPluginEventBus>()
            .Subscribe<DrawProgressReset>(e => reset.Add(e.List));
        Assert.NotNull(await Roll.DrawAsync(new(members.Name, "", "", 2, ""), Token));
        Assert.Equal(2, quick.GetCandidatesForDraw(members.Name, "").Count);
        Assert.Equal(members, Assert.Single(reset));
        reset.Clear();
        Assert.NotNull(await Roll.DrawAsync(new(members.Name, "", "", 2, ""), Token));
        Assert.True(Lottery.ResetExhaustedTemporaryRecords(members.Name, "", "", true, false, false, 0, 0, "", stock.Name));
        Assert.Equal(members, Assert.Single(reset));
        reset.Clear();
        _service.Reset(stock);
        Assert.Equal(stock, Assert.Single(reset));
    }

    [Fact]
    public async Task NumberResetPreservesRealListProgress()
    {
        var list = AddStudents(RollCallDrawService.NumberListName);
        Assert.Single(await _service.DrawAsync([list], 1, "", Token));
        Assert.Equal(1, _service.Remaining(list));
        Roll.ResetNumbers();
        Assert.Equal(1, _service.Remaining(list));
    }

    [Fact]
    public async Task LegacyNumberProgressSurvivesResetOfNamesakeList()
    {
        Assert.NotNull(await Roll.DrawNumbersAsync(new(1, 2, 1, ""), Token));
        var legacy = DrawFileMigration.RecordPath(RollCallDrawService.NumberListName, false);
        File.Move(Utils.GetPath("TEMP", "draw_record_numbers_members.json"), legacy);
        Records.ResetStudentList(RollCallDrawService.NumberListName);
        Assert.Equal(1, Roll.GetNumberSnapshot(1, 2).RemainingCount);
        Assert.Empty(Records.GetStudentCounts(RollCallDrawService.NumberListName, "", ""));
        Roll.ResetNumbers();
        Assert.Equal(2, Roll.GetNumberSnapshot(1, 2).RemainingCount);
    }

    [Fact]
    public async Task OrchestratedRemainingMatchesActualCapacity()
    {
        var key = AddStudents("A");
        Arrange(key);
        Assert.Single(await _service.DrawAsync([key], 1, "", Token));
        var stock = AddPrizes("P", 2);
        var advertised = _service.Remaining(key);
        Assert.Equal(2, _service.Remaining(stock));
        Assert.Empty(await _service.DrawAsync([key, stock], 2, "", Token));
        Assert.Equal(1, advertised);
    }

    [Fact]
    public async Task MultiListDeferredRoundCanAdvance()
    {
        var key = AddStudents("A");
        var profile = Arrange(key, deferAll: true);
        var stock = AddPrizes("B");
        Assert.Equal(1, Store.GetRuntime(profile).Round);
        Assert.Equal(2, (await _service.DrawAsync([key, stock], 1, "", Token)).Count);
        Assert.Equal(1, _service.Remaining(stock));
        Assert.Equal(2, Store.GetRuntime(profile).Round);
    }

    [Fact]
    public async Task SingleInventoryDeferredRoundCanAdvance()
    {
        var stock = AddPrizes("B");
        var profile = Arrange(stock, deferAll: true);
        Assert.Single(await _service.DrawAsync([stock], 1, "", Token));
        Assert.Equal(1, _service.Remaining(stock));
        Assert.Equal(2, Store.GetRuntime(profile).Round);
    }

    [Fact]
    public async Task InventoryTotalDoesNotOverflow()
    {
        var stock = AddPrizes("B");
        Assert.True(_catalog.ReplacePrizes(stock.Name,
            [new Prize { Name = "one", Count = 1_500_000_000 }, new Prize { Name = "two", Count = 1_500_000_000 }]));
        Assert.Equal(int.MaxValue, _service.Remaining(stock));
        Assert.Empty(await _service.DrawAsync([stock], 2, "", Token));
        Assert.Empty(Records.GetPrizeCounts(stock.Name));
        Assert.Single(Assert.Single(await _service.DrawAsync([stock], 1, "", Token)).Prizes);
        Arrange(stock);
        Assert.Equal(2, Assert.Single(await _service.DrawAsync([stock], 2, "", Token)).Prizes.Count);
    }

    [Fact]
    public async Task QuickEventUsesQuickChannel()
    {
        var key = AddStudents("A");
        var bus = new SecRandom.Core.Services.Messaging.PluginEventBus();
        var quick = ActivatorUtilities.CreateInstance<QuickDrawDrawService>(_provider, bus);
        string? channel = null;
        using var subscription = bus.Subscribe<SecRandom.Core.Abstraction.Services.Messaging.HostEvents.DrawCompleted>(evt => { channel = evt.Channel.ToString(); });
        quick.SwitchList(key.Name);
        Assert.NotNull(await quick.DrawAsync(new(key.Name, quick.GetCandidatesForDraw(key.Name, ""), 1, "", null), Token));
        Assert.Equal("QuickDraw", channel);
    }

    [Fact]
    public async Task QuickSnapshotHonorsInterveningRollCall()
    {
        var key = AddStudents("A");
        var quick = _provider.GetRequiredService<QuickDrawDrawService>();
        quick.SwitchList(key.Name);
        var frozen = quick.GetCandidatesForDraw(key.Name, "");
        var first = await Roll.DrawAsync(new(key.Name, "", "", 1, ""), Token);
        Assert.NotNull(first);
        var second = await quick.DrawAsync(new(key.Name, frozen, 2, "", null), Token);
        Assert.True(second == null || second.Students.All(s => s.RecordId != first.Students.Single().RecordId), "The same person was drawn twice");
    }

    [Fact]
    public void DuplicatePeopleRetainTheirOwnIdsOnReimport()
    {
        var key = AddStudents("A");
        Student[] Rows() => [new Student { Name = "same", Group = "A" }, new Student { Name = "same", Group = "B" }];
        Assert.True(_catalog.ReplaceStudents(key.Name, Rows()));
        var old = _catalog.LoadStudentList(key.Name)!.Students.ToDictionary(s => s.Group, s => s.RecordId);
        Assert.True(_catalog.ReplaceStudents(key.Name, Rows()));
        var updated = _catalog.LoadStudentList(key.Name)!.Students;
        Assert.All(updated, s => Assert.Equal(old[s.Group], s.RecordId));
    }

    [Fact]
    public void FilterOptionsMatchPersistedWhitespace()
    {
        var key = AddStudents("A");
        Assert.True(_catalog.ReplaceStudents(key.Name, [new Student { Name = "one", Group = " G " }]));
        var offered = Assert.Single(Roll.GetSnapshot("", "", listName: key.Name).Groups);
        Assert.Equal(1, Roll.GetSnapshot(offered, "", listName: key.Name).RemainingCount);
    }

    private sealed class ResetPresenter : IControlDrawResetPresenter
    {
        public RemoteDrawOutcome? EvaluateGate(ControlDrawResetRequest request) => null;
        public void ClearPresentation(ControlDrawResetRequest request) { }
    }
    private ControlDrawResetHandler ResetHandler => ActivatorUtilities.CreateInstance<ControlDrawResetHandler>(_provider, new ResetPresenter());

    [Fact]
    public async Task RemoteResetCountsGroupsItClears()
    {
        var key = AddStudents("G");
        Assert.True(_catalog.ReplaceStudents(key.Name, [new Student { Name = "one", Group = "G1" }, new Student { Name = "two", Group = "G2" }]));
        Assert.NotNull(await Roll.DrawAsync(new(key.Name, "", "", 1, "", null, true), Token));
        Assert.Single(Records.GetGroupCounts(key.Name));
        var result = ResetHandler.Apply(new("roll_call", key.Name));
        Assert.True(result.Ok);
        Assert.Empty(Records.GetGroupCounts(key.Name));
        Assert.Equal(1, result.Payload!.Value.GetProperty("cleared").GetInt32());
    }

    [Fact]
    public async Task DeferredAndPreviouslyDrawnCanFinishRound()
    {
        var key = AddStudents("A");
        Assert.True(_catalog.ReplaceStudents("A", [new Student { Name = "one", Group = "G1" }, new Student { Name = "two", Group = "G2" }]));
        var profile = Arrange(key);
        var second = profile.Members.Single(m => m.Name == "two");
        profile.SetSkipped(profile.GetRound(1), second.RecordId, true);
        Store.Save(profile);
        Assert.NotNull(await Roll.DrawAsync(new("A", "G1", "", 1, ""), Token));
        Assert.NotNull(await Roll.DrawAsync(new("A", "", "", 1, ""), Token));
        Assert.Equal(1, _service.Remaining(key));
        Assert.Equal(2, Store.GetRuntime(profile).Round);
    }

    [Fact]
    public async Task InvalidRangeCannotResetAnUnrelatedDraw()
    {
        Config.Data.RollCallSettings.DrawMode = DrawMode.NoRepeat;
        Assert.NotNull(await Roll.DrawNumbersAsync(new(1, 2, 1, ""), Token));
        var didReset = Roll.ResetNumbersIfExhausted(0, 200);
        Assert.Equal(1, Roll.GetNumberSnapshot(1, 2).RemainingCount);
        Assert.False(didReset);
    }

    private ControlRosterPushHandler Push => ActivatorUtilities.CreateInstance<ControlRosterPushHandler>(_provider);

    [Fact]
    public void FailedRenameDoesNotRecreateTargetAfterSave()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows file sharing semantics");
        var key = AddStudents("A");
        var profiles = _provider.GetRequiredService<IProfileService>();
        profiles.LoadStudentProfile("A");
        Config.Data.DefaultDrawList = key;
        Config.Data.RollCallSettings.DefaultClass = "A";
        Config.Save();
        using (var handle = new FileStream(Config.Data.ConfigFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var ex = Record.Exception(() => _catalog.RenameStudentList("A", "B"));
            Assert.NotNull(ex);
            Assert.True(ex is IOException or UnauthorizedAccessException, ex.ToString());
        }
        Assert.True(_catalog.StudentListExists("A"));
        Assert.False(_catalog.StudentListExists("B"));
        profiles.SaveProfile();
        Assert.False(_catalog.StudentListExists("B"));
        Assert.Equal(key, Config.Data.DefaultDrawList);
        Assert.Equal("A", profiles.StudentListConfig?.Name);
        Assert.Equal("A", Config.Data.RollCallSettings.DefaultClass);
    }

    [Fact]
    public void PushKeepsAllPreviousVersionsInBackupDirectory()
    {
        AddStudents("A");
        var handler = Push;
        for (int i = 1; i <= 4; i++)
            Assert.True(handler.Apply(new("A", "replace", false, [new("1", $"next{i}", "", "", true)])).Ok);
        Assert.Equal(4, Directory.GetFiles(Utils.GetDirectoryPath("backup", "roster"), "A_*.json").Length);
    }

    [Fact]
    public void PushReplaceRemovesUnspecifiedVoice()
    {
        var handler = Push;
        Assert.True(handler.Apply(new("A", "replace", false, [new("1", "same", "", "", true, SpecificVoiceAlias: "old")])).Ok);
        string? Voice() => ControlSpecificVoiceValues.Read(_catalog.LoadStudentList("A")!.Students.Single()).Alias;
        Assert.Equal("old", Voice());
        Assert.True(handler.Apply(new("A", "replace", false, [new("1", "same", "", "", true)])).Ok);
        Assert.Null(Voice());
    }

    [Fact]
    public void PushActivationUpdatesDefaultSelection()
    {
        var key = AddStudents("A");
        Config.Data.DefaultDrawList = key;
        Assert.True(Push.Apply(new("B", "replace", true, [new("1", "next", "", "", true)])).Ok);
        Assert.Equal("B", _provider.GetRequiredService<IProfileService>().StudentListConfig?.Name);
        Assert.Equal("B", Config.Data.RollCallSettings.DefaultClass);
        Assert.Equal("B", RosterSelection.ResolveDefault(Config.Data, [key, new("B", false)]).Name);
    }

    [Fact]
    public async Task NumberResetPreservesRealInventory()
    {
        var key = AddPrizes(LotteryDrawService.NumberPrizePoolName);
        Assert.Single(await _service.DrawAsync([key], 1, "", Token));
        Assert.Equal(1, _service.Remaining(key));
        Lottery.ResetNumbers("", "", "");
        Assert.Equal(1, _service.Remaining(key));
    }

    [Fact]
    public async Task ReimportDoesNotMakeDrawnNamesakesEligibleAgain()
    {
        var key = AddStudents("A");
        Student[] Rows() => [new Student { Name = "same", Group = "A" }, new Student { Name = "same", Group = "B" }];
        Assert.True(_catalog.ReplaceStudents(key.Name, Rows()));
        var drawn = await Roll.DrawAsync(new(key.Name, "B", "", 1, ""), Token);
        Assert.NotNull(drawn);
        Assert.Equal("B", drawn.Students.Single().Group);
        Assert.Equal(1, _service.Remaining(key));
        Assert.True(_catalog.ReplaceStudents(key.Name, Rows()));
        Assert.Equal(1, _service.Remaining(key));
    }

    private const SecRandom.Core.Enums.HistoryGroupKind Kind = SecRandom.Core.Enums.HistoryGroupKind.RollCall;
    private IProfileService Profiles => _provider.GetRequiredService<IProfileService>();
    private IHistoryGroupCatalog Groups => _provider.GetRequiredService<IHistoryGroupCatalog>();
    private string HistoryPath => ProfileHistoryPaths.DatabasePath("A", Kind);
    private int HistoryRows => Profiles.CurrentStudentHistory!.Students.Values.Sum(row => row.Histories.Count);

    [Fact]
    public async Task HistorySurvivesTransientReadFailure()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows file sharing semantics");
        AddStudents("A");
        AddStudents("B");
        Assert.NotNull(await Roll.DrawAsync(new("A", "", "", 1, ""), Token));
        Profiles.LoadStudentProfile("A");
        Assert.Equal(1, HistoryRows);
        using (var locked = new FileStream(HistoryPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Profiles.LoadStudentProfile("A");
        }
        var stored = ProfileHistoryDatabase.LoadStudentHistory("A", Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        Assert.Equal(1, stored.Students.Values.Sum(row => row.Histories.Count));
        Roll.SwitchList("B", false);
        Roll.SwitchList("A", false);
        Assert.Equal(1, HistoryRows);
    }

    [Fact]
    public void FailedHistoryGroupDeleteReportsFailure()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows file sharing semantics");
        AddStudents("A");
        Profiles.LoadStudentProfile("A");
        Assert.True(Groups.TryCreate(Kind, "A", "Math", out var e), e);
        Profiles.LoadStudentProfile("A");
        Assert.Contains("Math", Groups.GetGroupNames(Kind));
        Exception? err;
        using (var locked = new FileStream(HistoryPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            err = Record.Exception(() => Groups.Delete(Kind, "A", "Math"));
        }
        Assert.NotNull(err);
        Assert.Contains("Math", Groups.GetGroupNames(Kind));
        Profiles.LoadStudentProfile("A");
        Assert.Contains("Math", Groups.GetGroupNames(Kind));
    }

    private string RosterPath => ProfileRosterPaths.DatabasePath(SecRandom.Core.Enums.ProfileRosterKind.RollCall);

    [Fact]
    public void LockedInactiveHistoryCannotReportSuccessfulGroupDeletion()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows file sharing semantics");
        AddStudents("A");
        AddStudents("B");
        Profiles.LoadStudentProfile("A");
        Assert.True(Groups.TryCreate(Kind, "A", "Math", out var error), error);
        Roll.SwitchList("B", false);
        Assert.Equal("B", Profiles.StudentHistoryConfig?.Name);
        using (var locked = new FileStream(HistoryPath, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => Groups.Delete(Kind, "A", "Math"));
        Profiles.LoadStudentProfile("A");
        Assert.Contains("Math", Groups.GetGroupNames(Kind));
    }

    [Fact]
    public void MembersSurviveTransientReadFailure()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows file sharing semantics");
        AddStudents("A");
        AddStudents("B");
        Profiles.LoadStudentProfile("A");
        Assert.Equal(2, Profiles.CurrentStudentList!.Students.Count);
        using (var locked = new FileStream(RosterPath, FileMode.Open, FileAccess.Read, FileShare.None))
            Profiles.LoadStudentProfile("A");
        Assert.Equal(2, _catalog.LoadStudentList("A")!.Students.Count);
        Roll.SwitchList("B", false);
        Roll.SwitchList("A", false);
        var final = Profiles.CurrentStudentList!.Students.Count;
        Assert.Equal(2, final);
    }

    [Fact]
    public void SettingsSurviveTransientReadFailure()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows file sharing semantics");
        var key = AddStudents("A");
        Config.Data.DefaultDrawList = key;
        Config.Save();
        Config.Reload();
        Assert.Equal(key, Config.Data.DefaultDrawList);
        using (var locked = new FileStream(Config.Data.ConfigFilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            Config.Reload();
        var diskConfig = ActivatorUtilities.CreateInstance<MainConfigHandler>(_provider);
        Assert.Equal(key, diskConfig.Data.DefaultDrawList);
        Config.Save();
        Config.Reload();
        Assert.Equal(key, Config.Data.DefaultDrawList);
    }

    [Fact]
    public async Task UnreadableProgressDoesNotReadmitDrawnMember()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows file sharing semantics");
        var key = AddStudents("A");
        var drawn = await Roll.DrawAsync(new("A", "", "", 1, ""), Token);
        Assert.NotNull(drawn);
        Assert.Equal(1, _service.Remaining(key));
        var path = DrawFileMigration.RecordPath("A", false);
        IReadOnlyList<Student> remaining;
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            remaining = Roll.GetSnapshot("", "", listName: "A").Remaining;
        Assert.Equal(1, _service.Remaining(key));
        Assert.DoesNotContain(remaining, item => item.RecordId == drawn.Students.Single().RecordId);
    }

    [Fact]
    public async Task FailureReplacingReadableStockFileRollsBackPreviousColumn()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows file sharing semantics");
        var first = AddStudents("first");
        var stock = AddPrizes("stock");
        Records.ResetPrizeList(stock.Name);
        var path = DrawFileMigration.RecordPath(stock.Name, true);
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.Equal(2, _service.Remaining(stock));
        var error = await Record.ExceptionAsync(() => _service.DrawAsync([first, stock], 1, "", Token));
        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        Assert.Equal(2, _service.Remaining(first));
        Assert.Equal(2, _service.Remaining(stock));
        Profiles.LoadStudentProfile(first.Name);
        Assert.Equal(0, HistoryRows);
        Assert.Empty(_provider.GetRequiredService<DrawProofExportService>().EnumerateProofPaths());
    }

    [Fact]
    public async Task FailedBatchDoesNotAdvanceDeferredRoundOrPublishResults()
    {
        var first = AddStudents("first");
        var profile = Arrange(first, deferAll: true);
        var stock = AddPrizes("second", 1);
        Assert.Equal(2, _service.Remaining(first));
        Assert.Empty(await _service.DrawAsync([first, stock], 2, "", Token));
        Assert.Equal(1, Store.GetRuntime(profile).Round);
        Assert.Equal(2, _service.Remaining(first));
        Assert.Empty(_provider.GetRequiredService<DrawProofExportService>().EnumerateProofPaths());
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""{"scopes":{"*":{"records":{"id":null}}}}""")]
    [InlineData("""{"scopes":{"*":{"records":{"id":{"count":-1}}}}}""")]
    [InlineData("""{"groupCounts":{"G":-1}}""")]
    public async Task MalformedProgressBlocksDrawAndPreservesTheFile(string contents)
    {
        var key = AddStudents("A");
        var path = DrawFileMigration.RecordPath("A", false);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, contents, Token);
        Assert.Empty(Roll.GetSnapshot("", "", listName: key.Name).Remaining);
        Assert.False(Roll.ResetIfExhausted("", "", listName: key.Name));
        await Assert.ThrowsAnyAsync<IOException>(() => _service.DrawAsync([key], 1, "", Token));
        Assert.Equal(contents, await File.ReadAllTextAsync(path, Token));
    }
}
