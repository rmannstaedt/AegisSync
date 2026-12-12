namespace AegisSync.Application;

// Compares finished discovery inputs after checking that neither side lost file evidence.
public static class ManifestComparison
{
    // A scan error is an unknown observation. Treating it as a missing file can approve an unsafe plan.
    public static DiffResult Compare(ManifestDocument left, ManifestDocument right, CompareMode mode)
    {
        RequireSuccessfulScan(left, "Source");
        RequireSuccessfulScan(right, "Destination");
        return mode switch
        {
            CompareMode.Fast => new FastComparer().Compare(left.Entries, right.Entries),
            CompareMode.Checksum => new ChecksumComparer().Compare(left.Entries, right.Entries),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
    }

    private static void RequireSuccessfulScan(ManifestDocument manifest, string side)
    {
        if (manifest.Errors.Count == 0)
            return;

        var first = manifest.Errors[0];
        throw new InvalidDataException(
            $"{side} scan of '{manifest.Header.RootPath}' recorded {manifest.Errors.Count} error(s). " +
            $"First error at '{first.RelativePath.Value}': {first.Error}");
    }
}
