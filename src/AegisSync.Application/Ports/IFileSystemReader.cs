namespace AegisSync.Application;

// Streams discovered files and enumeration errors so callers can distinguish missing from unreadable.
public interface IFileSystemReader
{
    FileSystemEntry RetryLockedMetadata(FileSystemEntry entry) => entry;
    IAsyncEnumerable<FileSystemEntry> EnumerateAsync(string rootPath, CancellationToken cancellationToken = default);
    IAsyncEnumerable<FileSystemEntry> EnumerateTreeAsync(string rootPath, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This filesystem reader does not provide complete directory inventories.");
}
