namespace AegisSync.Infrastructure;

public sealed class FileSystemReader : IFileSystemReader
{
    private static readonly EnumerationOptions EnumOptions = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        // Skip reparse points (symlinks, junctions) to prevent traversal loops.
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    public async IAsyncEnumerable<FileSystemEntry> EnumerateAsync(
        string rootPath,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var fullPath in Directory.EnumerateFiles(rootPath, "*", EnumOptions))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var info = new FileInfo(fullPath);
            var relative = Path.GetRelativePath(rootPath, fullPath);
            var relativePath = RelativeFilePath.Parse(relative);

            yield return new FileSystemEntry(
                relativePath,
                fullPath,
                info.Length,
                new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));

            await Task.Yield();
        }
    }
}
