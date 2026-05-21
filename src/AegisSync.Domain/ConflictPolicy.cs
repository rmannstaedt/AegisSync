namespace AegisSync.Domain;

public enum ConflictPolicy
{
    LeaveUnresolved,    // surface for user review (default, BR-TWOWAY-003)
    Skip,
    UseLeft,
    UseRight
}
