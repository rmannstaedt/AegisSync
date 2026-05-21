using System.Runtime.CompilerServices;

namespace AegisSync.Application.Tests;

public sealed class FakeFileSystemReader : IFileSystemReader
{
    private readonly IReadOnlyList<FileSystemEntry> _entries;

    public FakeFileSystemReader(IReadOnlyList<FileSystemEntry> entries) => _entries = entries;

    public async IAsyncEnumerable<FileSystemEntry> EnumerateAsync(
        string rootPath,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var entry in _entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return entry;
            await Task.Yield();
        }
    }
}
