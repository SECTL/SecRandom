using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Abstraction.Services.Pipeline;
using SecRandom.Core.Enums;
using SecRandom.Core.Models.Orchestration;
using SecRandom.Core.Services.Profiles;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Services.Draw;

internal sealed record DrawProgressReset(DrawListKey List);

public sealed record RollCallDrawSnapshot(
    IReadOnlyList<string> ListNames,
    IReadOnlyList<string> Groups,
    IReadOnlyList<string> Genders,
    IReadOnlyList<Student> Candidates,
    IReadOnlyList<Student> Remaining)
{
    internal bool TracksRound { get; init; }
    internal IReadOnlyDictionary<string, int>? TemporaryCounts { get; init; }
    public int TotalCount => Candidates.Count;
    public int RemainingCount => Remaining.Count;
    internal OrchestrationSelection? ActiveOrchestration { get; init; }
}

public sealed record RollCallDrawRequest(string ListName, string Group, string Gender, int Count, string CourseName,
    string? HistoryGroup = null, bool DrawGroups = false)
{
    internal string Tag { get; init; } = string.Empty;

    // Only the page which previewed this boundary may opt into a second proof.
    public int? NextRoundStart { get; init; }
}

public sealed record QuickDrawExecutionRequest(
    string ListName,
    IReadOnlyList<Student> Candidates,
    int Count,
    string CourseName,
    string? HistoryGroup,
    QuickDrawOrchestrationPlan? OrchestrationPlan = null);

public sealed class QuickDrawOrchestrationPlan
{
    internal QuickDrawOrchestrationPlan(
        OrchestrationProfile profile,
        string listName,
        int round,
        int roundCount,
        IReadOnlyList<Student> order,
        bool canAdvanceWhenEmpty)
    {
        Profile = profile;
        ListName = listName;
        Round = round;
        RoundCount = roundCount;
        Order = order;
        CanAdvanceWhenEmpty = canAdvanceWhenEmpty;
    }

    internal OrchestrationSelection? Selection { get; init; }
    internal OrchestrationProfile Profile { get; }
    public string ListName { get; }
    public int Round { get; }
    public int RoundCount { get; }
    public IReadOnlyList<Student> Order { get; }
    public bool CanAdvanceWhenEmpty { get; }
}

public sealed record QuickDrawDrawResult(
    IReadOnlyList<Student> Students,
    Guid ProofId,
    string DrawRoundId,
    IReadOnlyDictionary<Guid, double> FrozenWeights,
    string? Note = null,
    bool SuppressPresentation = false)
{
    internal IReadOnlyList<Prize>? Prizes { get; init; }
}

public sealed record RollCallDrawResult(
    IReadOnlyList<Student> Students,
    Guid ProofId,
    string DrawRoundId,
    IReadOnlyDictionary<Guid, double> FrozenWeights,
    string? Note = null,
    bool SuppressPresentation = false)
{
    public Guid? NextRoundProofId { get; init; }
}

/// <summary>One "no roster" number draw for the roll-call page (inclusive integer range).</summary>
public sealed record RollCallNumberDrawRequest(
    int RangeStart,
    int RangeEnd,
    int Count,
    string CourseName,
    string? HistoryGroup = null);

public sealed record RollCallNumberDrawResult(
    IReadOnlyList<Student> Numbers,
    Guid ProofId,
    string DrawRoundId,
    IReadOnlyDictionary<Guid, double> FrozenWeights,
    string? Note = null,
    bool SuppressPresentation = false);

public sealed record RollCallNumberSnapshot(int RangeStart, int RangeEnd, IReadOnlyList<Student> Remaining)
{
    internal bool ProgressUnavailable { get; init; }
    public int TotalCount => !ProgressUnavailable && RosterSelection.IsValidRange(RangeStart, RangeEnd) ? RangeEnd - RangeStart + 1 : 0;
    public int RemainingCount => Remaining.Count;
}

/// <summary>
///     解析「这条历史记录该盖哪个组标记」。
/// </summary>
/// <remarks>
///     读取范围（<c>HistoryGroup</c>）和写入归属（<c>RecordGroup</c>）是两件事：读取范围为空表示“不按组筛历史”，
///     写入则必须落在本抽取通道自己配置的默认记录组上。否则隐藏选择器时，点名、闪抽、抽奖、编排的记录会
///     一起挤进默认记录组，重新打开就再也拆不回各自的组。组目录读不到时保留配置名——组名只是标记，把记录
///     静默挪进默认组是不可逆的信息丢失。
/// </remarks>
internal static class HistoryRecordGroup
{
    public static string Resolve(
        IHistoryGroupCatalog? catalog,
        ILogger logger,
        HistoryGroupKind kind,
        string configuredGroup,
        string? readScope)
    {
        if (readScope is not null)
            return readScope;

        IReadOnlyList<string>? names = null;
        if (catalog is not null)
        {
            try
            {
                names = catalog.GetGroupNames(kind);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "读取历史记录组目录失败，本次按配置名写入记录组。");
            }
        }

        return HistoryGroupScope.ResolveRecordGroup(configuredGroup, names);
    }
}

internal static class DrawResultPostProcessor
{
    public static DrawResultEdit? Apply(
        IDrawPipelineService? pipeline,
        DrawPipelineContext context,
        DrawResultEdit original,
        ILogger logger,
        string channel)
    {
        if (pipeline is null)
            return null;

        var originalStudents = original.Students.ToArray();
        var originalPrizes = original.Prizes.ToArray();
        var processorStudents = originalStudents.Select(CloneForProcessing).ToArray();
        var processorPrizes = originalPrizes.Select(CloneForProcessing).ToArray();
        var processorInput = original with { Students = processorStudents, Prizes = processorPrizes };
        var studentSnapshots = processorStudents.Select(StudentResultSnapshot.Capture).ToArray();
        var prizeSnapshots = processorPrizes.Select(PrizeResultSnapshot.Capture).ToArray();
        var edit = pipeline.ApplyPostProcessors(context, processorInput);
        if (edit is null)
            return original;

        if (edit.Students is null || edit.Prizes is null
            || !Matches(edit.Students, studentSnapshots)
            || !Matches(edit.Prizes, prizeSnapshots))
        {
            logger.LogWarning(
                "插件结果后处理器试图改写 {Channel} 抽取结果，为保护抽取证明与审计链，本次改写被忽略。",
                channel);
        }

        return edit with { Students = original.Students, Prizes = original.Prizes };
    }

    private static Student CloneForProcessing(Student student) => new()
    {
        Exists = student.Exists,
        Gender = student.Gender,
        Group = student.Group,
        Id = student.Id,
        Name = student.Name,
        RecordId = student.RecordId,
        Tags = student.Tags,
        AttachedObjects = student.AttachedObjects is null ? [] : new(student.AttachedObjects)
    };

    private static Prize CloneForProcessing(Prize prize) => new()
    {
        Count = prize.Count,
        Exists = prize.Exists,
        Id = prize.Id,
        Name = prize.Name,
        RecordId = prize.RecordId,
        Tags = prize.Tags,
        Weight = prize.Weight,
        AttachedObjects = prize.AttachedObjects is null ? [] : new(prize.AttachedObjects)
    };

    private static bool Matches(
        IReadOnlyList<Student> students, IReadOnlyList<StudentResultSnapshot> expected)
    {
        if (students.Count != expected.Count)
            return false;

        for (var index = 0; index < expected.Count; index++)
        {
            if (students[index] is null || StudentResultSnapshot.Capture(students[index]) != expected[index])
                return false;
        }

        return true;
    }

    private static bool Matches(
        IReadOnlyList<Prize> prizes, IReadOnlyList<PrizeResultSnapshot> expected)
    {
        if (prizes.Count != expected.Count)
            return false;

        for (var index = 0; index < expected.Count; index++)
        {
            if (prizes[index] is null || PrizeResultSnapshot.Capture(prizes[index]) != expected[index])
                return false;
        }

        return true;
    }

    private readonly record struct StudentResultSnapshot(
        bool Exists, string Gender, string Group, string Id, string Name, Guid RecordId, string Tags)
    {
        public static StudentResultSnapshot Capture(Student student) =>
            new(student.Exists, student.Gender, student.Group, student.Id, student.Name, student.RecordId, student.Tags);
    }

    private readonly record struct PrizeResultSnapshot(
        int Count, bool Exists, string Id, string Name, Guid RecordId, string Tags, double Weight)
    {
        public static PrizeResultSnapshot Capture(Prize prize) =>
            new(prize.Count, prize.Exists, prize.Id, prize.Name, prize.RecordId, prize.Tags, prize.Weight);
    }
}
