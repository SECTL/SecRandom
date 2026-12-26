using SecRandom.Shared.Models.Profile;
using SecRandom.Core.Enums;
using SecRandom.Core.Models.Profiles;

namespace SecRandom.Core.Abstraction.Services;

/// <summary>
/// Host-internal catalog management for student lists and prize pools:
/// enumeration, creation, deletion (optionally with history files), snapshot loading,
/// and import-style full replacement. Every mutation persists immediately and re-syncs
/// the active profile when it points at the affected list.
/// </summary>
public interface IProfileCatalogManager
{
    IReadOnlyList<string> GetStudentListNames();
    IReadOnlyList<string> GetPrizeListNames();

    bool StudentListExists(string name);
    bool PrizeListExists(string name);

    bool CreateStudentList(string name);
    bool CreatePrizeList(string name);

    bool RenameStudentList(string oldName, string newName);
    bool RenamePrizeList(string oldName, string newName);

    bool DeleteStudentList(string name, bool deleteHistory);
    bool DeletePrizeList(string name, bool deleteHistory);

    /// <summary>
    /// Loads a detached, normalized snapshot (RecordId ensured, list ordering applied and
    /// persisted when normalization changed anything). Returns null when the list is missing
    /// or unreadable; never switches the active profile.
    /// </summary>
    StudentList? LoadStudentList(string name);
    PrizeList? LoadPrizeList(string name);

    /// <summary>
    /// Persists the whole snapshot (including attached settings), normalizing RecordIds and
    /// list ordering first, then re-syncs the active profile when it uses this list.
    /// </summary>
    bool SaveStudentList(StudentList list);
    bool SavePrizeList(PrizeList list);

    /// <summary>
    /// Import boundary: replaces all records of the named list (creating it when missing),
    /// preserving attached settings. RecordIds are ensured, ordering applied, the result is
    /// saved, and the active profile is re-synced.
    /// </summary>
    bool ReplaceStudents(string name, IReadOnlyList<Student> students, RosterChangeSource source = RosterChangeSource.Import);
    bool ReplacePrizes(string name, IReadOnlyList<Prize> prizes, RosterChangeSource source = RosterChangeSource.Import);

    IReadOnlyList<RosterVersionEntry> GetStudentListVersions(string name);
    IReadOnlyList<RosterVersionEntry> GetPrizeListVersions(string name);
    RosterRestorePreview? PreviewRosterRestore(string name, ProfileRosterKind kind, long versionId);
    bool RestoreStudentListVersion(string name, long versionId, string? expectedCurrentHash = null);
    bool RestorePrizeListVersion(string name, long versionId, string? expectedCurrentHash = null);
    void ClearAllRosterVersions();

    void SetDefaultStudentList(string name);
    void SetDefaultPrizePool(string name);

    /// <summary>
    /// Clears the named profile history in place. When the name matches the active profile,
    /// the clear is routed through the active profile service so in-memory state stays
    /// consistent. Returns false when the history file is missing; read/write failures throw.
    /// </summary>
    bool ClearStudentHistory(string name);
    bool ClearPrizeHistory(string name);

    /// <summary>
    /// Moves the named members' history records into the target record group ("移到另一组"). Only the
    /// HistoryGroup marker changes: no new record is appended, no DrawRoundId is created, weights and
    /// counters are untouched. Empty target means the default group. <paramref name="sourceGroup" />
    /// narrows the move to the records currently in that group (<see langword="null" /> moves every
    /// record of the named members, an empty string the default group only), which is what a view
    /// filtered to one group shows. Returns how many records were moved; throws when the history file
    /// is missing or the save fails.
    /// </summary>
    /// <remarks>
    /// <paramref name="recordOrdinals" /> carries a per-record selection ("逐条记录"模式): member key →
    /// the ordinals (indexes into that member's Histories list) the user actually selected. When a member
    /// has ordinals, only those records are candidates (further narrowed by <paramref name="sourceGroup" />);
    /// members without an entry — e.g. overview rows — keep the whole-member move semantics.
    /// </remarks>
    int MoveStudentHistoryGroup(
        string profileName,
        IReadOnlyCollection<string> recordIds,
        string targetGroup,
        string? sourceGroup = null,
        IReadOnlyDictionary<string, IReadOnlySet<int>>? recordOrdinals = null);

    /// <inheritdoc cref="MoveStudentHistoryGroup" />
    int MovePrizeHistoryGroup(
        string profileName,
        IReadOnlyCollection<string> recordIds,
        string targetGroup,
        string? sourceGroup = null,
        IReadOnlyDictionary<string, IReadOnlySet<int>>? recordOrdinals = null);
}
