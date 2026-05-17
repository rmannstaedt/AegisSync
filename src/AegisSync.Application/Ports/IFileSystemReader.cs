namespace AegisSync.Application;

public interface IFileSystemReader
{
    IAsyncEnumerable<FileSystemEntry> EnumerateAsync(string rootPath, CancellationToken cancellationToken = default);
}
