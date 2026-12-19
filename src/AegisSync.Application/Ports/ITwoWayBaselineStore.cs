namespace AegisSync.Application;

// Holds two complete endpoint observations and their binding to the saved folder pair.
public sealed record TwoWaySnapshot(TwoWaySnapshotMetadata Metadata, ManifestDocument Left, ManifestDocument Right)
{
    public IReadOnlyList<OneWayCopyProof>? PriorOneWayCopies { get; init; }
    public IReadOnlyList<string>? IncompleteHistoryPaths { get; init; }
}

// Records a common file version proved by a finalized one-way copy.
public sealed record OneWayCopyProof(string Path, string RunId, long SizeBytes, string Sha256, bool SameFolders = false,
    DateTimeOffset? LastModifiedUtc = null);

// Separates immutable Review evidence from the current verified generation of a pair.
public interface ITwoWayBaselineStore
{
    Task<TwoWaySnapshot?> ReadCurrentAsync(TwoWayPairBinding pair, CancellationToken cancellationToken);
    Task<TwoWaySnapshot> ReadReviewAsync(string snapshotId, CancellationToken cancellationToken);
    Task SaveReviewAsync(TwoWaySnapshot snapshot, CancellationToken cancellationToken);
    Task<TwoWaySnapshot?> FindSettlementAsync(string id, CancellationToken cancellationToken);
    Task SaveSettlementAsync(TwoWaySnapshot snapshot, CancellationToken cancellationToken);
    Task PublishAsync(TwoWaySnapshot settled, CancellationToken cancellationToken);
}
