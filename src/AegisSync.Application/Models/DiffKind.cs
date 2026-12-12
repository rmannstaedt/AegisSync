namespace AegisSync.Application;

// Distinguishes matches, changes, missing counterparts and observations that require review.
public enum DiffKind
{
    Same,
    OnlyInLeft,
    OnlyInRight,
    Different,
    Unstable,
    NameConflict
}
