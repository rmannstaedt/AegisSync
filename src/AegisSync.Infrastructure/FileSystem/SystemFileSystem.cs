using System.Security.Cryptography;
using System.ComponentModel;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AegisSync.Infrastructure;

// Implements streaming copy, Windows identity and durable filesystem operations for application workflows.
public sealed partial class SystemFileSystem(WindowsEndpointPathPolicy? restrictedPaths = null) : IFileSystem, IMirrorFileSystem, IFileLockInspector
{
    bool IFileLockInspector.IsFileLocked(Exception error) => FileContention.IsLock(error);
    string? IFileLockInspector.DescribeFileUsers(string path) => WindowsFileUsers.Describe(path);

    private const int BufferSize = 1024 * 1024;
    private static readonly WindowsVolumeIdentityResolver WindowsVolumes = new();

    public bool FileExists(string absolutePath) => File.Exists(absolutePath);

    public bool DirectoryExists(string absolutePath) => Directory.Exists(absolutePath);

    public FileMetadataSnapshot? TryGetMetadata(string absolutePath)
    {
        using var pins = restrictedPaths?.Pin(absolutePath, holdLeaf: true);
        var info = new FileInfo(absolutePath);
        // FileInfo.Exists hides access errors. Only a genuinely missing path is absent.
        try
        {
            return new FileMetadataSnapshot(info.Length, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));
        }
        catch (FileNotFoundException) { return null; }
        catch (IOException ex) when (FileContention.IsLock(ex)) { throw new FileBusyException(absolutePath, ex); }
        catch (IOException ex) when (IsStorageUnavailable(ex, absolutePath)) { throw new FileStorageUnavailableException(ex); }
        catch (DirectoryNotFoundException) { return null; }
    }

    public FileObjectIdentity? TryGetFileIdentity(string absolutePath)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        try
        {
            using var handle = File.OpenHandle(absolutePath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            return ReadIdentity(handle);
        }
        catch (FileNotFoundException) { return null; }
        catch (IOException ex) when (FileContention.IsLock(ex)) { throw new FileBusyException(absolutePath, ex); }
        catch (IOException ex) when (IsStorageUnavailable(ex, absolutePath)) { throw new FileStorageUnavailableException(ex); }
        catch (DirectoryNotFoundException) { return null; }
    }

    public bool TrySetLastModifiedUtc(
        string absolutePath, FileObjectIdentity identity, DateTimeOffset lastModifiedUtc)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        using var pins = PinPayloadWritePath(absolutePath);
        using var handle = CreateFile(WindowsNativePath.ForFileIo(absolutePath), FileWriteAttributes, FileShare.Read, IntPtr.Zero,
            OpenExisting, 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            if (error is 2 or 3)
                return false;
            throw WindowsIoError("Opening the finalized file to set its timestamp failed", error);
        }
        if ((File.GetAttributes(handle) & FileAttributes.ReparsePoint) != 0 || ReadIdentity(handle) != identity)
            return false;

        File.SetLastWriteTimeUtc(handle, lastModifiedUtc.UtcDateTime);
        return true;
    }

    // This path refuses a cross-volume copy fallback because completion must refer to the verified object.
    public void MoveOnSameVolume(string fromPath, string toPath, bool overwrite, FileObjectIdentity? expectedIdentity = null)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Verified endpoint finalization requires Windows file identity.");

        using var source = PinPayloadWritePath(fromPath);
        using var destination = PayloadWritePolicy(toPath)?.Pin(toPath, holdLeaf: false, createParents: true);
        if (expectedIdentity is not null)
        {
            RenameVerifiedFile(fromPath, toPath, overwrite, expectedIdentity);
            return;
        }
        // Excluding MOVEFILE_COPY_ALLOWED makes a cross-volume rename fail without copying.
        var flags = overwrite ? MoveWriteThrough | MoveReplaceExisting : MoveWriteThrough;
        if (MoveFileEx(WindowsNativePath.ForFileIo(fromPath), WindowsNativePath.ForFileIo(toPath), flags))
            return;

        var error = Marshal.GetLastWin32Error();
        if (error == 17)
            throw new NotSupportedException("The staged payload and final destination are on different volumes.");
        throw WindowsIoError("The same-volume rename failed", error);
    }

    public void ReplaceWithBackup(string stage, string destination, string backup,
        VerifiedFile expectedStage, VerifiedFile expectedDestination)
    {
        using var sourceParents = PinPayloadWritePath(stage);
        using var destinationParents = PinPayloadWritePath(destination);
        using var backupParents = PinPayloadWritePath(backup);
        using var stagedFile = OpenVerifiedFileForRename(stage, expectedStage.Identity, expectedStage.Metadata);
        using var priorFile = OpenVerifiedFileForRename(destination, expectedDestination.Identity, expectedDestination.Metadata);

        // Move only verified objects. A concurrent file created at the destination is preserved by the no-replace rename.
        RenameOpenFile(priorFile, backup, overwrite: false);
        try
        {
            RenameOpenFile(stagedFile, destination, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException)
        {
            try { RenameOpenFile(priorFile, destination, overwrite: false); }
            catch (Exception restoreError) when (restoreError is IOException or NotSupportedException)
            {
                throw new IOException($"Replacement did not settle. Inspect the prior destination at '{backup}'.", ex);
            }
            throw;
        }
    }

    public bool TryDeleteVerifiedFile(string path, FileObjectIdentity expected)
    {
        using var parents = PinPayloadWritePath(path);
        using var handle = CreateFile(WindowsNativePath.ForFileIo(path), 0x00010000 | 0x80, FileShare.Read, IntPtr.Zero,
            OpenExisting, 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid || ReadIdentity(handle) != expected ||
            (File.GetAttributes(handle) & FileAttributes.ReparsePoint) != 0)
            return false;

        return SetFileInformationByHandle(handle, 4, [1], 1);
    }

    private static void RenameVerifiedFile(string fromPath, string toPath, bool overwrite, FileObjectIdentity expected)
    {
        using var source = OpenVerifiedFileForRename(fromPath, expected);
        RenameOpenFile(source, toPath, overwrite);
    }

    private static SafeFileHandle OpenVerifiedFileForRename(
        string path, FileObjectIdentity expected, FileMetadataSnapshot? metadata = null)
    {
        const uint deleteAndReadAttributes = 0x00010000 | 0x80;
        const uint openReparsePoint = 0x00200000;
        var source = CreateFile(WindowsNativePath.ForFileIo(path), deleteAndReadAttributes, FileShare.Read, IntPtr.Zero,
            OpenExisting, openReparsePoint, IntPtr.Zero);
        try
        {
            if (source.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                if (error is 32 or 33)
                    throw new FileBusyException(path, new Win32Exception(error));
                throw WindowsIoError("Opening the verified file for rename failed", error);
            }
            if (ReadIdentity(source) != expected || (File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0 ||
                (metadata is not null && (RandomAccess.GetLength(source) != metadata.SizeBytes ||
                    File.GetLastWriteTimeUtc(source) != metadata.LastModifiedUtc.UtcDateTime)))
                throw new NotSupportedException($"The verified file '{path}' changed before the rename.");

            return source;
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    private static void RenameOpenFile(SafeFileHandle source, string toPath, bool overwrite)
    {
        var name = System.Text.Encoding.Unicode.GetBytes(WindowsNativePath.ForFileIo(toPath));
        var nameLengthOffset = IntPtr.Size * 2;
        var info = new byte[nameLengthOffset + sizeof(int) + name.Length + sizeof(char)];
        info[0] = overwrite ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(nameLengthOffset), name.Length);
        name.CopyTo(info, nameLengthOffset + sizeof(int));
        if (SetFileInformationByHandle(source, 3, info, info.Length))
            return;
        var error = Marshal.GetLastWin32Error();
        if (error == 17)
            throw new NotSupportedException("The staged payload and final destination are on different volumes.");
        if (error is 32 or 33)
            throw new FileBusyException(toPath, new Win32Exception(error));
        throw WindowsIoError("Renaming the verified stage failed", error);
    }

    public void EnsureEndpointPayloadDirectory(string filePath)
    {
        try
        {
            var policy = PayloadWritePolicy(filePath);
            if (policy is null)
            {
                EnsureDirectoryFor(filePath);
                return;
            }
            using var pins = policy.Pin(filePath, holdLeaf: false, createParents: true);
        }
        catch (IOException ex) when (IsStorageUnavailable(ex, filePath))
        {
            throw new FileStorageUnavailableException(ex);
        }
    }

    public IDisposable? PinPayloadWritePath(string filePath) =>
        PayloadWritePolicy(filePath)?.Pin(filePath, holdLeaf: false);

    // Keep structural path checks in effect even when the operator has configured no root allowlist.
    private WindowsEndpointPathPolicy? PayloadWritePolicy(string filePath) =>
        restrictedPaths ?? (OperatingSystem.IsWindows()
            ? new WindowsEndpointPathPolicy([Path.GetPathRoot(filePath)!])
            : null);

    public void PreserveFailedEndpointPayload(string fromPath, string toPath)
    {
        if (restrictedPaths is null)
            Move(fromPath, toPath, overwrite: true);
        // A restricted endpoint retains the rejected file at its recorded stage path.
    }

    private static FileObjectIdentity? ReadIdentity(SafeFileHandle handle)
    {
        return GetFileInformationByHandleEx(handle, FileIdInfo, out var identity, Marshal.SizeOf<WindowsFileId>())
            && (identity.IdLow != 0 || identity.IdHigh != 0)
            ? new FileObjectIdentity(identity.VolumeSerialNumber, identity.IdLow, identity.IdHigh)
            : null;
    }

    private static IOException WindowsIoError(string message, int error) =>
        new(message, new Win32Exception(error));

    private const int FileIdInfo = 18;
    private const uint FileWriteAttributes = 0x100;
    private const uint OpenExisting = 3;
    private const uint MoveReplaceExisting = 0x1;
    private const uint MoveWriteThrough = 0x8;

    // Matches Windows file ID information returned for an open handle.
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileId
    {
        public ulong VolumeSerialNumber;
        public ulong IdLow;
        public ulong IdHigh;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle handle, int informationClass, out WindowsFileId info, int size);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string path, uint access, FileShare shares, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string fromPath, string toPath, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(
        SafeFileHandle handle, int informationClass, byte[] information, int size);

    public async Task<CopyOutcome> CopyWithHashAsync(
        string sourcePath,
        string destinationStagingPath,
        CancellationToken cancellationToken = default,
        IProgress<CopyProgress>? progress = null) =>
        await CopyWithStorageClassificationAsync(sourcePath, destinationStagingPath, hashContent: true, cancellationToken, progress);

    public async Task<CopyOutcome> CopyAsync(
        string sourcePath,
        string destinationStagingPath,
        CancellationToken cancellationToken = default,
        IProgress<CopyProgress>? progress = null) =>
        await CopyWithStorageClassificationAsync(sourcePath, destinationStagingPath, hashContent: false, cancellationToken, progress);

    private async Task<CopyOutcome> CopyWithStorageClassificationAsync(
        string sourcePath, string destinationPath, bool hashContent, CancellationToken cancellationToken,
        IProgress<CopyProgress>? progress)
    {
        try
        {
            return await CopyCoreAsync(sourcePath, destinationPath, hashContent, cancellationToken, progress);
        }
        catch (IOException ex) when (IsStorageUnavailable(ex, destinationPath) || IsStorageUnavailable(ex, sourcePath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new FileStorageUnavailableException(ex);
        }
    }

    internal static bool IsStorageUnavailable(IOException error, string path)
    {
        // A missing child path alone can mean a real source change. A missing volume/share can recover.
        if (error is DirectoryNotFoundException && Path.GetPathRoot(path) is { Length: > 0 } root &&
            !Directory.Exists(root))
            return true;

        var code = error.InnerException is Win32Exception native
            ? native.NativeErrorCode
            : (uint)error.HResult >> 16 == 0x8007 ? error.HResult & 0xffff : 0;
        // Device not ready, network path or connection lost, or the storage operation timed out.
        return code is 21 or 53 or 54 or 55 or 59 or 64 or 67 or 121 or 1167 or
            1226 or 1229 or 1231 or 1232 or 1236 or 1237;
    }

    private async Task<CopyOutcome> CopyCoreAsync(
        string sourcePath,
        string destinationStagingPath,
        bool hashContent,
        CancellationToken cancellationToken,
        IProgress<CopyProgress>? progress)
    {
        using var sourcePins = restrictedPaths?.Pin(sourcePath, holdLeaf: true);
        var writePolicy = PayloadWritePolicy(destinationStagingPath);
        using var destinationPins = writePolicy?.Pin(destinationStagingPath, holdLeaf: false, createParents: true);
        // Capture pre-read metadata so we can detect source drift mid-copy (SR-FILE-003).
        var beforeInfo = new FileInfo(sourcePath);
        var beforeSize = beforeInfo.Length;
        var beforeMtime = beforeInfo.LastWriteTimeUtc;

        long totalWritten = 0;
        using var incremental = hashContent
            ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
            : null;

        await using (var source = restrictedPaths?.OpenPayload(sourcePath, write: false, BufferSize) ?? new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            BufferSize, useAsync: true))
        await using (var dest = writePolicy?.OpenPayload(destinationStagingPath, write: true, BufferSize) ?? new FileStream(
            destinationStagingPath, FileMode.Create, FileAccess.Write, FileShare.None,
            BufferSize, useAsync: true))
        {
            var buffer = new byte[BufferSize];
            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
            {
                try { await dest.WriteAsync(buffer.AsMemory(0, read), cancellationToken); }
                catch (IOException ex) when (FileContention.IsLock(ex))
                {
                    throw new FileBusyException(destinationStagingPath, ex);
                }
                incremental?.AppendData(buffer, 0, read);
                totalWritten += read;
                progress?.Report(new CopyProgress(totalWritten, beforeSize));
            }
            try { await dest.FlushAsync(cancellationToken); }
            catch (IOException ex) when (FileContention.IsLock(ex))
            {
                throw new FileBusyException(destinationStagingPath, ex);
            }
        }

        var afterInfo = new FileInfo(sourcePath);
        if (afterInfo.Length != beforeSize || afterInfo.LastWriteTimeUtc != beforeMtime)
        {
            return new CopyOutcome(totalWritten, Hash: null, "SHA-256", FileStatus.Unstable);
        }

        if (!hashContent)
            return new CopyOutcome(totalWritten, Hash: null, "SHA-256", FileStatus.Ok);

        var digest = Convert.ToHexString(incremental!.GetHashAndReset()).ToLowerInvariant();
        return new CopyOutcome(totalWritten, digest, "SHA-256", FileStatus.Ok);
    }

    public void Move(string fromPath, string toPath, bool overwrite)
    {
        File.Move(fromPath, toPath, overwrite);
    }

    public void SetLastModifiedUtc(string absolutePath, DateTimeOffset lastModifiedUtc)
    {
        File.SetLastWriteTimeUtc(absolutePath, lastModifiedUtc.UtcDateTime);
    }

    public void Delete(string absolutePath)
    {
        if (File.Exists(absolutePath))
            File.Delete(absolutePath);
    }

    public void EnsureDirectoryFor(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
    }

    public void EnsureDirectory(string directoryPath)
    {
        if (!string.IsNullOrEmpty(directoryPath))
            Directory.CreateDirectory(directoryPath);
    }

    public IEnumerable<string> EnumerateFiles(string directory, string searchPattern)
    {
        if (!MaintenanceRecords.Exists(directory, directory: true)) return [];
        return Directory.EnumerateFiles(directory, searchPattern);
    }

    public long? GetAvailableFreeSpace(string anyPathOnVolume)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return WindowsVolumeIdentityResolver.GetAvailableFreeSpace(anyPathOnVolume);

            var root = Path.GetPathRoot(Path.GetFullPath(anyPathOnVolume));
            if (string.IsNullOrEmpty(root)) return null;
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : null;
        }
        catch
        {
            return null;
        }
    }

    public FileSystemStorageLocation ResolveStorageLocation(string path) =>
        OperatingSystem.IsWindows() ? WindowsVolumes.ResolveStorageLocation(path) : FileSystemStorageLocation.FromPath(path);
}
