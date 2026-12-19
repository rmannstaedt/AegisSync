namespace AegisSync.Application;

// Associates an ordinary plan revision with the trusted imports that produced it.
public sealed record ReviewInventory(FolderPair Pair, string LeftManifest, string RightManifest,
    DateTimeOffset? SelectionStartedAt = null);

// Keeps Review edits bound to the exact endpoint inventories used for a plan.
public interface IReviewInventoryStore
{
    /// <summary>Publish the binding before returning a revision for further edits.</summary>
    Task SaveAsync(string planPath, string revision, ReviewInventory inventory, CancellationToken cancellationToken);
    /// <summary>Only absence returns null. A failed read cannot authorize reconstruction from live files.</summary>
    Task<ReviewInventory?> ReadAsync(string planPath, string revision, CancellationToken cancellationToken);
}
