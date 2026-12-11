namespace AegisSync.Domain;

// Why a SyncAction was proposed. Mirrors diff outcomes the planner observed.
// Every action carries a reason (BR-PLAN-002).
public enum ActionReason
{
    Same,
    MissingLeft,
    MissingRight,
    NewerLeft,
    NewerRight,
    SyncConflict,
    SizeDiffers,
    HashDiffers,
    Unstable,
    NameConflict
}
