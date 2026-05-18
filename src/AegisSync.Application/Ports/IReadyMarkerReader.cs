namespace AegisSync.Application;

public interface IReadyMarkerReader
{
    Task<ReadyMarker> ReadAsync(string markerPath, CancellationToken cancellationToken = default);
}
