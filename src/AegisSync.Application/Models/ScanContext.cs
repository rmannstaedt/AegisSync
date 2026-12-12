namespace AegisSync.Application;

// Associates a manifest with the run and pair that requested discovery.
/// <summary>
/// Bundles per-scan identity and cancellation so they travel together through port calls.
/// </summary>
public sealed record ScanContext(string JobId, CancellationToken CancellationToken)
{
    public static ScanContext None => new(string.Empty, CancellationToken.None);
}
