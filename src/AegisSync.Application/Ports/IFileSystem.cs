namespace AegisSync.Application;

// Abstraction over the host filesystem for the executor and preflight.
// Application owns the contract; Infrastructure provides the real implementation;
// tests provide deterministic fakes.
public interface IFileSystem
{
    bool FileExists(string absolutePath);
    bool DirectoryExists(string absolutePath);
    FileMetadataSnapshot? TryGetMetadata(string absolutePath);
    FileObjectIdentity? TryGetFileIdentity(string absolutePath) => null;
    void MoveOnSameVolume(string fromPath, string toPath, bool overwrite, FileObjectIdentity? expectedIdentity = null) =>
        throw new NotSupportedException("Same-volume rename is not supported by this filesystem.");
    // Keep the object actually displaced by an overwrite until the caller can verify its identity.
    void ReplaceWithBackup(string stage, string destination, string backup,
        VerifiedFile expectedStage, VerifiedFile expectedDestination) =>
        throw new NotSupportedException("Verified replacement is not supported by this filesystem.");
    bool TryDeleteVerifiedFile(string path, FileObjectIdentity expected) => false;
    void EnsureEndpointPayloadDirectory(string filePath) => EnsureDirectoryFor(filePath);
    // Keep verified parents stable across diagnostic staging, rename and timestamp updates.
    IDisposable? PinPayloadWritePath(string filePath) => null;
    void PreserveFailedEndpointPayload(string fromPath, string toPath) => Move(fromPath, toPath, overwrite: true);
    bool TrySetLastModifiedUtc(
        string absolutePath, FileObjectIdentity identity, DateTimeOffset lastModifiedUtc) => false;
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

    FileSystemStorageLocation ResolveStorageLocation(string path) => FileSystemStorageLocation.FromPath(path);
    IEnumerable<string> EnumerateFiles(string directory, string searchPattern);
}

// Separates the capacity identity, staging base, and path used to compare reservations.
public sealed record FileSystemStorageLocation(string VolumeKey, string VolumeRoot, string CanonicalPath)
{
    public static FileSystemStorageLocation FromPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? full;
        return new(root, root, full);
    }
}

// Captures a size and modification time for change detection.
public sealed record FileMetadataSnapshot(long SizeBytes, DateTimeOffset LastModifiedUtc);

// Signals that interrupted storage access may recover without charging an item failure attempt.
public sealed class FileStorageUnavailableException(IOException innerException)
    : IOException(innerException.Message, innerException);

// Identifies an underlying file object independently of its current path.
public sealed record FileObjectIdentity(ulong Volume, ulong IdLow, ulong IdHigh)
{
    public string DirectoryKey() => $"{IdLow:X16}{IdHigh:X16}";
}

// Ties the metadata accepted by the application to a specific file object at the mutation boundary.
public sealed record VerifiedFile(FileObjectIdentity Identity, FileMetadataSnapshot Metadata);

// Reports staged bytes observed during a streaming copy.
public sealed record CopyProgress(long BytesCopied, long? TotalBytes);

// Returns bytes copied and any source checksum or instability observed during staging.
public sealed record CopyOutcome(
    long SizeBytes,
    string? Hash,
    string AlgorithmName,
    FileStatus Status);
