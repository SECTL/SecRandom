using System.Collections.ObjectModel;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Interfaces;
using SecRandom.Core.Models;
using SecRandom.Core.Models.Draw;
using SecRandom.Core.Models.Verification;
using SecRandom.Core.Models.SubConfigs.Picking;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Draw;
using SecRandom.Core.Services.Verification;
using SecRandom.Shared.Abstraction;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Tests;

public sealed class FairDrawAlgorithmTests
{
    [Fact]
    public void AssignmentOverride_UsesTheRequestedStrategyAndHalfRepeatLimitInProof()
    {
        var first = new Student { Name = "First", RecordId = Guid.NewGuid() };
        var second = new Student { Name = "Second", RecordId = Guid.NewGuid() };
        var config = CreateConfig(new() { Mode = FairDrawMode.RandomFirst });
        config.RollCallSettings.DrawMode = DrawMode.Orchestrated;
        config.RollCallSettings.HalfRepeat = 3;
        config.RollCallSettings.AlgorithmId = "builtin.random";
        var history = new StudentHistory { Students = { [first.RecordId.ToString("D")] = new History { TotalCount = 1 } } };
        using var host = CreateHost(config, new TestProfileService(history, new() { Students = [first, second] }));
        var input = CreateEngine(host).CreateStudentVerificationInput(1, [first, second], DrawSettingsType.RollCall,
            drawModeOverride: DrawMode.HalfRepeat, drawTypeOverride: DrawType.Fair);
        Assert.Equal(VerificationAlgorithmProfile.StudentFairHalfRepeat, input.AlgorithmProfile);
        Assert.Equal(second.RecordId, Assert.Single(input.Candidates, c => c.WeightMicros > 0).RecordId);
        using var audit = JsonDocument.Parse(input.AuditPayload);
        Assert.Equal(3, audit.RootElement.GetProperty("fairness").GetProperty("halfRepeatLimit").GetInt32());
    }

    [Theory]
    [InlineData("builtin.random")]
    [InlineData("builtin.fair")]
    public void PreparedMembers_DuplicateRecordCannotWinTwiceButNamesMayMatch(string algorithm)
    {
        var first = new Student { Name = "Same", RecordId = Guid.NewGuid() };
        var duplicate = new Student { Name = "Alias", RecordId = first.RecordId };
        var second = new Student { Name = "Same", RecordId = Guid.NewGuid() };
        Student[] prepared = [first, duplicate, second];
        var config = CreateConfig(new());
        config.RollCallSettings.AlgorithmId = algorithm;
        using var host = CreateHost(config, new TestProfileService(new(), new() { Students = [first, second] }));
        var engine = CreateEngine(host, new WeightedScriptedRandomSource(0, 0));
        var result = engine.DrawPreparedStudents(2, prepared, DrawSettingsType.RollCall);
        Assert.Equal([first, second], result.Result);
        var input = engine.CreateStudentVerificationInput(2, prepared, DrawSettingsType.RollCall);
        Assert.Equal(2, input.Candidates.Count);
        Assert.All(input.Candidates, candidate => Assert.Equal(0u, candidate.OccurrenceIndex));
    }

    [Theory]
    [InlineData(FairDrawMode.UniformFirst)]
    [InlineData(FairDrawMode.RandomFirst)]
    public void FairDraw_ShieldedMembersCannotTakeUpBatchSlots(FairDrawMode mode)
    {
        var fresh = new Student { Name = "Fresh", RecordId = Guid.NewGuid() };
        var recent = new Student { Name = "Recent", RecordId = Guid.NewGuid() };
        var older = new Student { Name = "Older", RecordId = Guid.NewGuid() };
        var students = new StudentList { Students = [older, recent, fresh] };
        var history = new StudentHistory
        {
            Students =
            {
                [recent.RecordId.ToString("D")] = new History { TotalCount = 1, LastDrawnTime = DateTime.Now },
                [older.RecordId.ToString("D")] = new History { TotalCount = 2, LastDrawnTime = DateTime.Now.AddDays(-1) }
            }
        };
        var config = CreateConfig(new FairDrawSettingsConfig { Mode = mode, ShieldEnabled = true, ShieldTime = 10 });
        config.RollCallSettings.DrawMode = DrawMode.Repeat;
        using var host = CreateHost(config, new TestProfileService(history, students));
        var engine = CreateEngine(host, new WeightedScriptedRandomSource(0));

        var draw = engine.DrawPreparedStudents(2, students.Students, DrawSettingsType.RollCall);
        Assert.Equal(DrawStatus.Success, draw.Status);
        Assert.Equal([fresh, older], draw.Result);
        var input = engine.CreateStudentVerificationInput(2, students.Students, DrawSettingsType.RollCall);
        Assert.Equal(fresh.RecordId, Assert.Single(input.Candidates, c => c.IsGuaranteed).RecordId);
        Assert.Equal(2, input.Candidates.Count(c => c.WeightMicros > 0));
        Assert.DoesNotContain(input.Candidates, c => c.RecordId == recent.RecordId && c.WeightMicros > 0);
    }

    [Theory]
    [InlineData(1e20, 1)]
    [InlineData(double.MaxValue, double.MaxValue)]
    public void WeightedDraw_LargeWeightsStillFillEverySlot(double first, double second)
    {
        var engine = new WeightedDrawEngine<string>(new WeightedScriptedRandomSource(0, 0.75, 0));
        var result = engine.Draw(new DrawRequest<string>
        {
            Count = 3,
            Candidates = [new() { Candidate = "a", Weight = first }, new() { Candidate = "b", Weight = second },
                new() { Candidate = "zero", Weight = 0 }, new() { Candidate = "c", Weight = second }]
        });
        Assert.Equal(DrawStatus.Success, result.Status);
        Assert.Equal(["a", "c", "b"], result.Result);
    }

    [Fact]
    public void PanLottery_LegacyTypeUsesWeightsWithoutExpandingInventory()
    {
        var first = new Prize { Name = "A", RecordId = Guid.NewGuid(), Count = 6, Weight = 1 };
        var second = new Prize { Name = "B", RecordId = Guid.NewGuid(), Count = 0, Weight = 9 };
        var config = CreateConfig(new FairDrawSettingsConfig());
        config.LotterySettings.DrawType = LotteryDrawType.Pan;
        using var host = CreateHost(config, new TestProfileService(new(), new(), new() { Prizes = [first, second] }));
        var engine = CreateEngine(host, new WeightedScriptedRandomSource(0.5));
        Assert.Same(second, Assert.Single(engine.DrawPrize(1, _ => true).Result));
        var input = engine.CreatePrizeVerificationInput(2, new Dictionary<string, int>());
        Assert.Equal(2, input.Candidates.Count);
        Assert.Equal(9_000_000, Assert.Single(input.Candidates, c => c.RecordId == second.RecordId).WeightMicros);
    }

    [Theory]
    [InlineData(1e-30, 2e-30)]
    [InlineData(1e300, 2e300)]
    public void WeightedPrizes_FreezeExtremeValuesTogetherAndPreserveRatios(double a, double b)
    {
        var first = new Prize { Name = "A", Weight = a };
        var second = new Prize { Name = "B", Weight = b };
        var config = CreateConfig(new());
        config.LotterySettings.DrawType = LotteryDrawType.Pan;
        config.LotterySettings.AlgorithmId = "builtin.weighted";
        using var host = CreateHost(config, new TestProfileService(new(), new(), new() { Prizes = [first, second] }));
        var input = CreateEngine(host).CreatePrizeVerificationInput(2, new Dictionary<string, int>());
        var weights = input.Candidates.ToDictionary(c => c.RecordId, c => c.WeightMicros);
        Assert.True(weights[first.RecordId] > 0);
        Assert.Equal(2, (double)weights[second.RecordId] / weights[first.RecordId], 9);
        Assert.True(weights.Values.Sum() > 0);
    }

    [Theory]
    [InlineData(DrawSettingsType.RollCall)]
    [InlineData(DrawSettingsType.QuickDraw)]
    public void LegacyRandom_EmptyAlgorithmIdHonorsRandomType(DrawSettingsType channel)
    {
        var config = CreateConfig(new());
        config.RollCallSettings.DrawType = config.QuickDrawSettings.DrawType = DrawType.Random;
        config.RollCallSettings.AlgorithmId = config.QuickDrawSettings.AlgorithmId = "";
        var a = new Student { Name = "A", RecordId = Guid.NewGuid() };
        var b = new Student { Name = "B", RecordId = Guid.NewGuid() };
        var history = new StudentHistory { Students = { [a.RecordId.ToString("D")] = new History { TotalCount = 3 } } };
        using var host = CreateHost(config, new TestProfileService(history, new() { Students = [a, b] }));
        var input = CreateEngine(host).CreateStudentVerificationInput(1, [a, b], channel);
        Assert.Equal(VerificationSamplingMode.WeightedWithoutReplacement, input.SamplingMode);
        Assert.Equal(2, input.Candidates.Count);
        Assert.All(input.Candidates, c => Assert.Equal(1_000_000, c.WeightMicros));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void InventoryLottery_RejectsInvalidCount(int count)
    {
        using var host = CreateHost(CreateConfig(new()), new TestProfileService(new(), new(),
            new() { Prizes = [new Prize { Name = "A", Count = 2 }] }));
        var engine = CreateEngine(host);
        Assert.Equal(DrawStatus.Failure, engine.DrawPrize(count, _ => true).Status);
        Assert.Equal(DrawStatus.Failure, engine.DrawPrizeWithTemporaryCounts(count, _ => true, new Dictionary<string, int>()).Status);
    }

    [Theory]
    [InlineData(FairDrawMode.UniformFirst, DrawSettingsType.RollCall, true)]
    [InlineData(FairDrawMode.RandomFirst, DrawSettingsType.QuickDraw, true)]
    [InlineData(FairDrawMode.RandomFirst, DrawSettingsType.RollCall, false)]
    public void FairDraw_MissingHistoryComesBeforeRepeatsEvenWhenAverageIsOne(
        FairDrawMode mode, DrawSettingsType channel, bool legacyWeighting)
    {
        var once = new Student { Name = "Once", RecordId = Guid.NewGuid() };
        var twice = new Student { Name = "Twice", RecordId = Guid.NewGuid() };
        var fresh = new Student { Name = "Fresh", RecordId = Guid.NewGuid() };
        var students = new StudentList { Students = [once, twice, fresh] };
        var history = new StudentHistory
        {
            Students =
            {
                [once.RecordId.ToString("D")] = new History { TotalCount = 1 },
                [twice.RecordId.ToString("D")] = new History { TotalCount = 2 }
            }
        };
        var config = CreateConfig(new FairDrawSettingsConfig { Mode = mode, FairDraw = legacyWeighting });
        config.RollCallSettings.DrawMode = config.QuickDrawSettings.DrawMode = DrawMode.Repeat;
        using var host = CreateHost(config, new TestProfileService(history, students));
        var engine = CreateEngine(host, new WeightedScriptedRandomSource(0, 0));

        Assert.Same(fresh, Assert.Single(engine.DrawStudent(1, _ => true, channel).Result));
        Assert.Same(fresh, Assert.Single(engine.DrawPreparedStudents(1, students.Students, channel).Result));
        var input = engine.CreateStudentVerificationInput(1, students.Students, channel);
        Assert.Equal(fresh.RecordId, Assert.Single(input.Candidates, item => item.WeightMicros > 0).RecordId);
        Assert.DoesNotContain(input.Candidates, item => item.IsGuaranteed);
    }

    [Theory]
    [InlineData(FairDrawMode.UniformFirst, DrawSettingsType.RollCall)]
    [InlineData(FairDrawMode.RandomFirst, DrawSettingsType.QuickDraw)]
    public void FairDraw_BatchTakesEveryUndrawnMemberInScopeBeforeFillingRemainingPlaces(
        FairDrawMode mode, DrawSettingsType channel)
    {
        var students = Enumerable.Range(0, 5)
            .Select(i => new Student { Name = i.ToString(), RecordId = Guid.NewGuid() }).ToList();
        var history = new StudentHistory();
        foreach (var student in students.Take(4))
            history.Students[student.RecordId.ToString("D")] = new History
            {
                TotalCount = 1,
                Histories = [new HistoryItem { HistoryGroup = student == students[3] ? "B" : "A" }]
            };
        var config = CreateConfig(new FairDrawSettingsConfig { Mode = mode });
        config.RollCallSettings.DrawMode = config.QuickDrawSettings.DrawMode = DrawMode.Repeat;
        using var host = CreateHost(config, new TestProfileService(history, new StudentList { Students = [.. students] }));
        var engine = CreateEngine(host, new WeightedScriptedRandomSource(0, 0, 0));
        var fresh = students.Skip(3).Select(student => student.RecordId).ToHashSet();

        var exact = engine.CreateStudentVerificationInput(2, students, channel, historyGroup: "A");
        Assert.True(fresh.SetEquals(exact.Candidates.Where(c => c.WeightMicros > 0).Select(c => c.RecordId)));
        Assert.DoesNotContain(exact.Candidates, c => c.IsGuaranteed);

        var local = engine.DrawPreparedStudents(3, students, channel, historyGroup: "A");
        Assert.True(local.IsSuccess);
        Assert.Equal(3, local.Result.Distinct().Count());
        Assert.True(fresh.SetEquals(local.Result.Take(2).Select(student => student.RecordId)));

        var input = engine.CreateStudentVerificationInput(3, students, channel, historyGroup: "A");
        Assert.True(fresh.SetEquals(input.Candidates.Where(c => c.IsGuaranteed).Select(c => c.RecordId)));
        using var audit = JsonDocument.Parse(input.AuditPayload);
        Assert.All(audit.RootElement.GetProperty("candidates").EnumerateArray(), candidate =>
            Assert.Equal(candidate.GetProperty("historyCount").GetInt32() == 0,
                candidate.GetProperty("IsGuaranteed").GetBoolean()));
        var winners = new ManagedVerificationKernel().Draw(input, new byte[32]).Winners;
        Assert.Equal(3, winners.Select(w => w.RecordId).Distinct().Count());
        Assert.True(fresh.SetEquals(winners.Take(2).Select(w => w.RecordId)));
    }

    [Theory]
    [InlineData(FairDrawMode.UniformFirst)]
    [InlineData(FairDrawMode.RandomFirst)]
    public void FairDraw_TwoBatchesOfThreeCoverFiveEligibleMembersBeforeFirstRepeat(FairDrawMode mode)
    {
        var students = new StudentList
        {
            Students = [.. Enumerable.Range(0, 6).Select(i => new Student
            {
                Name = i.ToString(), RecordId = Guid.NewGuid(), Exists = i != 0
            })]
        };
        var history = new StudentHistory();
        var config = CreateConfig(new FairDrawSettingsConfig { Mode = mode });
        config.RollCallSettings.DrawMode = DrawMode.Repeat;
        using var host = CreateHost(config, new TestProfileService(history, students));
        var engine = CreateEngine(host);
        var kernel = new ManagedVerificationKernel();
        Guid[] DrawBatch()
        {
            var input = engine.CreateStudentVerificationInput(3, students.Students, DrawSettingsType.RollCall);
            return kernel.Draw(input, new byte[32]).Winners.Select(w => w.RecordId).ToArray();
        }

        var first = DrawBatch();
        foreach (var id in first)
            history.Students[id.ToString("D")] = new History { TotalCount = 1 };
        var second = DrawBatch();

        Assert.Equal(5, first.Concat(second.Take(2)).Distinct().Count());
        Assert.Contains(second[2], first);
        Assert.DoesNotContain(students.Students[0].RecordId, first.Concat(second));
    }

    [Fact]
    public void FairDraw_ExcludesAboveAverageCandidatesWhenLowerCandidatesCanSatisfyDraw()
    {
        var low = new Student { Name = "Low", RecordId = Guid.NewGuid() };
        var average = new Student { Name = "Average", RecordId = Guid.NewGuid() };
        var high = new Student { Name = "High", RecordId = Guid.NewGuid() };
        var history = new StudentHistory
        {
            Students =
            {
                [low.RecordId.ToString("D")] = new History { TotalCount = 0 },
                [average.RecordId.ToString("D")] = new History { TotalCount = 2 },
                [high.RecordId.ToString("D")] = new History { TotalCount = 4 }
            }
        };
        var config = CreateConfig(new FairDrawSettingsConfig
        {
            FairDraw = true,
            FairDrawGroup = false,
            FairDrawGender = false,
            FairDrawTime = false,
            ColdStartEnabled = false,
            EnableAvgGapProtection = true,
            GapThreshold = 10,
            MinWeight = 0,
            MaxWeight = 10
        });
        var students = new StudentList { Students = [low, average, high] };

        using var host = CreateHost(config, new TestProfileService(history, students));
        var engine = CreateEngine(host);

        var localResult = engine.DrawPreparedStudents(1, [low, average, high], DrawSettingsType.RollCall);
        var verificationInput = engine.CreateStudentVerificationInput(1, [low, average, high], DrawSettingsType.RollCall);

        Assert.True(localResult.IsSuccess);
        Assert.DoesNotContain(high, localResult.Result);
        Assert.DoesNotContain(verificationInput.Candidates, candidate => candidate.RecordId == high.RecordId);
        using var audit = JsonDocument.Parse(verificationInput.AuditPayload);
        Assert.Equal("secrandom-anonymous-audit/v2", audit.RootElement.GetProperty("format").GetString());
        Assert.All(audit.RootElement.GetProperty("candidates").EnumerateArray(), candidate =>
            Assert.True(Guid.TryParse(candidate.GetProperty("recordId").GetString(), out _)));
        Assert.True(audit.RootElement.GetProperty("fairness").GetProperty("averageGapProtectionApplied").GetBoolean());
        Assert.Equal(3, audit.RootElement.GetProperty("fairness").GetProperty("candidateCountBeforeAverageGapProtection").GetInt32());
        Assert.Equal(1, audit.RootElement.GetProperty("fairness").GetProperty("candidateCountAfterAverageGapProtection").GetInt32());
    }

    [Fact]
    public void CreateStudentVerificationInput_UsesCourseScopedBalanceWeights()
    {
        var groupA = new Student { Name = "A", Group = "A", RecordId = Guid.NewGuid() };
        var groupB = new Student { Name = "B", Group = "B", RecordId = Guid.NewGuid() };
        var history = new StudentHistory();
        history.GroupStats["A"] = 100;
        history.Students["legacy"] = new History
        {
            Histories = new ObservableCollection<HistoryItem>(
                Enumerable.Range(0, 10)
                    .Select(_ => new HistoryItem { CourseName = "数学", RecordGroup = "B" }))
        };
        var config = CreateConfig(new FairDrawSettingsConfig
        {
            FairDraw = true,
            FairDrawGroup = true,
            FairDrawGender = false,
            FairDrawTime = false,
            ColdStartEnabled = false,
            EnableAvgGapProtection = false,
            FrequencyWeight = 0,
            BaseWeight = 0,
            GroupWeight = 1,
            MinWeight = 0,
            MaxWeight = 10
        });
        var students = new StudentList { Students = [groupA, groupB] };

        using var host = CreateHost(config, new TestProfileService(history, students));

        var input = CreateEngine(host).CreateStudentVerificationInput(1, [groupA, groupB], DrawSettingsType.RollCall, "数学");

        Assert.Equal(
            input.Candidates.Single(candidate => candidate.RecordId == groupA.RecordId).WeightMicros,
            input.Candidates.Single(candidate => candidate.RecordId == groupB.RecordId).WeightMicros);
    }

    [Fact]
    public void MobileDesktopDefaultsPolicy_MatchesFreshDesktopDefaultFairWeights()
    {
        var first = new Student { Name = "First", RecordId = Guid.NewGuid(), Group = "A", Gender = "男" };
        var second = new Student { Name = "Second", RecordId = Guid.NewGuid(), Group = "B", Gender = "女" };
        var history = new StudentHistory
        {
            TotalStats = 20,
            Students =
            {
                [first.RecordId.ToString("D")] = new History { TotalCount = 3 },
                [second.RecordId.ToString("D")] = new History { TotalCount = 0 }
            },
            GroupStats =
            {
                ["A"] = 3,
                ["B"] = 0
            },
            GenderStatus =
            {
                ["男"] = 3,
                ["女"] = 0
            }
        };
        var config = CreateConfig(new FairDrawSettingsConfig());

        using var host = CreateHost(config, new TestProfileService(history, new StudentList { Students = [first, second] }));
        var engine = CreateEngine(host);

        var desktopWeights = engine.CalculateStudentWeight([first, second]);
        var mobileWeights = engine.CalculateStudentWeightWithMobileDesktopDefaults([first, second]);

        Assert.Equal(
            desktopWeights.Select(candidate => (candidate.Candidate.RecordId, candidate.Weight)),
            mobileWeights.Select(candidate => (candidate.Candidate.RecordId, candidate.Weight)));
    }

    [Fact]
    public void MobileDesktopDefaultsPolicy_IgnoresPersistedFairDrawSettings()
    {
        var first = new Student { Name = "First", RecordId = Guid.NewGuid(), Group = "A", Gender = "男" };
        var second = new Student { Name = "Second", RecordId = Guid.NewGuid(), Group = "B", Gender = "女" };
        var history = new StudentHistory
        {
            TotalStats = 20,
            Students =
            {
                [first.RecordId.ToString("D")] = new History { TotalCount = 5 },
                [second.RecordId.ToString("D")] = new History { TotalCount = 0 }
            }
        };
        var config = CreateConfig(new FairDrawSettingsConfig
        {
            FairDraw = false,
            FairDrawGroup = false,
            FairDrawGender = false,
            FairDrawTime = false,
            FrequencyFunction = FrequencyFunctionMode.Linear,
            EnableAvgGapProtection = false,
            ColdStartEnabled = false,
            BaseWeight = 9,
            MinWeight = 9,
            MaxWeight = 9,
            GroupWeight = 0,
            GenderWeight = 0,
            TimeWeight = 0
        });

        using var host = CreateHost(config, new TestProfileService(history, new StudentList { Students = [first, second] }));
        var engine = CreateEngine(host);

        var desktopWeights = engine.CalculateStudentWeight([first, second]);
        var mobileWeights = engine.CalculateStudentWeightWithMobileDesktopDefaults([first, second]);

        Assert.All(desktopWeights, candidate => Assert.Equal(9, candidate.Weight));
        Assert.NotEqual(
            desktopWeights.Select(candidate => candidate.Weight),
            mobileWeights.Select(candidate => candidate.Weight));
    }

    [Fact]
    public void RandomStudentVerification_UsesUniformSamplingProfile()
    {
        var first = new Student { Name = "First", RecordId = Guid.NewGuid() };
        var second = new Student { Name = "Second", RecordId = Guid.NewGuid() };
        var config = CreateConfig(new FairDrawSettingsConfig());
        config.RollCallSettings.DrawType = DrawType.Random;
        config.RollCallSettings.AlgorithmId = "builtin.random";
        config.RollCallSettings.DrawMode = DrawMode.HalfRepeat;
        config.RollCallSettings.HalfRepeat = 2;

        using var host = CreateHost(config, new TestProfileService(new StudentHistory(), new StudentList { Students = [first, second] }));

        var input = CreateEngine(host).CreateStudentVerificationInput(1, [first, second], DrawSettingsType.RollCall);

        Assert.Equal(VerificationSamplingMode.WeightedWithoutReplacement, input.SamplingMode);
        Assert.Equal(VerificationAlgorithmProfile.StudentRandomHalfRepeat, input.AlgorithmProfile);
        Assert.All(input.Candidates, candidate => Assert.Equal(1_000_000, candidate.WeightMicros));
    }

    [Fact]
    public void RandomMobileDraw_RemainsUnitWeightedAndScripted()
    {
        var first = new Student { Name = "First", RecordId = Guid.NewGuid() };
        var second = new Student { Name = "Second", RecordId = Guid.NewGuid() };
        var config = CreateConfig(new FairDrawSettingsConfig
        {
            FairDraw = false,
            BaseWeight = 99,
            MinWeight = 99,
            MaxWeight = 99,
            EnableAvgGapProtection = false,
            ColdStartEnabled = false,
            FairDrawGroup = false,
            FairDrawGender = false,
            FairDrawTime = false
        });
        config.RollCallSettings.DrawType = DrawType.Random;
        config.RollCallSettings.AlgorithmId = "builtin.random";

        using var host = CreateHost(config, new TestProfileService(new StudentHistory(), new StudentList { Students = [first, second] }));
        var engine = CreateEngine(host, new WeightedScriptedRandomSource(0.75));

        var output = engine.DrawPreparedStudents(1, [first, second], DrawSettingsType.RollCall);

        Assert.True(output.IsSuccess);
        Assert.Equal(second, output.Result.Single());
    }

    [Fact]
    public void CountLottery_UsesInventoryPermutationRatherThanPrizeWeights()
    {
        var first = new Prize { Name = "First", RecordId = Guid.NewGuid(), Count = 2, Weight = 100 };
        var second = new Prize { Name = "Second", RecordId = Guid.NewGuid(), Count = 1, Weight = 0.01 };
        var prizes = new PrizeList { Prizes = [first, second] };
        var config = CreateConfig(new FairDrawSettingsConfig());
        config.LotterySettings = new LotterySettingsConfig
        {
            DrawType = LotteryDrawType.Count,
            DrawMode = DrawMode.Repeat
        };

        using var host = CreateHost(config, new TestProfileService(new StudentHistory(), new StudentList(), prizes));
        var engine = CreateEngine(host, new ScriptedRandomSource(2, 0));

        var local = engine.DrawPrize(2, _ => true);
        var input = engine.CreatePrizeVerificationInput(2, new Dictionary<string, int>());

        Assert.True(local.IsSuccess);
        Assert.Equal([second, first], local.Result);
        Assert.Equal(VerificationSamplingMode.InventoryPermutation, input.SamplingMode);
        Assert.Equal(VerificationAlgorithmProfile.LotteryInventoryCount, input.AlgorithmProfile);
        Assert.All(input.Candidates, candidate => Assert.Equal(1_000_000, candidate.WeightMicros));
    }

    [Fact]
    public void RandomFirst_ZeroesAboveThresholdWeightsWithoutHardGate()
    {
        var low = new Student { Name = "Low", RecordId = Guid.NewGuid() };
        var average = new Student { Name = "Average", RecordId = Guid.NewGuid() };
        var high = new Student { Name = "High", RecordId = Guid.NewGuid() };
        var history = new StudentHistory
        {
            Students =
            {
                [low.RecordId.ToString("D")] = new History { TotalCount = 0 },
                [average.RecordId.ToString("D")] = new History { TotalCount = 2 },
                [high.RecordId.ToString("D")] = new History { TotalCount = 4 }
            }
        };
        var config = CreateConfig(new FairDrawSettingsConfig
        {
            FairDraw = true,
            FairDrawGroup = false,
            FairDrawGender = false,
            FairDrawTime = false,
            ColdStartEnabled = false,
            Mode = FairDrawMode.RandomFirst
        });
        var students = new List<Student> { low, average, high };

        using var host = CreateHost(config, new TestProfileService(history, new StudentList { Students = new ObservableCollection<Student>(students) }));
        var engine = CreateEngine(host);

        var weights = engine.CalculateStudentWeight(students);
        Assert.Equal(1.0, weights.Single(candidate => candidate.Candidate == low).Weight, 6);
        Assert.Equal(0.0, weights.Single(candidate => candidate.Candidate == average).Weight);
        Assert.Equal(0.0, weights.Single(candidate => candidate.Candidate == high).Weight);

        var input = engine.CreateStudentVerificationInput(1, students, DrawSettingsType.RollCall);
        using var audit = JsonDocument.Parse(input.AuditPayload);
        var fairness = audit.RootElement.GetProperty("fairness");

        Assert.False(fairness.GetProperty("averageGapProtectionApplied").GetBoolean());
        Assert.Equal(3, fairness.GetProperty("candidateCountAfterAverageGapProtection").GetInt32());

        // Random-first keeps the whole roster in the verification payload; the ceiling shows up as exact
        // zero weights instead of a shorter candidate list, which is what "no hard average gate" means.
        Assert.Equal(3, input.Candidates.Count);
        Assert.Single(input.Candidates.Where(candidate => candidate.WeightMicros > 0));
        Assert.Equal(0, input.Candidates.Single(candidate => candidate.RecordId == high.RecordId).WeightMicros);
        Assert.Equal(0, input.Candidates.Single(candidate => candidate.RecordId == average.RecordId).WeightMicros);
    }

    [Fact]
    public void RandomFirst_RelaxesThresholdToKeepRequiredCountDrawable()
    {
        var zero = new Student { Name = "Zero", RecordId = Guid.NewGuid() };
        var first = new Student { Name = "First", RecordId = Guid.NewGuid() };
        var second = new Student { Name = "Second", RecordId = Guid.NewGuid() };
        var third = new Student { Name = "Third", RecordId = Guid.NewGuid() };
        var history = new StudentHistory
        {
            Students =
            {
                [zero.RecordId.ToString("D")] = new History { TotalCount = 0 },
                [first.RecordId.ToString("D")] = new History { TotalCount = 10 },
                [second.RecordId.ToString("D")] = new History { TotalCount = 10 },
                [third.RecordId.ToString("D")] = new History { TotalCount = 10 }
            }
        };
        var config = CreateConfig(new FairDrawSettingsConfig
        {
            FairDraw = true,
            FairDrawGroup = false,
            FairDrawGender = false,
            FairDrawTime = false,
            ColdStartEnabled = false,
            Mode = FairDrawMode.RandomFirst
        });
        var students = new List<Student> { zero, first, second, third };

        using var host = CreateHost(config, new TestProfileService(history, new StudentList { Students = new ObservableCollection<Student>(students) }));
        var engine = CreateEngine(host);

        var input = engine.CreateStudentVerificationInput(2, students, DrawSettingsType.RollCall);
        var local = engine.DrawPreparedStudents(2, students, DrawSettingsType.RollCall);

        // The three tied members compete for only the second place.
        Assert.Equal(4, input.Candidates.Count);
        Assert.Equal(zero.RecordId, Assert.Single(input.Candidates, item => item.IsGuaranteed).RecordId);
        Assert.True(local.IsSuccess);
        Assert.Equal(2, local.Result.Count);
        Assert.Same(zero, local.Result[0]);
    }

    /// <summary>
    ///     Both modes run the same tiering formula; the mode only decides which pool it measures and how many
    ///     candidates must stay drawable. Uniform-first measures the gated pool, random-first measures the whole
    ///     roster and lets the above-average members fall to exactly zero.
    /// </summary>
    [Fact]
    public void UnifiedWeights_ShareTheSameTierFormulaAcrossModes()
    {
        var zero = new Student { Name = "Zero", RecordId = Guid.NewGuid() };
        var first = new Student { Name = "First", RecordId = Guid.NewGuid() };
        var second = new Student { Name = "Second", RecordId = Guid.NewGuid() };
        var third = new Student { Name = "Third", RecordId = Guid.NewGuid() };
        var history = new StudentHistory
        {
            Students =
            {
                [zero.RecordId.ToString("D")] = new History { TotalCount = 0 },
                [first.RecordId.ToString("D")] = new History { TotalCount = 1 },
                [second.RecordId.ToString("D")] = new History { TotalCount = 2 },
                [third.RecordId.ToString("D")] = new History { TotalCount = 3 }
            }
        };
        var students = new List<Student> { zero, first, second, third };

        var randomConfig = CreateConfig(new FairDrawSettingsConfig
        {
            FairDraw = true,
            FairDrawGroup = false,
            FairDrawGender = false,
            FairDrawTime = false,
            ColdStartEnabled = false,
            Mode = FairDrawMode.RandomFirst
        });
        using (var randomHost = CreateHost(randomConfig, new TestProfileService(history, new StudentList { Students = new ObservableCollection<Student>(students) })))
        {
            var randomEngine = CreateEngine(randomHost);
            var randomWeights = randomEngine.CalculateStudentWeight(students);

            // While somebody is still at zero the lead cap is one, so only the never-drawn member is drawable.
            Assert.Equal(1.0, randomWeights.Single(candidate => candidate.Candidate == zero).Weight, 6);
            Assert.Equal(0.0, randomWeights.Single(candidate => candidate.Candidate == first).Weight);
            Assert.Equal(0.0, randomWeights.Single(candidate => candidate.Candidate == second).Weight);
            Assert.Equal(0.0, randomWeights.Single(candidate => candidate.Candidate == third).Weight);
        }

        var uniformConfig = CreateConfig(new FairDrawSettingsConfig
        {
            FairDraw = true,
            FairDrawGroup = false,
            FairDrawGender = false,
            FairDrawTime = false,
            ColdStartEnabled = false,
            Mode = FairDrawMode.UniformFirst
        });
        using (var uniformHost = CreateHost(uniformConfig, new TestProfileService(history, new StudentList { Students = new ObservableCollection<Student>(students) })))
        {
            var uniformEngine = CreateEngine(uniformHost);

            var gated = uniformEngine.CreateStudentVerificationInput(1, students, DrawSettingsType.RollCall);
            Assert.Equal(zero.RecordId, Assert.Single(gated.Candidates).RecordId);

            var pool = new List<Student> { zero, first };
            var uniformWeights = uniformEngine.CalculateStudentWeight(pool);
            Assert.Equal(1.0, uniformWeights.Single(candidate => candidate.Candidate == zero).Weight);
            Assert.Equal(0.0, uniformWeights.Single(candidate => candidate.Candidate == first).Weight);

            var orderedWeights = uniformEngine.CalculateOrchestrationWeights(pool, "", null);
            Assert.Equal(0.666667, orderedWeights.Single(candidate => candidate.Candidate == zero).Weight, 6);
            Assert.Equal(0.333333, orderedWeights.Single(candidate => candidate.Candidate == first).Weight, 6);
        }
    }

    private static MainConfigModel CreateConfig(FairDrawSettingsConfig fairSettings)
    {
        return new MainConfigModel
        {
            FairDrawSettings = fairSettings,
            RollCallSettings = new RollCallSettingsConfig(),
            LotterySettings = new LotterySettingsConfig(),
            DefaultDrawSettings = new DefaultDrawSettingsConfig()
        };
    }

    /// <summary>
    ///     The anonymous audit payload declares which slice of the profile history it measured, and never the
    ///     course or group name itself (#294).
    /// </summary>
    [Fact]
    public void CreateStudentVerificationInput_DeclaresHistoryScopeWithoutLeakingNames()
    {
        var first = new Student { Name = "First", RecordId = Guid.NewGuid(), Group = "A" };
        var second = new Student { Name = "Second", RecordId = Guid.NewGuid(), Group = "B" };
        var history = new StudentHistory
        {
            Students =
            {
                [first.RecordId.ToString("D")] = new History
                {
                    TotalCount = 1,
                    Histories = new ObservableCollection<HistoryItem>(
                    [
                        new HistoryItem
                        {
                            CourseName = "数学",
                            HistoryGroup = "期末抽奖",
                            DrawTime = new DateTime(2026, 9, 1, 8, 0, 0)
                        }
                    ])
                }
            }
        };
        var config = CreateConfig(new FairDrawSettingsConfig
        {
            FairDraw = true,
            FairDrawGroup = false,
            FairDrawGender = false,
            FairDrawTime = false,
            ColdStartEnabled = false,
            EnableAvgGapProtection = false
        });
        var students = new StudentList { Students = [first, second] };

        using var host = CreateHost(config, new TestProfileService(history, students));
        var engine = CreateEngine(host);

        static string ReadScope(DrawEngine engine, StudentList students, string courseName, string? historyGroup)
        {
            var input = engine.CreateStudentVerificationInput(
                1,
                students.Students,
                DrawSettingsType.RollCall,
            courseName,
                rosterDigest: string.Empty,
                historyGroup: historyGroup);
            using var audit = JsonDocument.Parse(input.AuditPayload);
            return audit.RootElement.GetProperty("fairness").GetProperty("historyScope").GetString()!;
        }

        // 科目只作为记录元数据；只有记录组会改变权重历史范围。
        Assert.Equal("global", ReadScope(engine, students, string.Empty, null));
        Assert.Equal("global", ReadScope(engine, students, "数学", null));
        Assert.Equal("history-group", ReadScope(engine, students, string.Empty, "期末抽奖"));
        Assert.Equal("history-group", ReadScope(engine, students, string.Empty, string.Empty));
        Assert.Equal("history-group", ReadScope(engine, students, "数学", "期末抽奖"));

        // Only the scope name is uploaded: the audit payload must not carry the course or the group the user typed.
        // The check parses the document instead of scanning the raw bytes, because the serializer escapes non-ASCII
        // text and a substring test on the bytes would pass even while the name was uploaded.
        var scoped = engine.CreateStudentVerificationInput(
            1, students.Students, DrawSettingsType.RollCall, "数学",
            rosterDigest: string.Empty, historyGroup: "期末抽奖");
        using var scopedAudit = JsonDocument.Parse(scoped.AuditPayload);
        var uploadedText = CollectStrings(scopedAudit.RootElement).ToArray();
        Assert.DoesNotContain(uploadedText, text => text.Contains("期末抽奖", StringComparison.Ordinal));
        Assert.DoesNotContain(uploadedText, text => text.Contains("数学", StringComparison.Ordinal));

        static IEnumerable<string> CollectStrings(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.String:
                    yield return element.GetString()!;
                    break;
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    foreach (var value in CollectStrings(property.Value))
                        yield return value;
                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                    foreach (var value in CollectStrings(item))
                        yield return value;
                    break;
            }
        }
    }

    private static IHost CreateHost(MainConfigModel config, IProfileService profile)
    {
        return Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));
                services.AddSingleton<IProfileService>(profile);
                services.AddSingleton<ConfigServiceBase>(new TestConfigService(config));
                services.AddSingleton<MainConfigHandler>();
            })
            .Build();
    }

    private static DrawEngine CreateEngine(IHost host, IRandomSource? randomSource = null)
    {
        return new DrawEngine(
            host.Services.GetRequiredService<MainConfigHandler>(),
            host.Services.GetRequiredService<IProfileService>(),
            host.Services.GetRequiredService<ILogger<DrawEngine>>(),
            randomSource);
    }

    private sealed class ScriptedRandomSource(params int[] values) : IRandomSource
    {
        private readonly Queue<int> _values = new(values);

        public int NextInt32(int maxExclusive)
        {
            var value = _values.Dequeue();
            if (value < 0 || value >= maxExclusive)
                throw new InvalidOperationException("The test random value is outside the requested bound.");
            return value;
        }

        public double NextDouble() => throw new InvalidOperationException("Weighted sampling must not use NextDouble in this test.");
    }

    private sealed class WeightedScriptedRandomSource(params double[] values) : IRandomSource
    {
        private readonly Queue<double> _values = new(values);

        public int NextInt32(int maxExclusive) => throw new InvalidOperationException("This test uses weighted sampling.");

        public double NextDouble() => _values.Dequeue();
    }

    private sealed class TestConfigService(MainConfigModel config) : ConfigServiceBase
    {
        public override bool IsConfigExists<T>(T fallback) => true;
        public override T LoadConfig<T>(T fallback) => config is T typed ? typed : fallback;
        public override void SaveConfig<T>(T config) { }
        public override void DeleteConfig<T>(T config) { }
    }

    private sealed class TestProfileService(
        StudentHistory history,
        StudentList students,
        PrizeList? prizes = null,
        PrizeHistory? prizeHistory = null) : IProfileService
    {
        public StudentList? CurrentStudentList { get; } = students;
        public StudentHistory? CurrentStudentHistory { get; } = history;
        public PrizeList? CurrentPrizeList { get; } = prizes ?? new();
        public PrizeHistory? CurrentPrizeHistory { get; } = prizeHistory ?? new();
        public StudentListConfig? StudentListConfig => null;
        public StudentHistoryConfig? StudentHistoryConfig => null;
        public PrizeListConfig? PrizeListConfig => null;
        public PrizeHistoryConfig? PrizeHistoryConfig => null;
        public void LoadStudentProfile(string name, bool saveCurrent = true) { }
        public void LoadPrizeProfile(string name, bool saveCurrent = true) { }
        public void RecordStudentHistory(IReadOnlyList<Student> students, DateTime now, int requestedCount, string drawGroup = "", string drawGender = "", int drawMethod = 0, IReadOnlyDictionary<Student, double>? weights = null, string courseName = "", string? drawRoundId = null, string? historyGroup = null) { }
        public void RecordPrizeHistory(IReadOnlyList<Prize> prizes, DateTime now, int requestedCount, int drawMethod = 0, string? drawRoundId = null, string courseName = "", string? historyGroup = null) { }
        public void ClearCurrentStudentHistory() { }
        public void ClearCurrentPrizeHistory() { }
        public void SaveProfile() { }
    }

}
