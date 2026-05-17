namespace AegisSync.Application.Tests;

public sealed class FakeManifestReader : IManifestReader
{
    private readonly ManifestDocument _document;

    public FakeManifestReader(ManifestDocument document) => _document = document;

    public Task<ManifestDocument> ReadAsync(string sourcePath, CancellationToken cancellationToken = default)
        => Task.FromResult(_document);
}
