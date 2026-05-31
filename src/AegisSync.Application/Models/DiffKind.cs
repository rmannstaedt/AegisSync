namespace AegisSync.Application;

public enum DiffKind
{
    Same,
    OnlyInLeft,
    OnlyInRight,
    Different,
    Unstable,
    NameConflict
}
