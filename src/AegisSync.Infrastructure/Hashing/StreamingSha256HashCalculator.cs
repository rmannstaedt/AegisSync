using System.Security.Cryptography;

namespace AegisSync.Infrastructure;

// Hashes file content incrementally and checks for metadata drift before returning proof.
public sealed class StreamingSha256HashCalculator(WindowsEndpointPathPolicy? restrictedPaths = null) : IHashCalculator, IFileLockInspector
{
    bool IFileLockInspector.IsFileLocked(Exception error) => FileContention.IsLock(error);
    string? IFileLockInspector.DescribeFileUsers(string path) => WindowsFileUsers.Describe(path);

    private const int BufferSize = 1024 * 1024; // 1 MiB

    public string AlgorithmName => "SHA-256";

    public Task<HashOutcome> ComputeAsync(
        string absolutePath,
        CancellationToken cancellationToken = default,
        IProgress<HashProgress>? progress = null) =>
        ComputeCoreAsync(absolutePath, restrictedPaths, cancellationToken, progress);

    public Task<HashOutcome> ComputeVerifiedPathAsync(
        string absolutePath, CancellationToken cancellationToken, IProgress<HashProgress>? progress = null) =>
        ComputeCoreAsync(absolutePath,
            restrictedPaths ?? (OperatingSystem.IsWindows() ? new WindowsEndpointPathPolicy([Path.GetPathRoot(absolutePath)!]) : null),
            cancellationToken, progress);

    private async Task<HashOutcome> ComputeCoreAsync(
        string absolutePath, WindowsEndpointPathPolicy? pathPolicy, CancellationToken cancellationToken,
        IProgress<HashProgress>? progress)
    {
        try { return await ReadHashAsync(absolutePath, pathPolicy, cancellationToken, progress); }
        catch (IOException ex) when (SystemFileSystem.IsStorageUnavailable(ex, absolutePath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new FileStorageUnavailableException(ex);
        }
    }

    private async Task<HashOutcome> ReadHashAsync(
        string absolutePath, WindowsEndpointPathPolicy? pathPolicy, CancellationToken cancellationToken,
        IProgress<HashProgress>? progress)
    {
        using var pins = pathPolicy?.Pin(absolutePath, holdLeaf: true);
        var beforeInfo = new FileInfo(absolutePath);
        var beforeSize = beforeInfo.Length;
        var beforeMtime = beforeInfo.LastWriteTimeUtc;
        long totalRead = 0;

        using var incremental = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        await using (var stream = pathPolicy?.OpenPayload(absolutePath, write: false, BufferSize) ?? new FileStream(
            absolutePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            BufferSize,
            useAsync: true))
        {
            var buffer = new byte[BufferSize];
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
            {
                incremental.AppendData(buffer, 0, read);
                totalRead += read;
                progress?.Report(new HashProgress(totalRead, beforeSize));
            }
        }

        var afterInfo = new FileInfo(absolutePath);
        if (totalRead != beforeSize || afterInfo.Length != beforeSize || afterInfo.LastWriteTimeUtc != beforeMtime)
        {
            return new HashOutcome(AlgorithmName, Hash: null, FileStatus.Unstable);
        }

        var digest = Convert.ToHexString(incremental.GetHashAndReset()).ToLowerInvariant();
        return new HashOutcome(AlgorithmName, digest, FileStatus.Ok, new(beforeSize, beforeMtime));
    }
}
