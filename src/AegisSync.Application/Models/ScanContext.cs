namespace AegisSync.Application;

/// <summary>
/// Bundles per-scan identity and cancellation so they travel together through port calls.
/// </summary>
public sealed record ScanContext(string JobId, CancellationToken CancellationToken)
{
    public static ScanContext None => new(string.Empty, CancellationToken.None);
}
