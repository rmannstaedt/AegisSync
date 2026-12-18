namespace AegisSync.Application.Tests;

// In-memory filesystem fake. All mutations are guarded by a single lock so the staged executor
// and an endpoint runner can run concurrently against the same fake state.
public class FakeFileSystem : IFileSystem
{
    // Provides a controllable file so the test can exercise its caller in isolation.
    public sealed class FakeFile
    {
        public required byte[] Content { get; set; }
        public required DateTimeOffset Mtime { get; set; }
        public FileObjectIdentity Identity { get; } = new(1, (ulong)Interlocked.Increment(ref _nextIdentity), 0);
    }

    private static long _nextIdentity;
    private readonly object _lock = new();
    private readonly Dictionary<string, FakeFile> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _directories = new(StringComparer.OrdinalIgnoreCase);

    public Func<string, string, byte[]>? ContentMutatorBeforeCopy { get; set; }
    public int CopyWithHashCallCount { get; private set; }
    public int CopyWithoutHashCallCount { get; private set; }
    public Action<string, string>? BeforeRename { get; set; }
    public Action<string>? AfterDisplacingDestination { get; set; }
    public Action<string, string>? AfterRename { get; set; }
    public Action<string>? AfterSetTimestamp { get; set; }
    public Func<CancellationToken, Task>? BeforeCopyAsync { get; set; }

    public Action<string>? BeforeIdentity { get; set; }
    public FileObjectIdentity? TryGetFileIdentity(string absolutePath)
    {
        BeforeIdentity?.Invoke(absolutePath);
        lock (_lock)
            return _files.GetValueOrDefault(absolutePath)?.Identity;
    }

    public void MoveOnSameVolume(string fromPath, string toPath, bool overwrite, FileObjectIdentity? expectedIdentity = null)
    {
        BeforeRename?.Invoke(fromPath, toPath);
        Move(fromPath, toPath, overwrite);
        AfterRename?.Invoke(fromPath, toPath);
    }

    public void ReplaceWithBackup(string stage, string destination, string backup,
        VerifiedFile expectedStage, VerifiedFile expectedDestination)
    {
        BeforeRename?.Invoke(stage, destination);
        lock (_lock)
        {
            if (TryGetFileIdentity(stage) != expectedStage.Identity || TryGetMetadata(stage) != expectedStage.Metadata ||
                TryGetFileIdentity(destination) != expectedDestination.Identity || TryGetMetadata(destination) != expectedDestination.Metadata)
                throw new NotSupportedException("A verified file changed before replacement.");

            Move(destination, backup, overwrite: false);
            AfterDisplacingDestination?.Invoke(destination);
            Move(stage, destination, overwrite: false);
        }
        AfterRename?.Invoke(stage, destination);
    }

    public bool TryDeleteVerifiedFile(string path, FileObjectIdentity expected)
    {
        lock (_lock)
            return TryGetFileIdentity(path) == expected && _files.Remove(path);
    }

    public bool TrySetLastModifiedUtc(
        string absolutePath, FileObjectIdentity identity, DateTimeOffset lastModifiedUtc)
    {
        lock (_lock)
        {
            if (!_files.TryGetValue(absolutePath, out var value) || value.Identity != identity)
                return false;
            value.Mtime = lastModifiedUtc;
        }
        AfterSetTimestamp?.Invoke(absolutePath);
        return true;
    }

    public void AddFile(string path, byte[] content, DateTimeOffset mtime)
    {
        lock (_lock)
        {
            _files[path] = new FakeFile { Content = content, Mtime = mtime };
            var dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) _directories.Add(dir);
        }
    }

    public void AddDirectory(string path)
    {
        lock (_lock) _directories.Add(path);
    }

    public Action<string>? BeforeFileExists { get; set; }

    public bool FileExists(string absolutePath)
    {
        BeforeFileExists?.Invoke(absolutePath);
        lock (_lock) return _files.ContainsKey(absolutePath);
    }

    public bool DirectoryExists(string absolutePath)
    {
        lock (_lock)
        {
            if (_directories.Contains(absolutePath)) return true;
            var prefix = absolutePath + System.IO.Path.DirectorySeparatorChar;
            return _files.Keys.Any(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }
    }

    public Action<string>? BeforeMetadata { get; set; }
    public FileMetadataSnapshot? TryGetMetadata(string absolutePath)
    {
        BeforeMetadata?.Invoke(absolutePath);
        lock (_lock)
        {
            return _files.TryGetValue(absolutePath, out var f)
                ? new FileMetadataSnapshot(f.Content.LongLength, f.Mtime)
                : null;
        }
    }

    public async Task<CopyOutcome> CopyWithHashAsync(
        string sourcePath,
        string destinationStagingPath,
        CancellationToken cancellationToken = default,
        IProgress<CopyProgress>? progress = null)
    {
        CopyWithHashCallCount++;
        if (BeforeCopyAsync is { } beforeCopy)
            await beforeCopy(cancellationToken);
        return CopyCore(sourcePath, destinationStagingPath, progress, hashContent: true);
    }

    public async Task<CopyOutcome> CopyAsync(
        string sourcePath,
        string destinationStagingPath,
        CancellationToken cancellationToken = default,
        IProgress<CopyProgress>? progress = null)
    {
        CopyWithoutHashCallCount++;
        if (BeforeCopyAsync is { } beforeCopy)
            await beforeCopy(cancellationToken);
        return CopyCore(sourcePath, destinationStagingPath, progress, hashContent: false);
    }

    private CopyOutcome CopyCore(
        string sourcePath,
        string destinationStagingPath,
        IProgress<CopyProgress>? progress,
        bool hashContent)
    {
        byte[] bytesToWrite;
        long beforeSize;
        DateTimeOffset beforeMtime;
        lock (_lock)
        {
            if (!_files.TryGetValue(sourcePath, out var src))
                throw new FileNotFoundException(sourcePath);
            beforeSize = src.Content.LongLength;
            beforeMtime = src.Mtime;
            bytesToWrite = ContentMutatorBeforeCopy?.Invoke(sourcePath, destinationStagingPath) ?? src.Content;
            _files[destinationStagingPath] = new FakeFile
            {
                Content = bytesToWrite,
                Mtime = DateTimeOffset.UtcNow
            };
        }
        progress?.Report(new CopyProgress(bytesToWrite.LongLength, beforeSize));

        lock (_lock)
        {
            var src = _files[sourcePath];
            if (src.Content.LongLength != beforeSize || src.Mtime != beforeMtime)
                return new CopyOutcome(bytesToWrite.LongLength, null, "SHA-256", FileStatus.Unstable);
        }

        if (!hashContent)
            return new CopyOutcome(bytesToWrite.LongLength, null, "SHA-256", FileStatus.Ok);

        var hash = System.Security.Cryptography.SHA256.HashData(bytesToWrite);
        var hex = Convert.ToHexString(hash).ToLowerInvariant();
        return new CopyOutcome(bytesToWrite.LongLength, hex, "SHA-256", FileStatus.Ok);
    }

    public bool DenyPayloadArchive { get; init; }
    public bool RetainStage { get; init; }
    public int ArchiveAttempts { get; private set; }

    public void PreserveFailedEndpointPayload(string fromPath, string toPath)
    {
        ArchiveAttempts++;
        if (RetainStage)
            return;
        if (DenyPayloadArchive)
            throw new UnauthorizedAccessException("Archive unavailable.");
        Move(fromPath, toPath, overwrite: true);
    }

    public Action<string, string>? BeforeMove { get; set; }

    public void Move(string fromPath, string toPath, bool overwrite)
    {
        BeforeMove?.Invoke(fromPath, toPath);
        lock (_lock)
        {
            if (!_files.TryGetValue(fromPath, out var f))
                throw new FileNotFoundException(fromPath);
            if (_files.ContainsKey(toPath) && !overwrite)
                throw new IOException($"Destination exists: {toPath}");
            _files[toPath] = f;
            _files.Remove(fromPath);
        }
    }

    public void SetLastModifiedUtc(string absolutePath, DateTimeOffset lastModifiedUtc)
    {
        lock (_lock)
        {
            if (!_files.TryGetValue(absolutePath, out var f))
                throw new FileNotFoundException(absolutePath);
            f.Mtime = lastModifiedUtc;
        }
    }

    public void Delete(string absolutePath)
    {
        lock (_lock) _files.Remove(absolutePath);
    }

    public void EnsureDirectoryFor(string filePath)
    {
        var dir = System.IO.Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            lock (_lock) _directories.Add(dir);
        }
    }

    public void EnsureDirectory(string directoryPath)
    {
        if (!string.IsNullOrEmpty(directoryPath))
        {
            lock (_lock) _directories.Add(directoryPath);
        }
    }

    // Per-volume free-space override for preflight tests. The "volume" here is the path root
    // (e.g., "C:\"). Keys are matched by Path.GetPathRoot of the queried path.
    public Dictionary<string, long?> AvailableFreeSpaceByRoot { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public long? GetAvailableFreeSpace(string anyPathOnVolume)
    {
        if (AvailableFreeSpaceByRoot.Count == 0) return long.MaxValue;
        var root = System.IO.Path.GetPathRoot(anyPathOnVolume);
        if (!string.IsNullOrEmpty(root) && AvailableFreeSpaceByRoot.TryGetValue(root, out var v))
            return v;
        return long.MaxValue;
    }

    public IEnumerable<string> EnumerateFiles(string directory, string searchPattern)
    {
        var prefix = directory.TrimEnd(System.IO.Path.DirectorySeparatorChar,
            System.IO.Path.AltDirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
        var rx = "^" + System.Text.RegularExpressions.Regex.Escape(searchPattern)
            .Replace("\\*", ".*").Replace("\\?", ".") + "$";
        var re = new System.Text.RegularExpressions.Regex(rx,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        List<string> snapshot;
        lock (_lock)
        {
            snapshot = [.. _files.Keys];
        }
        return snapshot
            .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Where(k =>
            {
                var rest = k[prefix.Length..];
                return !rest.Contains(System.IO.Path.DirectorySeparatorChar)
                    && !rest.Contains(System.IO.Path.AltDirectorySeparatorChar)
                    && re.IsMatch(System.IO.Path.GetFileName(k));
            });
    }

    // Test helpers
    public bool HasFile(string path) { lock (_lock) return _files.ContainsKey(path); }
    public byte[] GetContent(string path) { lock (_lock) return _files[path].Content; }
    public IReadOnlyList<string> AllPaths { get { lock (_lock) return [.. _files.Keys]; } }

    public void MutateFile(string path, byte[] newContent, DateTimeOffset? newMtime = null)
    {
        lock (_lock)
        {
            if (!_files.TryGetValue(path, out var f)) throw new FileNotFoundException(path);
            f.Content = newContent;
            if (newMtime.HasValue) f.Mtime = newMtime.Value;
        }
    }
}
