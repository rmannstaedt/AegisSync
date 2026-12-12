namespace AegisSync.Application.Tests;

// Provides a controllable manifest writer so the test can exercise its caller in isolation.
public sealed class FakeManifestWriter : IManifestWriter
{
    public ManifestHeader? WrittenHeader { get; private set; }
    public List<ManifestFileEntry> WrittenEntries { get; } = [];
    public List<ManifestErrorEntry> WrittenErrors { get; } = [];
    public ManifestFooter? WrittenFooter { get; private set; }

    public IManifestWriteSession Open(string outputPath) => new Session(this);

    // Captures each manifest record sent through the fake writer for later assertions.
    private sealed class Session(FakeManifestWriter owner) : IManifestWriteSession
    {
        public Task WriteHeaderAsync(ManifestHeader header, CancellationToken cancellationToken = default)
        {
            owner.WrittenHeader = header;
            return Task.CompletedTask;
        }

        public Task WriteFileEntryAsync(ManifestFileEntry entry, CancellationToken cancellationToken = default)
        {
            owner.WrittenEntries.Add(entry);
            return Task.CompletedTask;
        }

        public Task WriteErrorEntryAsync(ManifestErrorEntry entry, CancellationToken cancellationToken = default)
        {
            owner.WrittenErrors.Add(entry);
            return Task.CompletedTask;
        }

        public Task WriteFooterAsync(ManifestFooter footer, CancellationToken cancellationToken = default)
        {
            owner.WrittenFooter = footer;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
