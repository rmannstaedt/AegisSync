using System.Runtime.CompilerServices;

namespace AegisSync.Application.Tests;

// Provides a controllable file system reader so the test can exercise its caller in isolation.
public sealed class FakeFileSystemReader : IFileSystemReader
{
    private readonly IReadOnlyList<FileSystemEntry> _entries;

    public FakeFileSystemReader(IReadOnlyList<FileSystemEntry> entries) => _entries = entries;

    public int Traversals { get; private set; }

    public async IAsyncEnumerable<FileSystemEntry> EnumerateAsync(
        string rootPath,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Traversals++;
        foreach (var entry in _entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return entry;
            await Task.Yield();
        }
    }
}
