namespace AegisSync.Application;

// Checks the physical identity named in signed two-way work before using its local paths.
internal static class EndpointSyncRoot
{
    public static IMirrorFileSystem FileSystem(IFileSystem fileSystem) => fileSystem as IMirrorFileSystem
        ?? throw new NotSupportedException("The endpoint cannot prove two-way filesystem identities.");

    public static void Require(IFileSystem fileSystem, EndpointWorkRequest request, IPathAllowlist policy,
        bool mustBePresent, bool settledRemoval = false)
    {
        if (request.ExpectedSyncRoot is not { } expected)
            return;
        var path = request.RootPath!;
        if (!policy.IsAllowed(path))
            throw new UnauthorizedAccessException($"The two-way root '{path}' is outside endpoint policy.");
        var actual = FileSystem(fileSystem).ObserveSyncRoot(path);
        if (!SameStorage(expected, actual) || (mustBePresent && (!expected.Present || !actual.Present)) ||
            (expected.Present && expected.DirectoryIdentity != actual.DirectoryIdentity &&
             !(settledRemoval && !actual.Present)))
            throw new InvalidDataException($"The two-way root '{path}' changed after Review. Select Refresh in Review.");
    }

    public static bool SameStorage(ObservedSyncRoot expected, ObservedSyncRoot actual) =>
        string.Equals(expected.VolumeIdentity, actual.VolumeIdentity, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(expected.PhysicalPath, actual.PhysicalPath, StringComparison.OrdinalIgnoreCase);

    public static void CheckLocalItemPath(EndpointWorkRequest request, EndpointWorkItem item, string actual)
    {
        var path = TwoWayOperations.TargetPath(request.RootPath!, RelativeFilePath.Parse(item.RelativePath));
        if (!string.Equals(path, actual, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A two-way copy path does not match the authorized root and relative path.");
    }
}
