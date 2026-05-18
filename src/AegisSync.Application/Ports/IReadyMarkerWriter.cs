namespace AegisSync.Application;

public interface IReadyMarkerWriter
{
    // SR-STAGE-006: writes a `*.ready.json.tmp` first and atomically renames to `*.ready.json`.
    // Returns the final marker path.
    Task<string> WriteAsync(
        ReadyMarker marker,
        string markerDirectory,
        CancellationToken cancellationToken = default);
}
