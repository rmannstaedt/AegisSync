namespace AegisSync.Application.Tests;

// Verifies endpoint deep verification service behavior against its callers' expectations.
public sealed class EndpointDeepVerificationServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 6, 14, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifyAsync_HashesOnlyEqualSizeCounterpartsThroughEndpointWorkAndComparesImportedManifests(bool storedFlag)
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now);
        var importer = new EchoManifestImporter();
        var reader = new ManifestReaderByPath();
        var service = new EndpointDeepVerificationService(
            worker,
            importer,
            reader,
            new FakeClock(Now));

        reader.Documents["imported/photos-Left.manifest.jsonl"] = Manifest(
            "photos",
            @"D:\Photos",
            ("Same.txt", 4, "same"),
            ("different.txt", 4, "left"),
            ("size-different.txt", 4, null),
            ("left-only.txt", 4, "left-only"));
        reader.Documents["imported/photos-Right.manifest.jsonl"] = Manifest(
            "photos",
            @"H:\Photos",
            ("same.txt", 4, "same"),
            ("different.txt", 4, "right"),
            ("size-different.txt", 8, null),
            ("right-only.txt", 4, "right-only"));

        var report = await service.VerifyAsync(
            Profile(storedFlag),
            Workspace(),
            runId: "verify-run");

        var metadataLeft = Assert.Single(worker.Requests, request => request.Side == EndpointSide.Left && request.Roots.All(root => root.HashRelativePaths is null));
        var metadataRight = Assert.Single(worker.Requests, request => request.Side == EndpointSide.Right && request.Roots.All(root => root.HashRelativePaths is null));
        var hashLeft = Assert.Single(worker.Requests, request => request.Side == EndpointSide.Left && request.Roots.Any(root => root.HashRelativePaths is not null));
        var hashRight = Assert.Single(worker.Requests, request => request.Side == EndpointSide.Right && request.Roots.Any(root => root.HashRelativePaths is not null));
        Assert.False(metadataLeft.Hash);
        Assert.False(metadataRight.Hash);
        Assert.False(hashLeft.Hash);
        Assert.False(hashRight.Hash);
        Assert.Equal(["different.txt", "Same.txt"], Assert.Single(hashLeft.Roots).HashRelativePaths);
        Assert.Equal(["different.txt", "Same.txt"], Assert.Single(hashRight.Roots).HashRelativePaths);
        var left = hashLeft;
        var right = hashRight;
        Assert.Equal("firebird", left.EndpointId.Value);
        Assert.Equal("aegis", right.EndpointId.Value);
        Assert.Equal(EndpointOperationKind.EnumerateAndHash, left.OperationKind);
        Assert.Equal(EndpointOperationKind.EnumerateAndHash, right.OperationKind);
        Assert.Equal([@"D:\Photos"], left.Roots.Select(root => root.RootPath).ToArray());
        Assert.Equal([@"H:\Photos"], right.Roots.Select(root => root.RootPath).ToArray());

        Assert.Equal("verify-run", report.RunId);
        Assert.Equal(1, report.Summary.PairCount);
        Assert.Contains(Assert.Single(report.Pairs).Entries, entry =>
            entry.RelativePath == "different.txt" && entry.Status == DeepVerificationStatus.Mismatched);
        Assert.Equal(1, report.Summary.Matched);
        Assert.Equal(2, report.Summary.Mismatched);
        Assert.Equal(1, report.Summary.OnlyInLeft);
        Assert.Equal(1, report.Summary.OnlyInRight);
        Assert.Equal(4, report.Summary.Problems);
        var matched = Assert.Single(Assert.Single(report.Pairs).Entries,
            entry => entry.Status == DeepVerificationStatus.Matched);
        Assert.Equal("Same.txt", matched.RelativePath);
        Assert.Equal(DeepVerificationSide.Both, matched.Side);
        Assert.Equal("SHA-256", matched.ChecksumAlgorithm);
    }

    [Fact]
    public async Task VerifyAsync_ReportsEndpointCurrentPathFromHashProgress()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now)
        {
            ProgressPath = @"Brugge\photo.jpg"
        };
        var importer = new EchoManifestImporter();
        var reader = new ManifestReaderByPath();
        var service = new EndpointDeepVerificationService(
            worker,
            importer,
            reader,
            new FakeClock(Now));

        reader.Documents["imported/photos-Left.manifest.jsonl"] = Manifest("photos", @"D:\Photos", ("photo.jpg", 4, "same"));
        reader.Documents["imported/photos-Right.manifest.jsonl"] = Manifest("photos", @"H:\Photos", ("photo.jpg", 4, "same"));
        var observed = new List<DeepVerificationProgress>();

        await service.VerifyAsync(
            Profile(),
            Workspace(),
            runId: "verify-run",
            progress: new ProgressSpy<DeepVerificationProgress>(observed.Add));

        Assert.Contains(observed, progress => progress.CurrentPath == @"Brugge\photo.jpg");
    }

    private static SyncProfile Profile(bool storedFlag = true) => new()
    {
        Id = "profile-1",
        Name = "Profile 1",
        FolderPairs =
        [
            new FolderPair
            {
                Id = "photos",
                DisplayName = "Photos",
                LeftPath = @"D:\Photos",
                RightPath = @"H:\Photos",
                IsEnabled = storedFlag,
                SyncMode = SyncMode.OneWayLeftToRight,
                CompareMode = CompareMode.Checksum
            }
        ]
    };

    private static WizardWorkspaceOptions Workspace() =>
        new(
            @"C:\Jobs",
            @"C:\Scratch",
            EndpointJobRootMap.FromDictionary(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["firebird"] = @"C:\FirebirdEndpointJobs",
                ["aegis"] = @"C:\AegisEndpointJobs"
            }));

    private static ManifestDocument Manifest(
        string folderPairId,
        string root,
        params (string RelativePath, long SizeBytes, string? Checksum)[] files)
    {
        var entries = files.Select(file => new ManifestFileEntry
        {
            RelativePath = RelativeFilePath.Parse(file.RelativePath),
            SizeBytes = file.SizeBytes,
            LastModifiedUtc = Now,
            Checksum = file.Checksum,
            ChecksumAlgorithm = file.Checksum is null ? null : "SHA-256",
            Status = FileStatus.Ok
        }).ToArray();

        return new ManifestDocument(
            new ManifestHeader
            {
                RunId = "endpoint-run",
                FolderPairId = folderPairId,
                RootPath = root,
                ScannedAt = Now
            },
            entries,
            [],
            new ManifestFooter
            {
                TotalFiles = entries.Length,
                TotalErrors = 0,
                CompletedAt = Now
            });
    }

    // Records endpoint run preparation worker interactions so the test can assert what was sent.
    private sealed class RecordingEndpointRunPreparationWorker(DateTimeOffset now) : IEndpointRunPreparationWorker
    {
        public List<EndpointRunPreparationRequest> Requests { get; } = [];
        public string? ProgressPath { get; init; }

        public Task<EndpointPreparationResult> PrepareAsync(
            EndpointRunPreparationRequest request,
            IProgress<EndpointPreparationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (!string.IsNullOrWhiteSpace(ProgressPath))
            {
                progress?.Report(new EndpointPreparationProgress(
                    request.OperationId,
                    request.EndpointId,
                    request.Side,
                    EndpointOperationStatus.Running,
                    FilesDiscovered: 1,
                    FilesHashed: 0,
                    BytesHashed: 2,
                    StartedAt: now,
                    UpdatedAt: now,
                    CurrentPath: ProgressPath,
                    BytesDiscovered: 4));
            }

            var manifests = request.Roots.Select(root => new EndpointManifestResult(
                request.OperationId,
                request.EndpointId,
                request.Side,
                root.FolderPairId,
                root.RootPath,
                $"{root.FolderPairId}-{request.Side}.endpoint.manifest.jsonl",
                FileCount: 1,
                ErrorCount: 0,
                TotalBytes: 4,
                CompletedAt: now)).ToArray();

            return Task.FromResult(new EndpointPreparationResult(
                request.OperationId,
                request.EndpointId,
                request.Side,
                EndpointOperationStatus.Succeeded,
                manifests));
        }
    }

    // Supplies echo manifest importer state for endpoint deep verification service.
    private sealed class EchoManifestImporter : IEndpointManifestImporter
    {
        public Task<EndpointManifestImportResult> ImportManifestAsync(
            EndpointManifestResult manifest,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new EndpointManifestImportResult(
                manifest.OperationId,
                manifest.EndpointId,
                manifest.Side,
                manifest.FolderPairId,
                manifest.ManifestPath,
                $"imported/{manifest.FolderPairId}-{manifest.Side}.manifest.jsonl",
                manifest.FileCount,
                manifest.ErrorCount,
                manifest.TotalBytes));
    }

    // Supplies manifest reader by path state for endpoint deep verification service.
    private sealed class ManifestReaderByPath : IManifestReader
    {
        public Dictionary<string, ManifestDocument> Documents { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<ManifestDocument> ReadAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(Documents[sourcePath]);
    }

    // Records progress snapshots so the test can assert their values and order.
    private sealed class ProgressSpy<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
