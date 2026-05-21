namespace AegisSync.Domain;

// Per-work-item state as defined in .ai/context/phase7-resume-design.md §2.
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
