namespace AegisSync.Domain;

// Per-claim endpoint event kinds. Written into the per-claim event log alongside the
// ready marker. See .ai/context/phase7-resume-design.md §4.1.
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
