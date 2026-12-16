namespace AegisSync.Application;

// Associates an ordinary plan revision with the trusted imports that produced it.
public sealed record ReviewInventory(FolderPair Pair, string LeftManifest, string RightManifest,
    DateTimeOffset? SelectionStartedAt = null);

public interface IReviewInventoryStore
{
    Task SaveAsync(string planPath, string revision, ReviewInventory inventory, CancellationToken cancellationToken);
    Task<ReviewInventory?> ReadAsync(string planPath, string revision, CancellationToken cancellationToken);
}
