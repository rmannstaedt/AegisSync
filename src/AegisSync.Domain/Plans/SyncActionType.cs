namespace AegisSync.Domain;

// What the planner proposes to do for a given file.
// Deletion is intentionally absent (BR-DELETE-001) — it requires explicit
// user configuration and a different code path.
public enum SyncActionType
{
    Verify,         // file matches; verify per the run's verification mode
    CopyNew,        // file missing on destination; copy from source
    CopyOverwrite,  // file differs; overwrite destination from source
    Report          // surface the file in the report without acting (BR-ONEWAY-003)
}
