namespace AegisSync.Domain;

// Distinguishes stable file observations from evidence that cannot support comparison.
public enum FileStatus
{
    Ok,
    Unstable,   // file changed during scan or hash (SR-FILE-003)
    Error       // could not be read
}
