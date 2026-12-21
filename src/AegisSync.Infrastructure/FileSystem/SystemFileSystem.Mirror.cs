using System.Runtime.InteropServices;

namespace AegisSync.Infrastructure;

public sealed partial class SystemFileSystem
{
    public ObservedSyncRoot ObserveSyncRoot(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (string.Equals(full, Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase))
            throw new IOException("A two-way folder pair requires a directory inside the drive or share.");

        using var pins = PinPayloadWritePath(full);
        var kind = InspectMirrorPath(full);
        if (kind == MirrorPathKind.File)
            throw new IOException($"The configured sync root '{full}' is a file.");

        var directory = kind == MirrorPathKind.Directory ? full : Path.GetDirectoryName(full)!;
        while (InspectMirrorPath(directory) == MirrorPathKind.Missing)
            directory = Path.GetDirectoryName(directory)
                ?? throw new IOException($"Storage for '{full}' is unavailable.");

        var identity = ReadMirrorDirectoryIdentity(directory);
        var location = ResolveStorageLocation(full);
        if (!location.VolumeKey.StartsWith("volume:", StringComparison.OrdinalIgnoreCase) &&
            !location.VolumeKey.StartsWith("unc:", StringComparison.OrdinalIgnoreCase))
            throw new IOException($"A stable volume or share identity could not be established for '{full}'.");

        return new ObservedSyncRoot(
            Path.TrimEndingDirectorySeparator(location.CanonicalPath), $"{location.VolumeKey}/{identity.Volume:X16}",
            kind == MirrorPathKind.Directory,
            kind == MirrorPathKind.Directory ? identity.DirectoryKey() : null);
    }

    public IDisposable PinSyncFile(string path) =>
        (PayloadWritePolicy(path) ?? throw new PlatformNotSupportedException("Verified file pinning requires Windows."))
        .Pin(path, holdLeaf: true);

    public void CreateNewSyncDirectory(string path)
    {
        var policy = PayloadWritePolicy(path) ?? throw new PlatformNotSupportedException("Verified directory creation requires Windows.");
        using var pins = policy.Pin(path, holdLeaf: false, createParents: true);
        if (!CreateDirectoryNative(WindowsNativePath.ForFileIo(path), IntPtr.Zero))
            throw WindowsIoError($"Creating reviewed directory '{path}' failed", Marshal.GetLastWin32Error());
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryNative(string path, IntPtr securityAttributes);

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
        catch (IOException ex) when (IsStorageUnavailable(ex, path))
        {
            pins.Dispose();
            throw new FileStorageUnavailableException(ex);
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

    public MirrorFileDisposition DisposeHeldMirrorFile(string path, VerifiedFile expected) =>
        DisposeHeldMirrorFile(path, expected, TryRecycleHeldFile);

    private static MirrorFileDisposition? TryRecycleHeldFile(string path) =>
        OperatingSystem.IsWindows() ? WindowsRecycleBin.TryRemove(path) : null;

    internal MirrorFileDisposition DisposeHeldMirrorFile(string path, VerifiedFile expected,
        Func<string, MirrorFileDisposition?> recycle)
    {
        using var parents = PinPayloadWritePath(path);
        using (var readLease = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            WindowsEndpointPathPolicy.VerifyHandle(readLease, path);
            if (ReadIdentity(readLease) != expected.Identity || RandomAccess.GetLength(readLease) != expected.Metadata.SizeBytes ||
                File.GetLastWriteTimeUtc(readLease) != expected.Metadata.LastModifiedUtc.UtcDateTime)
                throw new IOException($"Held mirror file '{path}' changed before removal.");
            // The shell needs delete sharing. The read lease still prevents changes to this file's content.
            if (recycle(path) is { } disposition)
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
