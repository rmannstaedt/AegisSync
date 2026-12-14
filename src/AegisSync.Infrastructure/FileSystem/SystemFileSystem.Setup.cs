using System.Globalization;
using System.Runtime.InteropServices;

namespace AegisSync.Infrastructure;

// Observes and removes setup artifacts through the same verified Windows object handle.
public sealed partial class SystemFileSystem
{
    internal static string InspectSetupEntry(SetupDataResetPreviewItem entry, string? approvedIdentity = null)
    {
        if (!OperatingSystem.IsWindows())
            throw new IOException("Setup cleanup requires stable Windows object identities.");

        var path = entry.Path;
        var removing = approvedIdentity is not null;
        using var parents = new WindowsEndpointPathPolicy([Path.GetPathRoot(path)!]).Pin(path, holdLeaf: false);
        const uint readAttributes = 0x80;
        const uint delete = 0x00010000;
        const uint openDirectoryWithoutFollowingReparsePoints = 0x02000000 | 0x00200000;
        using var handle = CreateFile(WindowsNativePath.ForFileIo(path),
            removing ? delete | readAttributes : readAttributes, FileShare.Read, IntPtr.Zero,
            OpenExisting, openDirectoryWithoutFollowingReparsePoints, IntPtr.Zero);
        if (handle.IsInvalid)
            throw WindowsIoError($"Could not open cleanup entry '{path}'", Marshal.GetLastWin32Error());

        WindowsEndpointPathPolicy.VerifyHandle(handle, path);
        var attributes = File.GetAttributes(handle);
        var directory = (attributes & FileAttributes.Directory) != 0;
        if (directory != (entry.Kind == SetupDataResetPreviewItemKind.Directory) ||
            ReadIdentity(handle) is not { } id)
            throw new IOException($"Could not verify the cleanup identity of '{path}'.");

        // Removing approved children changes the parent's write time, but never its file ID.
        var identity = string.Create(CultureInfo.InvariantCulture,
            $"{id.Volume}/{id.IdHigh}/{id.IdLow}/{File.GetCreationTimeUtc(handle).Ticks}/{(int)attributes}");
        if (!directory)
            identity += string.Create(CultureInfo.InvariantCulture,
                $"/{File.GetLastWriteTimeUtc(handle).Ticks}/{RandomAccess.GetLength(handle)}");

        if (removing)
        {
            if (identity != approvedIdentity)
                throw new IOException($"Cleanup target changed after preview: {path}");
            if (!SetFileInformationByHandle(handle, 4, [1], 1))
                throw WindowsIoError($"Could not remove cleanup entry '{path}'", Marshal.GetLastWin32Error());
        }
        return identity;
    }
}
