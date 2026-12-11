using System.Runtime.InteropServices;
using System.Text;

namespace AegisSync.Infrastructure;

public sealed class WindowsVolumeIdentityResolver : IEndpointVolumeIdentityResolver
{
    public string ResolveLaneKey(string localPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);

        var normalizedInput = NormalizePathText(localPath.Trim());
        if (!Path.IsPathFullyQualified(normalizedInput))
            return $"path:{normalizedInput}";

        var fullPath = TryGetFullPath(normalizedInput) ?? normalizedInput;
        if (TryGetUncShareRoot(fullPath, out var uncRoot))
            return $"unc:{NormalizePathText(uncRoot)}";

        if (OperatingSystem.IsWindows() && TryGetWindowsVolumeName(fullPath, out var volumeName))
            return $"volume:{NormalizePathText(volumeName.TrimEnd('\\'))}";

        var root = Path.GetPathRoot(fullPath);
        if (!string.IsNullOrWhiteSpace(root))
            return $"root:{NormalizePathText(root.TrimEnd('\\'))}\\";

        return $"path:{NormalizePathText(fullPath)}";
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

    private static bool TryGetWindowsVolumeName(string fullPath, out string volumeName)
    {
        volumeName = "";
        var volumePath = new StringBuilder(512);
        if (!GetVolumePathName(fullPath, volumePath, (uint)volumePath.Capacity))
            return false;

        var volume = new StringBuilder(512);
        if (!GetVolumeNameForVolumeMountPoint(volumePath.ToString(), volume, (uint)volume.Capacity))
            return false;

        volumeName = volume.ToString();
        return !string.IsNullOrWhiteSpace(volumeName);
    }

    private static string NormalizePathText(string value) =>
        value.Replace('/', '\\').ToLowerInvariant();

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
