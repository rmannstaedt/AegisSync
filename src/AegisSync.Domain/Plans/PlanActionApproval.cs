namespace AegisSync.Domain;

// Records whether the operator included or skipped a plan action.
public enum PlanActionApproval
{
    Process,
    Ignore,
    LeftToRight,
    RightToLeft
}
