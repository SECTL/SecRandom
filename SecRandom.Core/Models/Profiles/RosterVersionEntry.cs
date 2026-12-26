using SecRandom.Core.Enums;

namespace SecRandom.Core.Models.Profiles;

public enum RosterMemberChangeKind
{
    Added,
    Removed,
    Modified
}

public sealed record RosterVersionFieldChange(string Field, string? Before, string? After);

public sealed record RosterVersionMemberChange(
    string RecordId,
    RosterMemberChangeKind Kind,
    string BeforeName,
    string AfterName,
    IReadOnlyList<RosterVersionFieldChange> Fields)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsListSettings => RecordId == "list-settings";
}

/// <summary>从当前名单恢复到目标快照的差异，而非该版本写入时的修改记录。</summary>
public sealed record RosterRestorePreview(string CurrentHash, int CurrentCount, int TargetCount,
    IReadOnlyList<RosterVersionMemberChange> Changes)
{
    internal bool? IsPrize { get; init; }
}

public sealed record RosterVersionEntry(
    long VersionId,
    long? PreviousVersionId,
    DateTime ChangedAtUtc,
    RosterChangeSource Source,
    long? RelatedVersionId,
    int AddedCount,
    int RemovedCount,
    int ModifiedCount,
    string ContentHash,
    IReadOnlyList<RosterVersionMemberChange> Changes)
{
    public bool IsCurrent { get; init; }
}
