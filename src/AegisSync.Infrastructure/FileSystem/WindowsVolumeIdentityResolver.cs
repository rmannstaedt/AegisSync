using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AegisSync.Infrastructure;

// Resolves Windows mounted volumes and network roots without assuming every path is a drive letter.
public sealed class WindowsVolumeIdentityResolver : IEndpointVolumeIdentityResolver
{
    // Reservations are in the Orchestrator namespace. Only compare canonical
    // volume paths when the endpoint observations corroborate the volume key.
    internal static bool ComparableVolumePaths(JobExecutionDispatchProof? proof, TwoWayPairBinding binding, EndpointSide receiver)
    {
        if (proof?.PathReservation is not { } paths ||
            VolumeKey(receiver == proof.SourceSide ? paths.SourceRoot : paths.DestinationRoot) is not { } key ||
            VolumeKey(binding.LeftPhysicalPath) is not { } left ||
            VolumeKey(binding.RightPhysicalPath) is not { } right)
            return false;
        return binding.LeftVolumeIdentity.StartsWith(left + "/", StringComparison.OrdinalIgnoreCase) &&
            binding.RightVolumeIdentity.StartsWith(right + "/", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(receiver == EndpointSide.Left ? left : right, key, StringComparison.OrdinalIgnoreCase) &&
            proof.VolumeReservations.Any(v => string.Equals(v.VolumeKey, key, StringComparison.OrdinalIgnoreCase));

        static string? VolumeKey(string path)
        {
            const string prefix = @"\\?\Volume";
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            var end = path.IndexOf('\\', prefix.Length);
            return end > 0 && Guid.TryParseExact(path.AsSpan(prefix.Length, end - prefix.Length), "B", out _)
                ? "volume:" + path[..end] : null;
        }
    }

    public string ResolveLaneKey(string localPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);

        var normalizedInput = NormalizePathText(localPath.Trim());
        if (!Path.IsPathFullyQualified(normalizedInput))
            return $"path:{normalizedInput}";

        var fullPath = TryGetFullPath(normalizedInput) ?? normalizedInput;
        if (TryGetUncShareRoot(fullPath, out var uncRoot))
            return $"unc:{NormalizePathText(uncRoot)}";

        if (OperatingSystem.IsWindows() && TryGetWindowsVolumeName(fullPath, out var volumeName, out _))
            return $"volume:{NormalizePathText(volumeName.TrimEnd('\\'))}";

        var root = Path.GetPathRoot(fullPath);
        if (!string.IsNullOrWhiteSpace(root))
            return $"root:{NormalizePathText(root.TrimEnd('\\'))}\\";

        return $"path:{NormalizePathText(fullPath)}";
    }

    // Use the nearest existing directory so uncreated destinations can share its capacity identity.
    public FileSystemStorageLocation ResolveStorageLocation(string path) =>
        ResolveStorageLocation(path, ReadCanonicalDirectory);

    internal FileSystemStorageLocation ResolveStorageLocation(string path, Func<string, string?> readCanonicalDirectory)
    {
        try { return ResolveLocation(path, readCanonicalDirectory); }
        catch (IOException ex) when (SystemFileSystem.IsStorageUnavailable(ex, path))
        {
            throw new FileStorageUnavailableException(ex);
        }
    }

    private FileSystemStorageLocation ResolveLocation(string path, Func<string, string?> readCanonicalDirectory)
    {
        var address = FileSystemStorageLocation.FromPath(path);
        var directory = FindExistingDirectory(address.CanonicalPath);
        if (directory is null)
            return address with { VolumeKey = ResolveLaneKey(address.CanonicalPath) };

        // A mirror can prune the selected directory before its handle opens. Only move up
        // on confirmed absence. An inaccessible or replaced directory still needs verification.
        string? canonicalDirectory;
        while ((canonicalDirectory = readCanonicalDirectory(directory)) is null)
        {
            try
            {
                _ = File.GetAttributes(directory);
                throw new IOException($"Could not resolve the physical directory '{directory}'.");
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                directory = Path.GetDirectoryName(directory)
                    ?? throw new IOException($"Storage for '{path}' is unavailable.", ex);
            }
        }

        var relative = Path.GetRelativePath(directory, address.CanonicalPath);
        var canonicalPath = relative == "." ? canonicalDirectory : Path.Combine(canonicalDirectory, relative);

        if (TryGetUncShareRoot(canonicalPath, out var uncRoot))
            return new($"unc:{uncRoot}", address.VolumeRoot, canonicalPath);
        if (TryGetWindowsVolumeName(directory, out var volumeName, out var mountPath))
            return new($"volume:{volumeName.TrimEnd('\\')}", mountPath, canonicalPath);

        return address with { VolumeKey = ResolveLaneKey(canonicalPath), CanonicalPath = canonicalPath };
    }

    public static long? GetAvailableFreeSpace(string path)
    {
        var directory = FindExistingDirectory(Path.GetFullPath(path));
        if (directory is null)
            return null;

        if (!Path.EndsInDirectorySeparator(directory))
            directory += Path.DirectorySeparatorChar;
        return GetDiskFreeSpaceEx(directory, out var available, out _, out _)
            ? checked((long)Math.Min(available, (ulong)long.MaxValue))
            : null;
    }

    private static string? FindExistingDirectory(string path)
    {
        for (string? directory = path; directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (Directory.Exists(directory))
                return directory;
        }

        return null;
    }

    private static string? ReadCanonicalDirectory(string path)
    {
        const uint backupSemantics = 0x02000000;
        using var handle = CreateFile(path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            FileMode.Open, backupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
            return DirectoryLookupFailure(path);

        var result = new StringBuilder(512);
        // Prefer the volume GUID so a local junction and its target use the same path for reservations.
        var length = GetFinalPathNameByHandle(handle, result, (uint)result.Capacity, 1);
        if (length == 0)
            length = GetFinalPathNameByHandle(handle, result, (uint)result.Capacity, 0);
        if (length >= result.Capacity && length <= 32768)
        {
            result.EnsureCapacity((int)length);
            length = GetFinalPathNameByHandle(handle, result, (uint)result.Capacity, 1);
            if (length == 0)
                length = GetFinalPathNameByHandle(handle, result, (uint)result.Capacity, 0);
        }
        if (length == 0)
            return DirectoryLookupFailure(path);
        if (length >= result.Capacity)
            return null;

        var resolved = result.ToString();
        return resolved.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + resolved[8..] : resolved;
    }

    private static string? DirectoryLookupFailure(string path)
    {
        var error = Marshal.GetLastWin32Error();
        // Only a missing directory can be retried through its parent. Keep the native
        // cause so contention and disconnected storage remain distinguishable.
        if (error is 2 or 3)
            return null;
        throw new IOException($"Could not resolve the physical directory '{path}'.", new System.ComponentModel.Win32Exception(error));
    }

    private static string? TryGetFullPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return null; }
    }

    private static bool TryGetUncShareRoot(string path, out string root)
    {
        var normalized = NormalizePathText(path);
        root = "";

        if (normalized.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            var parts = normalized[8..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                root = $@"\\{parts[0]}\{parts[1]}";
                return true;
            }
        }

        if (!normalized.StartsWith(@"\\", StringComparison.Ordinal) ||
            normalized.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return false;
        }

        var shareParts = normalized[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (shareParts.Length < 2)
            return false;

        root = $@"\\{shareParts[0]}\{shareParts[1]}";
        return true;
    }

    private static bool TryGetWindowsVolumeName(string fullPath, out string volumeName, out string mountPath)
    {
        volumeName = "";
        mountPath = "";
        var volumePath = new StringBuilder(512);
        if (!GetVolumePathName(fullPath, volumePath, (uint)volumePath.Capacity))
            return false;
        mountPath = volumePath.ToString();

        var volume = new StringBuilder(512);
        if (!GetVolumeNameForVolumeMountPoint(mountPath, volume, (uint)volume.Capacity))
            return false;

        volumeName = volume.ToString();
        return !string.IsNullOrWhiteSpace(volumeName);
    }

    private static string NormalizePathText(string value) =>
        value.Replace('/', '\\').ToLowerInvariant();

    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out ulong available,
        out ulong totalBytes, out ulong totalFreeBytes);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
        IntPtr security, FileMode disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle path, StringBuilder result, uint length, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumePathName(
        string lpszFileName,
        StringBuilder lpszVolumePathName,
        uint cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPoint(
        string lpszVolumeMountPoint,
        StringBuilder lpszVolumeName,
        uint cchBufferLength);
}
