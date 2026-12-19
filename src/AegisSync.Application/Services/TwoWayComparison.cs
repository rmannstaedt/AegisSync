namespace AegisSync.Application;

// Owns file equality for two-way Review, directional overrides and verified one-way history.
// The presence of transfer digests must never switch a Fast comparison into Deep.
internal sealed class TwoWayComparison(TwoWaySnapshotMetadata metadata)
{
    private readonly bool _legacy = metadata.ComparisonRules switch
    {
        ReviewComparisonRules.ModeSpecific => false,
        ReviewComparisonRules.Legacy => true,
        _ => throw new InvalidDataException("Unknown comparison rules. Select Refresh in Review.")
    };

    private readonly bool _legacyProofs = metadata.ComparisonRules == ReviewComparisonRules.Legacy &&
        Guid.TryParseExact(metadata.Id, "N", out var id) && id.Version == 7;

    public bool MetadataOnly => !_legacy && metadata.CompareMode == CompareMode.Fast;

    // History asks which side changed. Deep can also receive older inventories containing
    // a known edit to a survivor. Preserve that evidence without requesting any extra reads.
    public CompareMode HistoryMode(ManifestFileEntry? left, ManifestFileEntry? right)
    {
        if (metadata.CompareMode == CompareMode.Fast)
            return CompareMode.Fast;
        return left is { Checksum: null } || right is { Checksum: null } ? CompareMode.Fast : CompareMode.Checksum;
    }

    public bool Matches(ManifestFileEntry? left, ManifestFileEntry? right)
    {
        if (left is null || right is null)
            return left is null && right is null;
        if (MetadataOnly)
            return FastComparer.MatchesMetadata(left, right);

        // Before explicit rules, v4 snapshots used metadata in Fast and v7 used available proofs.
        if (metadata.CompareMode == CompareMode.Checksum && left.SizeBytes == right.SizeBytes &&
            (left.Checksum is null || right.Checksum is null))
            throw new InvalidDataException($"Missing SHA-256 comparison for '{left.RelativePath}'. Select Refresh in Review.");
        var content = !_legacy || _legacyProofs ? ManifestComparison.MatchContentProof(left, right) : null;
        return content ?? TwoWayInventory.Matches(left, right, metadata.CompareMode);
    }

    public bool CanUsePriorCopy(ManifestFileEntry? left, ManifestFileEntry? right, OneWayCopyProof prior)
    {
        if (MetadataOnly)
            return prior.LastModifiedUtc is not null;
        if (left is null || right is null)
            return (left ?? right)?.Checksum is not null || prior.LastModifiedUtc is not null;
        return left.SizeBytes != right.SizeBytes || ManifestComparison.MatchContentProof(left, right) == false;
    }

    public bool MatchesPriorCopy(ManifestFileEntry file, OneWayCopyProof prior) =>
        file.SizeBytes == prior.SizeBytes && (MetadataOnly || file.Checksum is null
            ? file.LastModifiedUtc == prior.LastModifiedUtc
            : string.Equals(file.Checksum, prior.Sha256, StringComparison.OrdinalIgnoreCase));

    public ActionReason DifferenceReason(ManifestFileEntry left, ManifestFileEntry right)
    {
        if (_legacy)
            return ActionReason.HashDiffers;
        if (left.SizeBytes != right.SizeBytes)
            return ActionReason.SizeDiffers;
        if (!MetadataOnly)
            return ActionReason.HashDiffers;
        return left.LastModifiedUtc > right.LastModifiedUtc ? ActionReason.NewerLeft : ActionReason.NewerRight;
    }
}
