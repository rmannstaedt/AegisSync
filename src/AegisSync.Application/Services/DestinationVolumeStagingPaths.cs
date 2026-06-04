namespace AegisSync.Application;

public static class DestinationVolumeStagingPaths
{
    public const string StagingRootFolderName = ".AegisSyncStaging";

    public static string ResolveStagingRoot(string finalDestinationPath)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(finalDestinationPath));
        if (string.IsNullOrEmpty(root))
            throw new InvalidOperationException(
                $"Cannot determine volume root from '{finalDestinationPath}'.");

        return Path.Combine(root, StagingRootFolderName);
    }
}
