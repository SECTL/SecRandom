namespace SecRandom.Core.Enums;

/// <summary>Identifies the operation that produced a roster version.</summary>
public enum RosterChangeSource
{
    ManualEdit,
    Import,
    RemoteSync,
    Plugin,
    Restore,
    Create,
    Baseline
}
