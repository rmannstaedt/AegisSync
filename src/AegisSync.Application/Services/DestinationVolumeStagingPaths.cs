namespace AegisSync.Application;

public static class DestinationVolumeStagingPaths
{
    public const string StagingRootFolderName = ".AegisSyncStaging";

    public static string ResolveStagingRoot(string finalDestinationPath, string? configuredStagingRoot = null)
    {
        var destinationRoot = Path.GetPathRoot(Path.GetFullPath(finalDestinationPath));
        if (!string.IsNullOrWhiteSpace(configuredStagingRoot))
        {
            var configured = Path.GetFullPath(configuredStagingRoot);
            var configuredRoot = Path.GetPathRoot(configured);
            if (!SameRoot(destinationRoot, configuredRoot))
            {
                throw new InvalidOperationException(
                    $"Configured staging root '{configuredStagingRoot}' is not on the same volume as '{finalDestinationPath}'.");
            }

            return configured;
        }

        var root = destinationRoot;
        if (string.IsNullOrEmpty(root))
            throw new InvalidOperationException(
                $"Cannot determine volume root from '{finalDestinationPath}'.");

        return Path.Combine(root, StagingRootFolderName);
    }

    private static bool SameRoot(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        return comparer.Equals(
            left.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            right.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    }
}
