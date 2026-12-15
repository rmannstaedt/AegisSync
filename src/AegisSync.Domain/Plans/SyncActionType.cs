namespace AegisSync.Domain;

// What the planner proposes to do at a relative path.
public enum SyncActionType
{
    CopyNew = 1,    // file missing on destination; copy from source
    CopyOverwrite,  // file differs; overwrite destination from source
    Delete = 4,     // remove a verified destination-only file in a reviewed mirror
    CreateDirectory,
    RemoveEmptyDirectory,
    Skip,
    Conflict
}
