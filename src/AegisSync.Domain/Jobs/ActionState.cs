namespace AegisSync.Domain;

// Per-action lifecycle state. Phase 3 uses a slim subset; later phases extend it for
// staged transfer and resume. Names match docs/AegisSync-SystemArchitecture.md section 11.
public enum ActionState
{
    Approved,
    CopyingToStaging,
    CopiedToStaging,
    DestinationVerifying,
    DestinationVerificationFailed,
    Finalizing,
    Finalized,
    Skipped,
    Failed
}
