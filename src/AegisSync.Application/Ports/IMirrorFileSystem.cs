namespace AegisSync.Application;

// Exposes endpoint-local primitives that distinguish missing paths from unsafe or unreadable ones.
public interface IMirrorFileSystem
{
    MirrorPathKind InspectMirrorPath(string path);
    IDisposable PinMirrorDirectory(string path);
    FileObjectIdentity ReadMirrorDirectoryIdentity(string path);
    void CreateMirrorDirectory(string path);
    void RemoveEmptyMirrorDirectory(string path, FileObjectIdentity identity);
    void MoveVerifiedMirrorFile(string path, string holdingPath, VerifiedFile expected);
    MirrorFileDisposition DisposeHeldMirrorFile(string path, VerifiedFile expected);
}

public enum MirrorPathKind { Missing, File, Directory }

public enum MirrorFileDisposition { Recycled, PermanentlyDeleted }
