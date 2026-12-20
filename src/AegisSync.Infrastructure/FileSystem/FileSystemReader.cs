namespace AegisSync.Infrastructure;

// Streams directory entries, skips traversal aliases and records per-path enumeration failures.
public sealed class FileSystemReader(WindowsEndpointPathPolicy? restrictedPaths = null) : IFileSystemReader
{
    private static readonly EnumerationOptions EnumOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        // Skip reparse points (symlinks, junctions) to prevent traversal loops.
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    private static readonly EnumerationOptions TreeOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0
    };

    public FileSystemEntry RetryLockedMetadata(FileSystemEntry entry)
    {
        var path = entry.AbsolutePath;
        using var pin = (restrictedPaths ?? (OperatingSystem.IsWindows()
            ? new WindowsEndpointPathPolicy([Path.GetPathRoot(path)!]) : null))?.Pin(path, holdLeaf: true);
        var info = new FileInfo(path);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("A locked inventory path changed to a reparse point.");
        return new FileSystemEntry(entry.RelativePath, path, info.Length, new DateTimeOffset(info.LastWriteTimeUtc));
    }

    public IAsyncEnumerable<FileSystemEntry> EnumerateAsync(
        string rootPath, CancellationToken cancellationToken = default) =>
        EnumerateCoreAsync(rootPath, includeDirectories: false, cancellationToken);

    public IAsyncEnumerable<FileSystemEntry> EnumerateTreeAsync(
        string rootPath, CancellationToken cancellationToken = default) =>
        EnumerateCoreAsync(rootPath, includeDirectories: true, cancellationToken);

    private async IAsyncEnumerable<FileSystemEntry> EnumerateCoreAsync(
        string rootPath,
        bool includeDirectories,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var pending = new Stack<DirectoryFrame>();
        var pathPolicy = restrictedPaths;
        if (includeDirectories && pathPolicy is null && OperatingSystem.IsWindows())
            pathPolicy = new WindowsEndpointPathPolicy([Path.GetFullPath(rootPath)]);
        pending.Push(new DirectoryFrame(rootPath, pathPolicy, includeDirectories));

        try
        {
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var frame = pending.Peek();
                if (!frame.FilesCompleted)
                {
                    var openError = frame.EnsureFileEnumerator(rootPath);
                    if (openError is not null)
                    {
                        yield return openError;
                        DisposeTopFrame(pending);
                        await Task.Yield();
                        continue;
                    }

                    if (includeDirectories && frame.TakeDirectoryEntry(rootPath) is { } directory)
                        yield return directory;

                    var hasFile = frame.TryMoveNextFile(rootPath, out var fullPath, out var enumerationError);
                    if (enumerationError is not null)
                    {
                        yield return enumerationError;
                        DisposeTopFrame(pending);
                        await Task.Yield();
                        continue;
                    }

                    if (hasFile)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        long size = 0;
                        DateTimeOffset lastModified = default;
                        FileSystemEntry? fileError = null;
                        try
                        {
                            var info = new FileInfo(fullPath!);
                            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                if (includeDirectories)
                                    throw new IOException("Mirror inventory encountered a file reparse point.");
                                continue;
                            }
                            size = info.Length;
                            lastModified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
                        }
                        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                        {
                            fileError = ErrorEntry(rootPath, fullPath!, ex.Message) with { Locked = FileContention.IsLock(ex) };
                        }
                        if (fileError is not null)
                        {
                            yield return fileError;
                            await Task.Yield();
                            continue;
                        }

                        var relative = Path.GetRelativePath(rootPath, fullPath!);
                        var relativePath = RelativeFilePath.Parse(relative);

                        yield return new FileSystemEntry(
                            relativePath,
                            fullPath!,
                            size,
                            lastModified);

                        await Task.Yield();
                        continue;
                    }

                    frame.CompleteFiles();
                }

                if (!frame.DirectoriesCompleted)
                {
                    var openError = frame.EnsureDirectoryEnumerator(rootPath);
                    if (openError is not null)
                    {
                        yield return openError;
                        DisposeTopFrame(pending);
                        await Task.Yield();
                        continue;
                    }

                    var hasSubdirectory = frame.TryMoveNextDirectory(
                        rootPath,
                        out var subdirectory,
                        out var enumerationError);
                    if (enumerationError is not null)
                    {
                        yield return enumerationError;
                        DisposeTopFrame(pending);
                        await Task.Yield();
                        continue;
                    }

                    if (hasSubdirectory)
                    {
                        pending.Push(new DirectoryFrame(subdirectory!, pathPolicy, includeDirectories));
                        continue;
                    }

                    frame.CompleteDirectories();
                }

                DisposeTopFrame(pending);
                await Task.Yield();
            }
        }
        finally
        {
            while (pending.Count > 0)
            {
                DisposeTopFrame(pending);
            }
        }
    }

    private static void DisposeTopFrame(Stack<DirectoryFrame> pending)
    {
        if (pending.Count == 0)
            return;
        pending.Pop().Dispose();
    }

    // Holds one directory's pins and enumerators until its children are discovered.
    private sealed class DirectoryFrame(string currentDirectory, WindowsEndpointPathPolicy? restrictedPaths, bool includeDirectories) : IDisposable
    {
        private IEnumerator<string>? _files;
        private IEnumerator<string>? _directories;
        private IDisposable? _pins;
        private bool _directoryEntryReported;

        public FileSystemEntry? TakeDirectoryEntry(string rootPath)
        {
            if (_directoryEntryReported || currentDirectory == rootPath)
                return null;

            _directoryEntryReported = true;
            return new FileSystemEntry(RelativeFilePath.Parse(Path.GetRelativePath(rootPath, currentDirectory)),
                currentDirectory, 0, default, IsDirectory: true);
        }

        public bool FilesCompleted { get; private set; }
        public bool DirectoriesCompleted { get; private set; }

        public FileSystemEntry? EnsureFileEnumerator(string rootPath)
        {
            if (_files is not null)
                return null;

            try
            {
                _pins = restrictedPaths?.Pin(currentDirectory, holdLeaf: true);
                if (includeDirectories && (File.GetAttributes(currentDirectory) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Mirror inventory encountered a directory reparse point.");
                _files = Directory.EnumerateFiles(currentDirectory, "*", includeDirectories ? TreeOptions : EnumOptions).GetEnumerator();
                return null;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                FilesCompleted = true;
                DirectoriesCompleted = true;
                return ErrorEntry(rootPath, currentDirectory, ex.Message);
            }
        }

        public bool TryMoveNextFile(
            string rootPath,
            out string? fullPath,
            out FileSystemEntry? error)
        {
            fullPath = null;
            error = null;
            try
            {
                if (_files is null || !_files.MoveNext())
                    return false;

                fullPath = _files.Current;
                return true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                FilesCompleted = true;
                DirectoriesCompleted = true;
                error = ErrorEntry(rootPath, currentDirectory, ex.Message);
                return false;
            }
        }

        public void CompleteFiles()
        {
            FilesCompleted = true;
            _files?.Dispose();
            _files = null;
        }

        public FileSystemEntry? EnsureDirectoryEnumerator(string rootPath)
        {
            if (_directories is not null)
                return null;

            try
            {
                _directories = Directory.EnumerateDirectories(currentDirectory, "*", includeDirectories ? TreeOptions : EnumOptions).GetEnumerator();
                return null;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                DirectoriesCompleted = true;
                return ErrorEntry(rootPath, currentDirectory, ex.Message);
            }
        }

        public bool TryMoveNextDirectory(
            string rootPath,
            out string? subdirectory,
            out FileSystemEntry? error)
        {
            subdirectory = null;
            error = null;
            try
            {
                if (_directories is null || !_directories.MoveNext())
                    return false;

                subdirectory = _directories.Current;
                return true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                DirectoriesCompleted = true;
                error = ErrorEntry(rootPath, currentDirectory, ex.Message);
                return false;
            }
        }

        public void CompleteDirectories()
        {
            DirectoriesCompleted = true;
            _directories?.Dispose();
            _directories = null;
        }

        public void Dispose()
        {
            _files?.Dispose();
            _directories?.Dispose();
            _pins?.Dispose();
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
