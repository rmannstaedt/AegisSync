using System.Runtime.InteropServices;

namespace AegisSync.Infrastructure;

public sealed partial class SystemFileSystem
{
    public MirrorPathKind InspectMirrorPath(string path)
    {
        using var pins = PinPayloadWritePath(path);
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException($"Mirror path '{path}' is a reparse point.");
            return (attributes & FileAttributes.Directory) != 0 ? MirrorPathKind.Directory : MirrorPathKind.File;
        }
        catch (FileNotFoundException) { return MirrorPathKind.Missing; }
        catch (DirectoryNotFoundException) { return MirrorPathKind.Missing; }
    }

    public IDisposable PinMirrorDirectory(string path)
    {
        var policy = PayloadWritePolicy(path) ?? throw new PlatformNotSupportedException("Mirror requires Windows path verification.");
        var pins = policy.Pin(path, holdLeaf: true);
        try
        {
            if (InspectMirrorPath(path) != MirrorPathKind.Directory)
                throw new IOException($"Mirror root '{path}' is missing or is no longer a directory.");
            return pins;
        }
        catch
        {
            pins.Dispose();
            throw;
        }
    }

    public void CreateMirrorDirectory(string path)
    {
        // The payload path helper creates and pins verified parents, including the requested directory.
        EnsureEndpointPayloadDirectory(Path.Combine(path, ".aegissync-directory"));
        using var directory = PinMirrorDirectory(path);
    }

    public FileObjectIdentity ReadMirrorDirectoryIdentity(string path)
    {
        using var parents = PinPayloadWritePath(path);
        using var handle = OpenMirrorDirectory(path, access: 0x80);
        return ReadIdentity(handle) ?? throw new IOException($"Mirror directory '{path}' has no stable identity.");
    }

    public void RemoveEmptyMirrorDirectory(string path, FileObjectIdentity identity)
    {
        using var parents = PinPayloadWritePath(path);
        const uint deleteAndReadAttributes = 0x00010000 | 0x80;
        using var handle = OpenMirrorDirectory(path, deleteAndReadAttributes);
        if (ReadIdentity(handle) != identity)
            throw new IOException($"Mirror directory '{path}' changed before removal.");

        // The kernel checks emptiness when marking this particular directory for deletion.
        if (!SetFileInformationByHandle(handle, 4, [1], 1))
            throw WindowsIoError($"Removing empty mirror directory '{path}' failed", Marshal.GetLastWin32Error());
    }

    private static Microsoft.Win32.SafeHandles.SafeFileHandle OpenMirrorDirectory(string path, uint access)
    {
        const uint openDirectoryWithoutFollowingReparsePoints = 0x02000000 | 0x00200000;
        var handle = CreateFile(WindowsNativePath.ForFileIo(path), access, FileShare.Read,
            IntPtr.Zero, OpenExisting, openDirectoryWithoutFollowingReparsePoints, IntPtr.Zero);
        try
        {
            if (handle.IsInvalid)
                throw WindowsIoError("Opening the verified mirror directory failed", Marshal.GetLastWin32Error());
            WindowsEndpointPathPolicy.VerifyHandle(handle, path);
            if ((File.GetAttributes(handle) & FileAttributes.Directory) == 0)
                throw new IOException($"Mirror path '{path}' has become a file.");
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public void MoveVerifiedMirrorFile(string path, string holdingPath, VerifiedFile expected)
    {
        using var sourceParents = PinPayloadWritePath(path);
        using var holdingParents = PinPayloadWritePath(holdingPath);
        using var source = OpenVerifiedFileForRename(path, expected.Identity, expected.Metadata);
        WindowsEndpointPathPolicy.VerifyHandle(source, path);
        RenameOpenFile(source, holdingPath, overwrite: false);
    }

    public MirrorFileDisposition DisposeHeldMirrorFile(string path, VerifiedFile expected)
    {
        using var parents = PinPayloadWritePath(path);
        using (var readLease = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            WindowsEndpointPathPolicy.VerifyHandle(readLease, path);
            if (ReadIdentity(readLease) != expected.Identity || RandomAccess.GetLength(readLease) != expected.Metadata.SizeBytes ||
                File.GetLastWriteTimeUtc(readLease) != expected.Metadata.LastModifiedUtc.UtcDateTime)
                throw new IOException($"Held mirror file '{path}' changed before removal.");
            // The shell needs delete sharing. The read lease still prevents changes to this file's content.
            if (OperatingSystem.IsWindows() && WindowsRecycleBin.TryRemove(path) is { } disposition)
                return disposition;
        }

        // Unsupported shell or volume. Make fallback deletion conditional on the verified object.
        using var file = OpenVerifiedFileForRename(path, expected.Identity, expected.Metadata);
        WindowsEndpointPathPolicy.VerifyHandle(file, path);
        if (!SetFileInformationByHandle(file, 4, [1], 1))
            throw WindowsIoError("Permanently deleting the held mirror file failed", Marshal.GetLastWin32Error());
        return MirrorFileDisposition.PermanentlyDeleted;
    }
}
