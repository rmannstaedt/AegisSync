namespace AegisSync.Domain;

// Per-work-item state as defined in docs/AegisSync-ResumeRecoveryDesign.md §2.
// One ready marker + its associated payload is always in exactly one of these states.
// `Completed`, `Failed`, and `Abandoned` are terminal from the endpoint's perspective.
public enum EndpointWorkItemState
{
    Queued,
    Working,
    Completed,
    Failed,
    Abandoned
}
