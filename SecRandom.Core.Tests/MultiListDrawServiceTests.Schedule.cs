using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Migrations;
using SecRandom.Core.Services.Profiles;
using SecRandom.Services.Draw;
using SecRandom.Services.Verification;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Tests;

public sealed partial class MultiListDrawServiceTests
{
    [Fact]
    public async Task ListMethods_ApplyOnlyTheirOwnColumnAndKeepTheOthersOnDisk()
    {
        var list = AddStudents("inline");
        var people = _catalog.LoadStudentList(list.Name)!.Students;
        var first = people[0].RecordId;
        var second = people[1].RecordId;
        void Select(string id) => _rules.Save(list, _rules.Get(list) with { AlgorithmId = id });
        Select(DrawModeCatalog.OrderId);
        var draft = _rules.GetSchedule(list)! with { RoundCount = 2 };
        draft.Round(1).Order = [second, first];
        draft.Round(1).Guaranteed = [first];
        draft.Round(1).Skipped = [first];
        draft.Excluded.Add(second);
        _rules.SaveSchedule(list, DrawModeCatalog.OrderId, draft);
        Assert.Empty(Store.LoadAll());
        Assert.Equal(2, _service.Remaining(list));
        var quick = _provider.GetRequiredService<QuickDrawDrawService>();
        quick.SwitchList(list.Name);
        var candidates = quick.GetCandidatesForDraw(list.Name, "");
        Assert.Equal(second, quick.PrepareOrchestrationPlan(list.Name, candidates, "", null)!.Order[0].RecordId);
        var draw = Assert.Single(await _service.DrawAsync([list], 1, "", Token));
        Assert.Equal(second, Assert.Single(draw.Students).RecordId);
        var playback = _provider.GetRequiredService<ProofPlaybackService>();
        var proof = Assert.Single(Assert.Single(playback.LoadDateGroups(Token)).Documents);
        Assert.Equal(DrawModeCatalog.OrderId, proof.RosterMethod);
        var replay = Assert.IsType<ProofPlaybackDocument>(playback.TryLoad(proof.Path));
        Assert.True(replay.IsLocallyVerified);
        Assert.Equal(second, Assert.Single(replay.Results).RecordId);
        Assert.Equal(first, Assert.Single(Roll.GetSnapshot("", "", listName: list.Name).Remaining).RecordId);
        Records.ResetStudentList(list.Name);
        Select(DrawModeCatalog.GuaranteeId);
        Assert.Equal(first, quick.PrepareOrchestrationPlan(list.Name, candidates, "", null)!.Order[0].RecordId);
        Select(DrawModeCatalog.ExcludeId);
        Assert.Equal(first, Assert.Single(quick.GetEligibleCandidates(list.Name, "")).RecordId);
        Select(DrawModeCatalog.DeferId);
        Assert.Equal(second, Assert.Single(quick.GetEligibleCandidates(list.Name, "")).RecordId);
        quick.Reset(list.Name);
        Assert.Equal(2, _service.Remaining(list));
        Select("builtin.random");
        Assert.Equal(second, _rules.GetSchedule(list)!.Round(1).Order[0]);
    }

    [Fact]
    public async Task ListMethods_PreserveLayoutFieldsAndIgnoreHiddenStockAndWeights()
    {
        var key = AddPrizes("ordered", 4);
        Assert.True(_catalog.ReplacePrizes(key.Name, [new Prize { Name = "A", Weight = 100, Count = 4 },
            new Prize { Name = "B", Weight = 0, Count = 0 }]));
        var prizes = _catalog.LoadPrizeList(key.Name)!.Prizes;
        _rules.Save(key, _rules.Get(key) with { AlgorithmId = DrawModeCatalog.OrderId });
        var schedule = _rules.GetSchedule(key)!;
        schedule.Round(1).Order = [prizes[1].RecordId];
        _rules.SaveSchedule(key, DrawModeCatalog.OrderId, schedule);
        Assert.Equal(2, _service.Remaining(key));
        var result = Assert.Single(await _service.DrawAsync([key], 2, "", Token));
        Assert.Equal(new[] { "B", "A" }, result.Prizes.Select(p => p.Name));
        var playback = _provider.GetRequiredService<ProofPlaybackService>();
        var proof = Assert.Single(Assert.Single(playback.LoadDateGroups(Token)).Documents);
        Assert.Equal(DrawModeCatalog.OrderId, proof.RosterMethod);
        var replay = Assert.IsType<ProofPlaybackDocument>(playback.TryLoad(proof.Path));
        Assert.True(replay.IsLocallyVerified);
        Assert.Equal(result.Prizes.Select(p => p.RecordId), replay.Results.Select(r => r.RecordId));
        Assert.Empty(Store.LoadAll());
        Assert.Equal(4, _catalog.LoadPrizeList(key.Name)!.Prizes[0].Count);
    }

    [Fact]
    public async Task ListMethods_GuaranteesFollowSelectionOrderAndExclusionsCanEmptyTheList()
    {
        var key = AddStudents("priority");
        var people = _catalog.LoadStudentList(key.Name)!.Students;
        _rules.Save(key, _rules.Get(key) with { AlgorithmId = DrawModeCatalog.GuaranteeId });
        var draft = _rules.GetSchedule(key)! with { RoundCount = 2 };
        draft.Round(1).Guaranteed = [people[1].RecordId, people[0].RecordId];
        draft.Round(2).Guaranteed = [people[0].RecordId];
        draft.Excluded.AddRange(people.Select(person => person.RecordId));
        _rules.SaveSchedule(key, DrawModeCatalog.GuaranteeId, draft);
        var first = Assert.Single(await _service.DrawAsync([key], 1, "", Token));
        Assert.Equal(people[1].RecordId, Assert.Single(first.Students).RecordId);
        var second = Assert.Single(await _service.DrawAsync([key], 1, "", Token));
        Assert.Equal(people[0].RecordId, Assert.Single(second.Students).RecordId);
        Assert.Equal(2, Roll.GetSnapshot("", "", listName: key.Name).ActiveOrchestration!.Round);
        _rules.Save(key, _rules.Get(key) with { AlgorithmId = DrawModeCatalog.ExcludeId });
        Assert.Equal(0, _service.Remaining(key));
        Assert.Empty(Roll.GetSnapshot("", "", listName: key.Name).Remaining);
        _rules.Save(key, _rules.Get(key) with { AlgorithmId = DrawModeCatalog.GuaranteeId });
        var next = Assert.Single(await _service.DrawAsync([key], 1, "", Token));
        Assert.Equal(people[0].RecordId, Assert.Single(next.Students).RecordId);
    }

    [Fact]
    public void ListMethods_LegacyUpgradeKeepsCursorAndDoesNotOverwriteNewVersions()
    {
        var list = AddStudents("original");
        var profile = Arrange(list, deferAll: true);
        Store.SaveRuntime(new() { ProfileId = profile.Id, Round = 2 });
        ProfileMigrations.MigrateRosterRules(Config.Data, NullLogger.Instance);
        var saved = _rules.GetSchedule(list)!;
        Assert.Equal(profile.Id, saved.Id);
        Assert.Equal(2, saved.Round(1).Skipped.Count);
        Assert.Equal(2, Roll.GetSnapshot("", "", listName: list.Name).ActiveOrchestration!.Round);
        var version = _catalog.GetStudentListVersions(list.Name).First();
        saved.Round(1).Skipped.Clear();
        _rules.SaveSchedule(list, DrawModeCatalog.OrchestratedOptionId, saved);
        ProfileMigrations.MigrateRosterRules(Config.Data, NullLogger.Instance);
        Assert.Empty(_rules.GetSchedule(list)!.Round(1).Skipped);
        Assert.True(_catalog.RestoreStudentListVersion(list.Name, version.VersionId));
        Assert.Equal(2, _rules.GetSchedule(list)!.Round(1).Skipped.Count);
    }
}
