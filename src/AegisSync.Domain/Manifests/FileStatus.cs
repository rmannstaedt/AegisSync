namespace AegisSync.Domain;

public enum FileStatus
{
    Ok,
    Unstable,   // file changed during scan or hash (SR-FILE-003)
    Error       // could not be read
}
