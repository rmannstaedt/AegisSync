namespace AegisSync.Application;

// Carries the endpoints' folder observations through the durable action journal.
internal static class VerifiedCopyRootDetails
{
    public static void AddTo(Dictionary<string, string> details, VerifiedCopyRoots? roots)
    {
        if (roots is null)
            return;

        Add("left", roots.Left);
        Add("right", roots.Right);

        void Add(string side, ObservedSyncRoot root)
        {
            details[side + "CopyRootPath"] = root.PhysicalPath;
            details[side + "CopyRootVolume"] = root.VolumeIdentity;
            details[side + "CopyRootId"] = root.DirectoryIdentity ?? "";
        }
    }

    public static VerifiedCopyRoots? Read(IReadOnlyDictionary<string, string> details) =>
        ReadRoot("left", details) is { } left && ReadRoot("right", details) is { } right ? new(left, right) : null;

    private static ObservedSyncRoot? ReadRoot(string side, IReadOnlyDictionary<string, string> details) =>
        details.TryGetValue(side + "CopyRootPath", out var path) && !string.IsNullOrWhiteSpace(path) &&
        details.TryGetValue(side + "CopyRootVolume", out var volume) && !string.IsNullOrWhiteSpace(volume) &&
        details.TryGetValue(side + "CopyRootId", out var id) && !string.IsNullOrWhiteSpace(id)
            ? new(path, volume, Present: true, id)
            : null;
}
