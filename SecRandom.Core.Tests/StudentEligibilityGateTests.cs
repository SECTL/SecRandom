using System;
using System.Collections.Generic;
using System.Linq;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Services.Draw;
using SecRandom.Shared.Models.Profile;
using Xunit;

namespace SecRandom.Core.Tests;

/// <summary>
///     名单管理侧的门槛必须和抽取端同源：这组用例锁住六种模式的门槛与"谁被挡住"的判定。
/// </summary>
public class StudentEligibilityGateTests
{
    private static Student Student(string name) => new() { Name = name, RecordId = Guid.NewGuid() };

    private static EligibilityMember Member(Student student, int count) => new(student, count);

    [Fact]
    public void UniformFirst_UsesAverageGate_AndBlocksMembersAboveIt()
    {
        var a = Student("A");
        var b = Student("B");
        var c = Student("C");
        var pool = new List<EligibilityMember> { Member(a, 0), Member(b, 1), Member(c, 2) };

        var result = StudentEligibilityGate.AssessStudents(pool, DrawMode.NoRepeat, fairDraw: true,
            FairDrawMode.UniformFirst, halfRepeat: 1);

        // 平均值达到 1 也不能让 B 在 A 之前再被抽到。
        Assert.Equal(1.0, result.Average, 3);
        Assert.Equal(0, result.Threshold);
        Assert.Equal(EligibilityStatus.Warn, result.Status);
        Assert.True(result.IsBlocked(b));
        Assert.True(result.IsBlocked(c));
        Assert.False(result.IsBlocked(a));
    }

    [Fact]
    public void UniformFirst_KeepsEveryoneWhenCountsAreEven()
    {
        var a = Student("A");
        var b = Student("B");
        var pool = new List<EligibilityMember> { Member(a, 4), Member(b, 4) };

        var result = StudentEligibilityGate.AssessStudents(pool, DrawMode.NoRepeat, fairDraw: true,
            FairDrawMode.UniformFirst, halfRepeat: 1);

        Assert.Equal(EligibilityStatus.Allow, result.Status);
        Assert.Empty(result.Blocked);
    }

    [Fact]
    public void RandomFirst_BlocksAtTheDeficitCeiling()
    {
        var low = Student("Low");
        var high = Student("High");
        var pool = new List<EligibilityMember> { Member(low, 0), Member(high, 2) };

        var result = StudentEligibilityGate.AssessStudents(pool, DrawMode.NoRepeat, fairDraw: true,
            FairDrawMode.RandomFirst, halfRepeat: 1);

        // 最少 0 时只允许领先一档：ceiling = 1，门槛展示为 ceiling - 1 = 0。
        Assert.Equal(EligibilityStatus.Warn, result.Status);
        Assert.Equal(0, result.Threshold);
        Assert.True(result.IsBlocked(high));
    }

    [Fact]
    public void NoRepeat_BlocksAnyoneAlreadyDrawn()
    {
        var drawn = Student("Drawn");
        var fresh = Student("Fresh");
        var pool = new List<EligibilityMember> { Member(drawn, 1), Member(fresh, 0) };

        var result = StudentEligibilityGate.AssessStudents(pool, DrawMode.NoRepeat, fairDraw: false,
            FairDrawMode.UniformFirst, halfRepeat: 1);

        Assert.Equal(EligibilityStatus.Warn, result.Status);
        Assert.Equal(EligibilityReason.AboveRepeatLimit, result.Reason);
        Assert.Equal(1, result.Threshold);
        Assert.True(result.IsBlocked(drawn));
        Assert.False(result.IsBlocked(fresh));
    }

    [Fact]
    public void HalfRepeat_BlocksAtTheConfiguredLevel()
    {
        var a = Student("A");
        var b = Student("B");
        var pool = new List<EligibilityMember> { Member(a, 2), Member(b, 3) };

        var result = StudentEligibilityGate.AssessStudents(pool, DrawMode.HalfRepeat, fairDraw: false,
            FairDrawMode.UniformFirst, halfRepeat: 3);

        Assert.Equal(3, result.Threshold);
        Assert.True(result.IsBlocked(b));
        Assert.False(result.IsBlocked(a));
    }

    [Fact]
    public void RepeatAndOrchestrated_HaveNoGate()
    {
        var a = Student("A");
        var pool = new List<EligibilityMember> { Member(a, 99) };

        var repeat = StudentEligibilityGate.AssessStudents(pool, DrawMode.Repeat, fairDraw: false,
            FairDrawMode.UniformFirst, halfRepeat: 1);
        var orchestrated = StudentEligibilityGate.AssessStudents(pool, DrawMode.Orchestrated, fairDraw: true,
            FairDrawMode.UniformFirst, halfRepeat: 1);

        Assert.Equal(EligibilityStatus.Allow, repeat.Status);
        Assert.Equal(EligibilityReason.UnlimitedRepeat, repeat.Reason);
        Assert.Equal(EligibilityStatus.Allow, orchestrated.Status);
        Assert.Equal(EligibilityReason.Orchestrated, orchestrated.Reason);
    }

    [Fact]
    public void AllMembersBlocked_IsABlockNotAWarn()
    {
        var a = Student("A");
        var b = Student("B");
        var pool = new List<EligibilityMember> { Member(a, 2), Member(b, 2) };

        var result = StudentEligibilityGate.AssessStudents(pool, DrawMode.NoRepeat, fairDraw: false,
            FairDrawMode.UniformFirst, halfRepeat: 1);

        Assert.Equal(EligibilityStatus.Block, result.Status);
        Assert.Equal(2, result.Blocked.Count);
    }

    [Fact]
    public void EmptyPool_IsABlock()
    {
        var result = StudentEligibilityGate.AssessStudents([], DrawMode.NoRepeat, fairDraw: true,
            FairDrawMode.UniformFirst, halfRepeat: 1);

        Assert.Equal(EligibilityStatus.Block, result.Status);
        Assert.Equal(EligibilityReason.NoUsableCandidate, result.Reason);
    }

    [Fact]
    public void CountPrizes_BlockWhenRemainingQuantityIsZero()
    {
        var used = new Prize { Name = "Used", Count = 1, RecordId = Guid.NewGuid() };
        var available = new Prize { Name = "Available", Count = 2, RecordId = Guid.NewGuid() };
        var pool = new List<PrizeEligibilityMember>
        {
            new(used, 1),
            new(available, 1)
        };

        var result = StudentEligibilityGate.AssessPrizes(pool, LotteryDrawType.Count, DrawMode.Repeat, halfRepeat: 1);

        Assert.Equal(EligibilityStatus.Warn, result.Status);
        Assert.Equal(EligibilityReason.PrizeExhausted, result.Reason);
        Assert.True(result.IsBlocked(used));
        Assert.False(result.IsBlocked(available));
    }

    [Fact]
    public void PanPrizes_FollowRepeatThreshold()
    {
        var a = new Prize { Name = "A", RecordId = Guid.NewGuid() };
        var b = new Prize { Name = "B", RecordId = Guid.NewGuid() };
        var pool = new List<PrizeEligibilityMember> { new(a, 1), new(b, 0) };

        var result = StudentEligibilityGate.AssessPrizes(pool, LotteryDrawType.Pan, DrawMode.NoRepeat, halfRepeat: 1);

        Assert.Equal(EligibilityStatus.Warn, result.Status);
        Assert.Equal(EligibilityReason.AboveRepeatLimit, result.Reason);
        Assert.True(result.IsBlocked(a));
    }
}
