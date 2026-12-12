namespace AegisSync.Application.Tests;

// Provides a controllable manifest reader so the test can exercise its caller in isolation.
public sealed class FakeManifestReader : IManifestReader
{
    private readonly ManifestDocument _document;

    public FakeManifestReader(ManifestDocument document) => _document = document;

    public Task<ManifestDocument> ReadAsync(string sourcePath, CancellationToken cancellationToken = default)
        => Task.FromResult(_document);
}
