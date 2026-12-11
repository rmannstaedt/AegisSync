namespace AegisSync.Application;

// Abstraction over the host filesystem for the executor and preflight.
// Application owns the contract; Infrastructure provides the real implementation;
// tests provide deterministic fakes.
public interface IFileSystem
{
    bool FileExists(string absolutePath);
    bool DirectoryExists(string absolutePath);
    FileMetadataSnapshot? TryGetMetadata(string absolutePath);
    Task<CopyOutcome> CopyWithHashAsync(
        string sourcePath,
        string destinationStagingPath,
        CancellationToken cancellationToken = default,
        IProgress<CopyProgress>? progress = null);
    Task<CopyOutcome> CopyAsync(
        string sourcePath,
        string destinationStagingPath,
        CancellationToken cancellationToken = default,
        IProgress<CopyProgress>? progress = null);
    void Move(string fromPath, string toPath, bool overwrite);
    void SetLastModifiedUtc(string absolutePath, DateTimeOffset lastModifiedUtc);
    void Delete(string absolutePath);
    void EnsureDirectoryFor(string filePath);
    void EnsureDirectory(string directoryPath);
    long? GetAvailableFreeSpace(string anyPathOnVolume);
    IEnumerable<string> EnumerateFiles(string directory, string searchPattern);
}

public sealed record FileMetadataSnapshot(long SizeBytes, DateTimeOffset LastModifiedUtc);

public sealed record CopyProgress(long BytesCopied, long? TotalBytes);

public sealed record CopyOutcome(
    long SizeBytes,
    string? Hash,
    string AlgorithmName,
    FileStatus Status);
