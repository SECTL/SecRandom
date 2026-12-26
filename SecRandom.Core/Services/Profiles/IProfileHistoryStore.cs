using SecRandom.Shared.Models.Profile;
using SecRandom.Core.Services.Config;

namespace SecRandom.Core.Services.Profiles;

internal interface IProfileHistoryState
{
    StudentList? CurrentStudentList { get; }
    StudentHistory? CurrentStudentHistory { get; }
    PrizeList? CurrentPrizeList { get; }
    PrizeHistory? CurrentPrizeHistory { get; }
    StudentListConfig? StudentListConfig { get; }
    StudentHistoryConfig? StudentHistoryConfig { get; }
    PrizeListConfig? PrizeListConfig { get; }
    PrizeHistoryConfig? PrizeHistoryConfig { get; }
}

/// <summary>History mutations, batched saves, and rollback snapshots for active profiles.</summary>
internal interface IProfileHistoryStore
{
    void ClearStudentHistory();
    void ClearPrizeHistory();

    object CaptureStudentHistorySnapshot();

    void RestoreStudentHistorySnapshot(object snapshot);

    object CapturePrizeHistorySnapshot();

    void RestorePrizeHistorySnapshot(object snapshot);

    void ExecuteHistoryBatch(bool includeStudent, bool includePrize, Action action);

    void RecordStudentHistory(
        IReadOnlyList<Student> students,
        DateTime now,
        int requestedCount,
        string drawGroup = "",
        string drawGender = "",
        int drawMethod = 0,
        IReadOnlyDictionary<Student, double>? weights = null,
        string courseName = "",
        string? drawRoundId = null,
        string? historyGroup = null);

    void RecordGroupHistory(
        IReadOnlyList<Student> representatives,
        DateTime now,
        int requestedCount,
        string drawGender = "",
        string courseName = "",
        string? drawRoundId = null,
        string? historyGroup = null,
        bool includeMember = false);

    void RecordPrizeHistory(
        IReadOnlyList<Prize> prizes,
        DateTime now,
        int requestedCount,
        int drawMethod = 0,
        string? drawRoundId = null,
        string courseName = "",
        string? historyGroup = null);
}
