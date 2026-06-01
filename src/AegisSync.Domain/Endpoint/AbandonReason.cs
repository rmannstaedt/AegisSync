namespace AegisSync.Domain;

// Closed set of reasons an endpoint (or master) abandons a work item / staged payload.
// Extension is intentional — adding a value requires touching this enum so the vocabulary
// stays auditable. See docs/AegisSync-ResumeRecoveryDesign.md §4 and §7.
public enum AbandonReason
{
    // Endpoint side
    EndpointRestartedWithClaimedMarker,
    PayloadWithoutReadyMarker,
    MarkerReferencesMissingPayload,
    MalformedMarker,

    // Master side
    MasterRestartedWithStagingPayload,
    PayloadWithoutEventLog,
    MalformedEventLog
}
