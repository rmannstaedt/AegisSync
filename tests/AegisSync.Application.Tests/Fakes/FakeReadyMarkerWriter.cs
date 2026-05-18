namespace AegisSync.Application.Tests;

// Writes markers into a FakeFileSystem so the executor's EnumerateFiles + FileExists picks them up,
// and stores the typed marker for FakeReadyMarkerReader to return.
public sealed class FakeReadyMarkerWriter : IReadyMarkerWriter
{
    private readonly FakeFileSystem _fs;
    private readonly FakeReadyMarkerReader? _reader;

    public FakeReadyMarkerWriter(FakeFileSystem fs, FakeReadyMarkerReader? reader = null)
    {
        _fs = fs;
        _reader = reader;
    }

    public Task<string> WriteAsync(
        ReadyMarker marker,
        string markerDirectory,
        CancellationToken cancellationToken = default)
    {
        var fileName = EndpointJobLayout.MarkerFileName(marker.RunId, marker.ActionId);
        var path = System.IO.Path.Combine(markerDirectory, fileName);

        _fs.EnsureDirectoryFor(path);
        _fs.AddFile(path, "{}"u8.ToArray(), DateTimeOffset.UtcNow);
        _reader?.Configure(path, marker);
        return Task.FromResult(path);
    }
}
