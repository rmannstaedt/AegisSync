namespace AegisSync.Application;

// Exposes endpoint-local primitives that distinguish missing paths from unsafe or unreadable ones.
public interface IMirrorFileSystem
{
    MirrorPathKind InspectMirrorPath(string path);
    ObservedSyncRoot ObserveSyncRoot(string path) =>
        throw new NotSupportedException("This filesystem cannot verify two-way root identities.");
    IDisposable PinSyncFile(string path) => throw new NotSupportedException("Verified file pinning is unavailable.");
    void CreateNewSyncDirectory(string path) => throw new NotSupportedException("Exclusive directory creation is unavailable.");
    IDisposable PinMirrorDirectory(string path);
    FileObjectIdentity ReadMirrorDirectoryIdentity(string path);
    void CreateMirrorDirectory(string path);
    void RemoveEmptyMirrorDirectory(string path, FileObjectIdentity identity);
    void MoveVerifiedMirrorFile(string path, string holdingPath, VerifiedFile expected);
    MirrorFileDisposition DisposeHeldMirrorFile(string path, VerifiedFile expected);
}

// Distinguishes a missing target from a file or directory before a Mirror mutation.
public enum MirrorPathKind { Missing, File, Directory }

// Records the actual disposition of a verified held file.
public enum MirrorFileDisposition { Recycled, PermanentlyDeleted }
