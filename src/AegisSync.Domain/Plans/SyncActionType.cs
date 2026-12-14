namespace AegisSync.Domain;

// What the planner proposes to do at a relative path.
public enum SyncActionType
{
    Verify,         // file matches; verify per the run's verification mode
    CopyNew,        // file missing on destination; copy from source
    CopyOverwrite,  // file differs; overwrite destination from source
    Delete = 4,     // remove a verified destination-only file in a reviewed mirror
    CreateDirectory,
    RemoveEmptyDirectory,
    Skip,
    Conflict
}
