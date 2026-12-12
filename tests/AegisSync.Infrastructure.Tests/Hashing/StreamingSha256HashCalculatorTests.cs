using System.Security.Cryptography;

namespace AegisSync.Infrastructure.Tests;

// Checks the digest and stability result against real fixture files.
public sealed class StreamingSha256HashCalculatorTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly StreamingSha256HashCalculator _hasher = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void AlgorithmName_IsSha256()
    {
        Assert.Equal("SHA-256", _hasher.AlgorithmName);
    }

    [Fact]
    public async Task ComputeAsync_KnownBytes_ReturnsKnownHexDigest()
    {
        var path = _dir.CreateFile("hello.txt", "hello");

        var outcome = await _hasher.ComputeAsync(path);

        Assert.Equal(FileStatus.Ok, outcome.Status);
        Assert.Equal("SHA-256", outcome.AlgorithmName);
        Assert.Equal(
            "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824",
            outcome.Hash);
    }

    [Fact]
    public async Task ComputeAsync_EmptyFile_ReturnsEmptySha256()
    {
        var path = _dir.CreateFile("empty.bin");

        var outcome = await _hasher.ComputeAsync(path);

        Assert.Equal(FileStatus.Ok, outcome.Status);
        Assert.Equal(
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
            outcome.Hash);
    }

    [Fact]
    public async Task ComputeAsync_LargeFile_MatchesSystemSha256()
    {
        var bytes = new byte[1024 * 1024 * 3 + 17]; // > one 1 MiB buffer, plus an unaligned tail
        new Random(42).NextBytes(bytes);
        var path = _dir.CreateFile("big.bin", bytes);

        var outcome = await _hasher.ComputeAsync(path);

        var expected = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        Assert.Equal(FileStatus.Ok, outcome.Status);
        Assert.Equal(expected, outcome.Hash);
    }

    [Fact]
    public async Task ComputeAsync_LargeFile_ReportsProgressSamples()
    {
        var bytes = new byte[1024 * 1024 * 3 + 17];
        new Random(43).NextBytes(bytes);
        var path = _dir.CreateFile("progress.bin", bytes);
        var samples = new List<HashProgress>();

        var outcome = await _hasher.ComputeAsync(
            path,
            progress: new Progress<HashProgress>(samples.Add));

        Assert.Equal(FileStatus.Ok, outcome.Status);
        Assert.True(samples.Count > 1);
        Assert.Equal(bytes.Length, samples[^1].BytesHashed);
        Assert.Equal(bytes.Length, samples[^1].TotalBytes);
    }

    [Fact]
    public async Task ComputeAsync_DeterministicAcrossRuns()
    {
        var path = _dir.CreateFile("same.txt", "same content");

        var a = await _hasher.ComputeAsync(path);
        var b = await _hasher.ComputeAsync(path);

        Assert.Equal(a.Hash, b.Hash);
    }

    [Fact]
    public async Task ComputeAsync_MtimeChangedDuringRead_ReturnsUnstable()
    {
        // Large file so the streaming read takes long enough for a parallel mtime
        // bump to land between the calculator's before/after snapshots.
        var bytes = new byte[1024 * 1024 * 16];
        new Random(7).NextBytes(bytes);
        var path = _dir.CreateFile("drift-mtime.bin", bytes);

        var stableMtime = DateTime.UtcNow.AddDays(-1);
        File.SetLastWriteTimeUtc(path, stableMtime);

        var task = _hasher.ComputeAsync(path);
        // Bump mtime while the read is in flight. The calculator opens with
        // FileShare.ReadWrite | FileShare.Delete so this set succeeds.
        File.SetLastWriteTimeUtc(path, stableMtime.AddHours(1));

        var outcome = await task;

        Assert.Equal(FileStatus.Unstable, outcome.Status);
        Assert.Null(outcome.Hash);
    }

    [Fact]
    public async Task ComputeAsync_CancellationRequested_Throws()
    {
        var bytes = new byte[1024 * 1024 * 4]; // 4 MiB so the cancellation has time to land
        var path = _dir.CreateFile("cancellable.bin", bytes);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _hasher.ComputeAsync(path, cts.Token));
    }
}
