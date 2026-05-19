namespace AegisSync.Infrastructure;

public sealed class FileSystemReader : IFileSystemReader
{
    private static readonly EnumerationOptions EnumOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        // Skip reparse points (symlinks, junctions) to prevent traversal loops.
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    public async IAsyncEnumerable<FileSystemEntry> EnumerateAsync(
        string rootPath,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var pending = new Stack<string>();
        pending.Push(rootPath);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var directory = pending.Pop();
            IEnumerable<string>? files = null;
            FileSystemEntry? directoryError = null;
            try
            {
                files = Directory.EnumerateFiles(directory, "*", EnumOptions).ToArray();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                directoryError = ErrorEntry(rootPath, directory, ex.Message);
            }
            if (directoryError is not null)
            {
                yield return directoryError;
                continue;
            }

            foreach (var fullPath in files!)
            {
                cancellationToken.ThrowIfCancellationRequested();

                long size = 0;
                DateTimeOffset lastModified = default;
                FileSystemEntry? fileError = null;
                try
                {
                    var info = new FileInfo(fullPath);
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                    size = info.Length;
                    lastModified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                {
                    fileError = ErrorEntry(rootPath, fullPath, ex.Message);
                }
                if (fileError is not null)
                {
                    yield return fileError;
                    continue;
                }

                var relative = Path.GetRelativePath(rootPath, fullPath);
                var relativePath = RelativeFilePath.Parse(relative);

                yield return new FileSystemEntry(
                    relativePath,
                    fullPath,
                    size,
                    lastModified);

                await Task.Yield();
            }

            IEnumerable<string>? subdirectories = null;
            FileSystemEntry? subdirectoryError = null;
            try
            {
                subdirectories = Directory.EnumerateDirectories(directory, "*", EnumOptions).ToArray();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                subdirectoryError = ErrorEntry(rootPath, directory, ex.Message);
            }
            if (subdirectoryError is not null)
            {
                yield return subdirectoryError;
                continue;
            }

            foreach (var subdirectory in subdirectories!)
            {
                cancellationToken.ThrowIfCancellationRequested();
                pending.Push(subdirectory);
            }

            await Task.Yield();
        }
    }

    private static FileSystemEntry ErrorEntry(string rootPath, string failedPath, string message)
    {
        var relative = Path.GetRelativePath(rootPath, failedPath);
        if (relative is "." or "")
            relative = "_root";
        return new FileSystemEntry(
            RelativeFilePath.Parse(relative),
            failedPath,
            0,
            default,
            message);
    }
}
