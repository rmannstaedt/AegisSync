namespace AegisSync.Application;

// Validates that an endpoint inventory is complete and can be compared without ambiguous paths.
internal sealed class TwoWayInventory
{
    public TwoWayInventory(ManifestDocument document)
    {
        Root = document.Header.ObservedRoot
            ?? throw new InvalidDataException("The endpoint did not prove the configured root's presence and storage.");
        if (document.Header.RootObservationOnly || string.IsNullOrWhiteSpace(Root.PhysicalPath) || string.IsNullOrWhiteSpace(Root.VolumeIdentity) ||
            Root.Present != !string.IsNullOrWhiteSpace(Root.DirectoryIdentity) ||
            document.Footer.TotalDirectories != document.Directories.Count || document.Errors.Count != 0 ||
            document.Footer.TotalErrors != 0 || document.Footer.TotalFiles != document.Entries.Count ||
            (!Root.Present && (document.Entries.Count != 0 || document.Directories.Count != 0)))
            throw new InvalidDataException("Two-way sync requires a complete, error-free inventory of the configured root.");

        Files = new Dictionary<RelativeFilePath, ManifestFileEntry>();
        Directories = new HashSet<RelativeFilePath>();
        if (Root.Present)
            Directories.Add(RelativeFilePath.ConfiguredRoot);
        foreach (var directory in document.Directories)
        {
            CheckPath(directory);
            if (!Directories.Add(directory))
                throw Collision(directory);
        }
        foreach (var file in document.Entries)
        {
            CheckPath(file.RelativePath);
            if (file.Status != FileStatus.Ok || file.SizeBytes < 0 ||
                ((file.Checksum is not null || file.ChecksumAlgorithm is not null) &&
                 !MirrorActions.IsSha256(file.Checksum, file.ChecksumAlgorithm)))
                throw new InvalidDataException($"The endpoint could not prove a stable file at '{file.RelativePath}'. Select Refresh in Review.");
            if (Directories.Contains(file.RelativePath) || !Files.TryAdd(file.RelativePath, file))
                throw Collision(file.RelativePath);
        }

        RequireParents();
    }

    public void RequireParents()
    {
        foreach (var path in Files.Keys.Concat(Directories).Where(path => path != RelativeFilePath.ConfiguredRoot))
        {
            var parent = ParentOf(path)!;
            if (!Directories.TryGetValue(parent, out var actual) || actual.Value != parent.Value)
                throw new InvalidDataException($"The endpoint inventory has no unambiguous directory for '{path}'.");
        }
    }

    public ObservedSyncRoot Root { get; }
    public Dictionary<RelativeFilePath, ManifestFileEntry> Files { get; }
    public HashSet<RelativeFilePath> Directories { get; }

    public static bool Matches(ManifestFileEntry? left, ManifestFileEntry? right, CompareMode mode) =>
        left is null || right is null ? left is null && right is null :
        mode == CompareMode.Fast ? FastComparer.MatchesMetadata(left, right) :
        left.SizeBytes == right.SizeBytes && left.Checksum is not null &&
        string.Equals(left.Checksum, right.Checksum, StringComparison.OrdinalIgnoreCase);

    public static void CheckCompatible(TwoWayInventory left, TwoWayInventory right)
    {
        foreach (var file in left.Files.Keys)
        {
            if (right.Directories.Contains(file) ||
                (right.Files.TryGetValue(file, out var other) && other.RelativePath.Value != file.Value))
                throw Collision(file);
        }
        foreach (var directory in left.Directories)
        {
            if (right.Files.ContainsKey(directory) ||
                (right.Directories.TryGetValue(directory, out var other) && other.Value != directory.Value))
                throw Collision(directory);
        }
    }

    public static void RequireSameMetadata(ManifestDocument original, ManifestDocument hashed)
    {
        var first = new TwoWayInventory(original);
        var second = new TwoWayInventory(hashed);
        CheckCompatible(first, second);
        if (first.Root != second.Root || !first.Directories.SetEquals(second.Directories) ||
            first.Files.Count != second.Files.Count || first.Files.Any(entry =>
                !second.Files.TryGetValue(entry.Key, out var current) || !Matches(entry.Value, current, CompareMode.Fast)))
            throw new InvalidDataException("The inventory changed while collecting checksum proof. Select Refresh in Review.");
    }

    public static RelativeFilePath? ParentOf(RelativeFilePath path)
    {
        if (path == RelativeFilePath.ConfiguredRoot)
            return null;
        var index = path.Value.LastIndexOf('/');
        return index < 0 ? RelativeFilePath.ConfiguredRoot : RelativeFilePath.Parse(path.Value[..index]);
    }

    private static void CheckPath(RelativeFilePath path)
    {
        if (path.Value.Split('/').Any(part => !EndpointJobLayout.IsSafeSegment(part) ||
                                             part.EndsWith('.') || part.EndsWith(' ')))
            throw new InvalidDataException($"The relative path '{path}' is ambiguous or invalid.");
    }

    private static InvalidDataException Collision(RelativeFilePath path) =>
        new($"File and directory names collide at '{path}'. Correct the names and rescan the pair.");
}
