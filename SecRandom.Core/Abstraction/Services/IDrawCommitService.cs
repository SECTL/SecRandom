using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Abstraction.Services;

/// <summary>
///     One logical student draw to persist: temporary records first, then history, all under a single DrawRoundId.
///     DrawMethod carries the channel's draw type ((int)DrawType for student channels).
/// </summary>
/// <remarks>
///     <see cref="HistoryGroup" /> is the group the draw <b>read</b> its weights from, and is
///     <see langword="null" /> whenever the caller is not scoped to one group (feature off, selector hidden).
///     <see cref="RecordGroup" /> is the group marker the new records are <b>written</b> into and is never
///     <see langword="null" />: a channel whose draw was not group-scoped still stamps its own configured default
///     group, so the channels and modes can never collapse into one bucket. When it is <see langword="null" /> the
///     coordinator falls back to <see cref="HistoryGroup" /> (byte-compatible with every pre-existing caller).
/// </remarks>
public sealed record StudentDrawCommit(
    IReadOnlyList<Student> Winners,
    DateTime DrawTime,
    int RequestedCount,
    string ListName,
    string GroupScope = "",
    string GenderScope = "",
    int DrawMethod = 0,
    IReadOnlyDictionary<Student, double>? Weights = null,
    string CourseName = "",
    string? DrawRoundId = null,
    string? HistoryGroup = null,
    string? RecordGroup = null,
    IReadOnlyList<string>? GroupWinners = null,
    bool IncludeGroupMember = false)
{
    /// <summary>For a full-list no-repeat draw spanning two rounds, only this suffix belongs to the new round.</summary>
    public int? NextRoundStart { get; init; }
    internal bool StartNewRound { get; init; }
}

/// <summary>
///     One logical lottery draw. Prizes and their assigned students share a single DrawRoundId so history
///     projections (IPC/history queries) can pair them. PrizeDrawMethod carries (int)LotteryDrawType;
///     StudentDrawMethod carries (int)DrawType of the student assignment channel.
/// </summary>
public sealed record LotteryDrawCommit(
    IReadOnlyList<Prize> Prizes,
    DateTime DrawTime,
    int RequestedCount,
    string PrizeListName,
    IReadOnlyList<Student>? AssignedStudents = null,
    string? StudentListName = null,
    string StudentGroupScope = "",
    string StudentGenderScope = "",
    int PrizeDrawMethod = 0,
    int StudentDrawMethod = 0,
    string CourseName = "",
    string? DrawRoundId = null,
    string? HistoryGroup = null,
    string? RecordGroup = null,
    string? StudentRecordGroup = null,
    IReadOnlyList<string>? GroupWinners = null,
    bool IncludeGroupMember = false)
{
    internal bool StartNewRound { get; init; }
}

/// <summary>
///     One logical "no roster" number-range draw. Number tickets are synthetic, so the commit writes temporary
///     records only (repeat/exhaustion state) and never persistent roster history. Student and prize sides can be
///     committed together so a lottery number draw keeps its optional member assignment in the same round.
/// </summary>
public sealed record NumberDrawCommit(
    IReadOnlyList<Student>? Students,
    string? StudentScopeName,
    string StudentGroupScope,
    string StudentGenderScope,
    IReadOnlyList<Prize>? Prizes,
    string? PrizeScopeName,
    DateTime DrawTime,
    int RequestedCount,
    int RangeStart,
    int RangeEnd,
    string? DrawRoundId = null);

/// <summary>
///     Transactional commit boundary for every draw channel (pages, quick draw, mobile
///     sessions): one DrawRoundId per logical draw, temporary records before persistent history, and
///     compensating rollback (history snapshot restore + temporary-record scope restore) when any step fails.
/// </summary>
public interface IDrawCommitService
{
    /// <summary>Commits a student draw and returns the DrawRoundId shared by all written history items.</summary>
    string CommitStudentDraw(StudentDrawCommit commit);

    /// <summary>Commits a lottery draw; prize and assigned-student history items share the returned DrawRoundId.</summary>
    string CommitLotteryDraw(LotteryDrawCommit commit);

    /// <summary>
    ///     Commits a number-range draw's temporary records only and returns the round id shared with its proof.
    ///     There is deliberately no persistent history: numbers are not roster members and must not leak into
    ///     history pages or future fairness weights.
    /// </summary>
    string CommitNumberDraw(NumberDrawCommit commit);
}
