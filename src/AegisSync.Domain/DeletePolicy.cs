namespace AegisSync.Domain;

// Governs what happens to files that exist only on the non-authoritative side
// in one-way sync. Deletion is never the default (BR-DELETE-001).
public enum DeletePolicy
{
    ReportOnly,     // surface in report, take no action (default)
    Ignore,         // no report, no action
    Quarantine,     // move to a quarantine folder
    Delete          // permanent removal; requires explicit user configuration (BR-DELETE-002)
}
