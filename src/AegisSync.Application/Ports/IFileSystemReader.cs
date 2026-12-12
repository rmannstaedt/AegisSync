namespace AegisSync.Application;

// Streams discovered files and enumeration errors so callers can distinguish missing from unreadable.
public interface IFileSystemReader
{
    IAsyncEnumerable<FileSystemEntry> EnumerateAsync(string rootPath, CancellationToken cancellationToken = default);
}
