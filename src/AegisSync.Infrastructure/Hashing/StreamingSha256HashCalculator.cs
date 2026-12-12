using System.Security.Cryptography;

namespace AegisSync.Infrastructure;

// Hashes file content incrementally and checks for metadata drift before returning proof.
public sealed class StreamingSha256HashCalculator(WindowsEndpointPathPolicy? restrictedPaths = null) : IHashCalculator
{
    private const int BufferSize = 1024 * 1024; // 1 MiB

    public string AlgorithmName => "SHA-256";

    public async Task<HashOutcome> ComputeAsync(
        string absolutePath,
        CancellationToken cancellationToken = default,
        IProgress<HashProgress>? progress = null)
    {
        using var pins = restrictedPaths?.Pin(absolutePath, holdLeaf: true);
        var beforeInfo = new FileInfo(absolutePath);
        var beforeSize = beforeInfo.Length;
        var beforeMtime = beforeInfo.LastWriteTimeUtc;
        long totalRead = 0;

        using var incremental = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        await using (var stream = restrictedPaths?.OpenPayload(absolutePath, write: false, BufferSize) ?? new FileStream(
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
        if (afterInfo.Length != beforeSize || afterInfo.LastWriteTimeUtc != beforeMtime)
        {
            return new HashOutcome(AlgorithmName, Hash: null, FileStatus.Unstable);
        }

        var digest = Convert.ToHexString(incremental.GetHashAndReset()).ToLowerInvariant();
        return new HashOutcome(AlgorithmName, digest, FileStatus.Ok);
    }
}
