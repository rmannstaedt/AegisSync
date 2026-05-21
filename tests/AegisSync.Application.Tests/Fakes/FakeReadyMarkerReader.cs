namespace AegisSync.Application.Tests;

public sealed class FakeReadyMarkerReader : IReadyMarkerReader
{
    private readonly Dictionary<string, ReadyMarker> _byPath = new(StringComparer.OrdinalIgnoreCase);
    public Func<string, Exception>? ThrowFactory { get; set; }

    public void Configure(string markerPath, ReadyMarker marker) => _byPath[markerPath] = marker;

    public Task<ReadyMarker> ReadAsync(string markerPath, CancellationToken cancellationToken = default)
    {
        if (ThrowFactory is not null) throw ThrowFactory(markerPath);
        if (_byPath.TryGetValue(markerPath, out var m)) return Task.FromResult(m);
        throw new FileNotFoundException(markerPath);
    }
}
