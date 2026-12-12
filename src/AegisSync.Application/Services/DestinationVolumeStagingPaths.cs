namespace AegisSync.Application;

// Selects the staging directory that shares a volume with a final destination.
public static class DestinationVolumeStagingPaths
{
    public const string StagingRootFolderName = ".AegisSyncStaging";

    public static string ResolveStagingRoot(
        string finalDestinationPath, string? configuredStagingRoot = null, IFileSystem? fileSystem = null)
    {
        var target = Path.GetFullPath(finalDestinationPath);
        var directory = Path.GetDirectoryName(target) ?? target;
        var destination = fileSystem?.ResolveStorageLocation(directory) ?? FileSystemStorageLocation.FromPath(directory);
        if (!string.IsNullOrWhiteSpace(configuredStagingRoot))
        {
            var configured = Path.GetFullPath(configuredStagingRoot);
            var staging = fileSystem?.ResolveStorageLocation(configured) ?? FileSystemStorageLocation.FromPath(configured);
            if (!string.Equals(destination.VolumeKey, staging.VolumeKey, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Configured staging root '{configuredStagingRoot}' is not on the same volume as '{finalDestinationPath}'.");
            }

            return configured;
        }

        var root = destination.VolumeRoot;
        if (string.IsNullOrEmpty(root))
            throw new InvalidOperationException(
                $"Cannot determine volume root from '{finalDestinationPath}'.");

        return Path.Combine(root, StagingRootFolderName);
    }

}
