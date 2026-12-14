namespace AegisSync.Application;

// Completes a reviewed inventory from signed per-file evidence without changing its observed scope.
internal static class ReviewInventoryProofs
{
    public static string[] MissingChecksums(TwoWayInventory current, TwoWayInventory other, CompareMode mode) =>
        current.Files.Where(item => !MirrorActions.IsSha256(item.Value.Checksum, item.Value.ChecksumAlgorithm) &&
                (mode == CompareMode.Checksum ||
                 !TwoWayInventory.Matches(item.Value, other.Files.GetValueOrDefault(item.Key), CompareMode.Fast)))
            .Select(item => item.Key.Value).Order(StringComparer.OrdinalIgnoreCase).ToArray();

    public static ManifestDocument Merge(ManifestDocument captured, ManifestDocument proofs, IReadOnlyList<string> requested)
    {
        var outstanding = requested.ToHashSet(StringComparer.Ordinal);
        if (proofs.Header.ObservedRoot != captured.Header.ObservedRoot ||
            proofs.Header.RootObservationOnly || proofs.Errors.Count != 0 || proofs.Footer.TotalErrors != 0 ||
            proofs.Directories.Count != 0 || proofs.Entries.Count != requested.Count)
            throw Changed();

        var original = captured.Entries.ToDictionary(file => file.RelativePath);
        var proved = new Dictionary<RelativeFilePath, ManifestFileEntry>();
        foreach (var proof in proofs.Entries)
        {
            if (!outstanding.Remove(proof.RelativePath.Value) ||
                !original.TryGetValue(proof.RelativePath, out var before) ||
                !TwoWayInventory.Matches(before, proof, CompareMode.Fast) ||
                proof.Status != FileStatus.Ok || !MirrorActions.IsSha256(proof.Checksum, proof.ChecksumAlgorithm))
                throw Changed();
            proved.Add(proof.RelativePath, proof);
        }

        return captured with { Entries = captured.Entries.Select(file => proved.GetValueOrDefault(file.RelativePath, file)).ToArray() };
    }

    private static InvalidDataException Changed() =>
        new("A reviewed file or root changed while collecting checksum proof. Select Refresh in Review.");
}
