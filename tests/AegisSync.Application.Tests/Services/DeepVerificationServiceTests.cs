using System.Runtime.CompilerServices;

namespace AegisSync.Application.Tests;

// Verifies deep verification service behavior against its callers' expectations.
public sealed class DeepVerificationServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 26, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifyAsync_HashesOnlyEqualSizeCounterpartsAndClassifiesResults(bool storedFlag)
    {
        var reader = new RootedReader(new Dictionary<string, IReadOnlyList<FileSystemEntry>>
        {
            [@"C:\Left"] =
            [
                Entry(@"C:\Left", "matched.txt", 5),
                Entry(@"C:\Left", "different.txt", 5),
                Entry(@"C:\Left", "size-different.txt", 5),
                Entry(@"C:\Left", "left-only.txt", 5)
            ],
            [@"D:\Right"] =
            [
                Entry(@"D:\Right", "Matched.txt", 5),
                Entry(@"D:\Right", "different.txt", 5),
                Entry(@"D:\Right", "size-different.txt", 7),
                Entry(@"D:\Right", "right-only.txt", 5)
            ]
        });
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\Left\matched.txt"] = "same",
            [@"D:\Right\matched.txt"] = "same",
            [@"C:\Left\different.txt"] = "left",
            [@"D:\Right\different.txt"] = "right"
        };
        var hasher = new FakeHashCalculator(path => new HashOutcome("FAKE", hashes[path], FileStatus.Ok));
        var service = new DeepVerificationService(
            reader,
            hasher,
            new FakeClock(Now));

        var report = await service.VerifyAsync(Profile(storedFlag), runId: "verify-run");

        Assert.Equal("verify-run", report.RunId);
        Assert.Equal(Now, report.GeneratedAt);
        Assert.Equal(1, report.Summary.PairCount);
        Assert.Equal(1, report.Summary.Matched);
        Assert.Equal(2, report.Summary.Mismatched);
        Assert.Equal(1, report.Summary.OnlyInLeft);
        Assert.Equal(1, report.Summary.OnlyInRight);
        Assert.Equal(4, report.Summary.Problems);
        Assert.Equal(
            [
                @"C:\Left\matched.txt",
                @"C:\Left\different.txt",
                @"D:\Right\Matched.txt",
                @"D:\Right\different.txt"
            ],
            hasher.RequestedPaths);

        var pair = Assert.Single(report.Pairs);
        var matched = Assert.Single(pair.Entries, entry => entry.Status == DeepVerificationStatus.Matched);
        Assert.Equal("matched.txt", matched.RelativePath);
        Assert.Equal(DeepVerificationSide.Both, matched.Side);
        Assert.Equal("FAKE", matched.ChecksumAlgorithm);
        Assert.Contains(pair.Entries, e => e.RelativePath == "different.txt" && e.Status == DeepVerificationStatus.Mismatched);
        Assert.Contains(pair.Entries, e => e.RelativePath == "size-different.txt" && e.Status == DeepVerificationStatus.Mismatched);
        Assert.Contains(pair.Entries, e => e.RelativePath == "left-only.txt" && e.Status == DeepVerificationStatus.OnlyInLeft);
        Assert.Contains(pair.Entries, e => e.RelativePath == "right-only.txt" && e.Status == DeepVerificationStatus.OnlyInRight);
    }

    [Fact]
    public async Task VerifyAsync_UnstableHash_IsReportedAsProblem()
    {
        var reader = new RootedReader(new Dictionary<string, IReadOnlyList<FileSystemEntry>>
        {
            [@"C:\Left"] = [Entry(@"C:\Left", "moving.txt", 5)],
            [@"D:\Right"] = [Entry(@"D:\Right", "moving.txt", 5)]
        });
        var service = new DeepVerificationService(
            reader,
            new FakeHashCalculator(path => path.StartsWith(@"D:\", StringComparison.OrdinalIgnoreCase)
                ? new HashOutcome("FAKE", null, FileStatus.Unstable)
                : new HashOutcome("FAKE", "stable", FileStatus.Ok)),
            new FakeClock(Now));

        var report = await service.VerifyAsync(Profile(), runId: "verify-run");

        Assert.Equal(1, report.Summary.Unstable);
        var entry = Assert.Single(report.Pairs.Single().Entries);
        Assert.Equal(DeepVerificationStatus.Unstable, entry.Status);
        Assert.Contains("changed", entry.Message);
    }

    [Fact]
    public async Task VerifyAsync_ReaderAndHasherErrors_AreReportedAndRunContinues()
    {
        var reader = new RootedReader(new Dictionary<string, IReadOnlyList<FileSystemEntry>>
        {
            [@"C:\Left"] =
            [
                Entry(@"C:\Left", "good.txt", 5),
                Entry(@"C:\Left", "bad-hash.txt", 5),
                new FileSystemEntry(RelativeFilePath.Parse("blocked.txt"), "", 0, default, "access denied")
            ],
            [@"D:\Right"] =
            [
                Entry(@"D:\Right", "good.txt", 5),
                Entry(@"D:\Right", "bad-hash.txt", 5)
            ]
        });
        var service = new DeepVerificationService(
            reader,
            new FakeHashCalculator(path =>
            {
                if (path.StartsWith(@"C:\", StringComparison.OrdinalIgnoreCase) &&
                    path.EndsWith("bad-hash.txt", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("hash failed");
                return new HashOutcome("FAKE", "same", FileStatus.Ok);
            }),
            new FakeClock(Now));

        var report = await service.VerifyAsync(Profile(), runId: "verify-run");

        Assert.Equal(2, report.Summary.Errors);
        Assert.Equal(2, report.Summary.Problems);
        Assert.Contains(report.Pairs.Single().Entries,
            e => e.RelativePath == "blocked.txt" && e.Status == DeepVerificationStatus.Error && e.Side == DeepVerificationSide.Left);
        Assert.Contains(report.Pairs.Single().Entries,
            e => e.RelativePath == "bad-hash.txt" && e.Status == DeepVerificationStatus.Error && e.Message == "hash failed");
    }

    private static SyncProfile Profile(bool storedFlag = true) => new()
    {
        Id = "profile-1",
        Name = "Profile 1",
        FolderPairs =
        [
            new FolderPair
            {
                Id = "pair-1",
                DisplayName = "Pair 1",
                LeftPath = @"C:\Left",
                RightPath = @"D:\Right",
                IsEnabled = storedFlag
            }
        ]
    };

    private static FileSystemEntry Entry(string root, string relative, long size) =>
        new(
            RelativeFilePath.Parse(relative),
            Path.Combine(root, relative),
            size,
            Now);

    // Supplies repeatable rooted input without opening production data.
    private sealed class RootedReader(
        IReadOnlyDictionary<string, IReadOnlyList<FileSystemEntry>> entriesByRoot) : IFileSystemReader
    {
        public async IAsyncEnumerable<FileSystemEntry> EnumerateAsync(
            string rootPath,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var entry in entriesByRoot[rootPath])
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return entry;
                await Task.Yield();
            }
        }
    }
}
