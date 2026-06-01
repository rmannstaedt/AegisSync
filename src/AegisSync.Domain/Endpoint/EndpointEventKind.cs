namespace AegisSync.Domain;

// Per-claim endpoint event kinds. Written into the per-claim event log alongside the
// ready marker. See docs/AegisSync-ResumeRecoveryDesign.md §4.
public enum EndpointEventKind
{
    Claimed,
    HashingStarted,
    HashingProgress,
    HashingCompleted,
    VerifySucceeded,
    VerifyFailed,
    FinalizationStarted,
    Finalized,
    Failed,
    Abandoned
}
