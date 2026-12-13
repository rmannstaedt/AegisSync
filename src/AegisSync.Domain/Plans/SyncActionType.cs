namespace AegisSync.Domain;

// What the planner proposes to do at a relative path.
public enum SyncActionType
{
    Verify,         // file matches; verify per the run's verification mode
    CopyNew,        // file missing on destination; copy from source
    CopyOverwrite,  // file differs; overwrite destination from source
    Report,         // surface a file in the report without acting (BR-ONEWAY-003)
    Delete,         // remove a verified right-only file in an explicitly configured mirror
    CreateDirectory,
    RemoveEmptyDirectory
}
