namespace AegisSync.Application.Tests;

public sealed class RunPreparationDirectorTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 4, 16, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task PrepareAsync_SubmitsOneRunRequestPerEndpointAndBuildsPlansInFolderPairOrder()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now);
        var importer = new DeterministicManifestImporter();
        var planWriter = new RecordingPlanWriter();
        var service = CreateDirector(worker, importer, planWriter);

        var result = await service.PrepareAsync(
            Request(),
            Workspace());

        Assert.Equal(3, worker.Requests.Count);
        var left = Assert.Single(worker.Requests, r => r.Side == EndpointSide.Left && r.Roots.Count == 2);
        var right = Assert.Single(worker.Requests, r => r.Side == EndpointSide.Right);
        var checksumLeftHash = Assert.Single(worker.Requests, r => r.Side == EndpointSide.Left && r.Roots.Count == 1);
        Assert.Equal("firebird", left.EndpointId.Value);
        Assert.Equal("aegis", right.EndpointId.Value);
        Assert.False(left.Hash);
        Assert.False(right.Hash);
        Assert.False(checksumLeftHash.Hash);
        Assert.Equal([@"D:\Photos", @"D:\Docs"], left.Roots.Select(r => r.RootPath).ToArray());
        Assert.Equal([@"H:\Photos", @"H:\Docs"], right.Roots.Select(r => r.RootPath).ToArray());
        Assert.Equal(["photos.txt"], Assert.Single(checksumLeftHash.Roots).HashRelativePaths);
        Assert.Equal(
            worker.Requests.Count,
            worker.Requests.Select(request => request.OperationId.Value).Distinct(StringComparer.Ordinal).Count());

        Assert.Equal(2, result.Plans.Count);
        Assert.Equal([@"D:\Photos", @"D:\Docs"], result.Plans.Select(p => p.LeftRoot).ToArray());
        Assert.Equal([@"H:\Photos", @"H:\Docs"], result.Plans.Select(p => p.RightRoot).ToArray());
        Assert.Equal(["Checksum", "Fast"], result.Plans.Select(p => p.CompareMode).ToArray());
        Assert.Equal(2, planWriter.Writes.Count);
        Assert.Equal("Succeeded", result.Snapshot.Status);
        Assert.Equal(2, result.Snapshot.Endpoints.Count);
    }

    [Fact]
    public async Task PrepareAsync_FastCompareScansMetadataOnly()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now);
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());

        await service.PrepareAsync(
            Request(compareMode: "Fast"),
            Workspace());

        Assert.Equal(2, worker.Requests.Count);
        Assert.All(worker.Requests, request =>
        {
            Assert.False(request.Hash);
            Assert.All(request.Roots, root => Assert.Null(root.HashRelativePaths));
        });
    }

    [Fact]
    public async Task PrepareAsync_FastCompareReportsMetadataScanWithoutHashingContent()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now);
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());

        var result = await service.PrepareAsync(
            Request(singlePairId: "docs", compareMode: "Fast"),
            Workspace());

        Assert.Equal(1, result.Snapshot.MetadataFilesScanned);
        Assert.Equal(10, result.Snapshot.MetadataBytesScanned);
        Assert.Equal(1, result.Snapshot.MetadataFilesExpected);
        Assert.Equal(10, result.Snapshot.MetadataBytesExpected);
        Assert.Equal(0, result.Snapshot.ContentFilesHashed);
        Assert.Equal(0, result.Snapshot.ContentBytesHashed);
        Assert.Null(result.Snapshot.ContentBytesExpected);

        var left = Assert.Single(result.Snapshot.Endpoints, endpoint => endpoint.EndpointId == "firebird");
        Assert.Equal(1, left.MetadataFilesScanned);
        Assert.Equal(10, left.MetadataBytesScanned);
        Assert.Equal(0, left.ContentFilesHashed);
        Assert.Equal(0, left.ContentBytesHashed);
    }

    [Fact]
    public async Task PrepareAsync_MixedFastAndChecksumProgressSeparatesMetadataAndHashMetrics()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now);
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());

        var result = await service.PrepareAsync(
            Request(),
            Workspace());

        Assert.Equal(2, result.Snapshot.MetadataFilesScanned);
        Assert.Equal(20, result.Snapshot.MetadataBytesScanned);
        Assert.Equal(1, result.Snapshot.ContentFilesHashed);
        Assert.Equal(10, result.Snapshot.ContentBytesHashed);
        Assert.Equal(10, result.Snapshot.ContentBytesExpected);
        Assert.Equal(1, result.Snapshot.FilesHashed);
        Assert.Equal(10, result.Snapshot.BytesHashed);
    }

    [Fact]
    public async Task PrepareAsync_ChecksumCompareHashesBothSidesWhenMetadataMatches()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now);
        worker.SetEntries("photos", EndpointSide.Left, Entry("same.txt", 10, Now, "left-hash"));
        worker.SetEntries("photos", EndpointSide.Right, Entry("same.txt", 10, Now, "right-hash"));
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());

        await service.PrepareAsync(
            Request(singlePairId: "photos", compareMode: "Checksum"),
            Workspace());

        var hashRequests = worker.Requests.Skip(2).ToArray();
        Assert.Equal(2, hashRequests.Length);
        Assert.Contains(hashRequests, request =>
            request.Side == EndpointSide.Left &&
            Assert.Single(request.Roots).HashRelativePaths!.SequenceEqual(["same.txt"]));
        Assert.Contains(hashRequests, request =>
            request.Side == EndpointSide.Right &&
            Assert.Single(request.Roots).HashRelativePaths!.SequenceEqual(["same.txt"]));
    }

    [Fact]
    public async Task PrepareAsync_ChecksumCompareHashesOnlyLeftSenderWhenMetadataDiffers()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now);
        worker.SetEntries("photos", EndpointSide.Left, Entry("changed.txt", 10, Now.AddMinutes(1), "left-hash"));
        worker.SetEntries("photos", EndpointSide.Right, Entry("changed.txt", 20, Now, "right-hash"));
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());

        await service.PrepareAsync(
            Request(singlePairId: "photos", compareMode: "Checksum"),
            Workspace());

        var hashRequests = worker.Requests.Skip(2).ToArray();
        var hashRequest = Assert.Single(hashRequests);
        Assert.Equal(EndpointSide.Left, hashRequest.Side);
        Assert.Equal(["changed.txt"], Assert.Single(hashRequest.Roots).HashRelativePaths);
    }

    [Fact]
    public async Task PrepareAsync_SlowEndpointIsReportedRunningNotUnavailable()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now)
        {
            BlockRightEndpoint = true
        };
        var service = CreateDirector(worker, new DeterministicManifestImporter(), new RecordingPlanWriter());
        var snapshots = new List<RunPreparationSnapshotDto>();
        using var cts = new CancellationTokenSource();

        var running = service.PrepareAsync(
            Request(),
            Workspace(),
            cts.Token,
            new CaptureProgress<RunPreparationSnapshotDto>(snapshots.Add));

        await worker.RightEndpointRunning.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var rightSnapshot = snapshots
            .SelectMany(snapshot => snapshot.Endpoints)
            .Last(endpoint => endpoint.EndpointId == "aegis");
        Assert.Equal("Running", rightSnapshot.Status);
        Assert.Null(rightSnapshot.FailureKind);

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact]
    public async Task PrepareAsync_ExplicitEndpointFailureFailsClosed()
    {
        var worker = new RecordingEndpointRunPreparationWorker(Now)
        {
            Failure = request => request.Side == EndpointSide.Left
                ? new EndpointFailureClassification(
                    EndpointFailureKind.EndpointReturnedError,
                    "hash worker failed")
                : null
        };
        var planWriter = new RecordingPlanWriter();
        var service = CreateDirector(worker, new DeterministicManifestImporter(), planWriter);

        var ex = await Assert.ThrowsAsync<RunPreparationException>(() =>
            service.PrepareAsync(Request(), Workspace()));

        Assert.Equal(EndpointFailureKind.EndpointReturnedError, ex.Failure.Kind);
        Assert.Contains("hash worker failed", ex.Message);
        Assert.Empty(planWriter.Writes);
    }

    [Fact]
    public async Task PrepareAsync_InvalidEndpointManifestFailsClosedBeforePlanning()
    {
        var planWriter = new RecordingPlanWriter();
        var importer = new DeterministicManifestImporter
        {
            InvalidFolderPairId = "docs"
        };
        var service = CreateDirector(
            new RecordingEndpointRunPreparationWorker(Now),
            importer,
            planWriter);

        var ex = await Assert.ThrowsAsync<RunPreparationException>(() =>
            service.PrepareAsync(Request(), Workspace()));

        Assert.Equal(EndpointFailureKind.InvalidOrUntrustedResponse, ex.Failure.Kind);
        Assert.Empty(planWriter.Writes);
    }

    private static RunPreparationDirector CreateDirector(
        IEndpointRunPreparationWorker worker,
        IEndpointManifestImporter importer,
        ISyncPlanWriter planWriter)
    {
        var fs = new FakeFileSystem();
        foreach (var path in new[]
        {
            @"D:\Photos",
            @"D:\Docs",
            @"H:\Photos",
            @"H:\Docs",
            @"C:\Jobs",
            @"C:\Scratch",
            @"C:\FirebirdEndpointJobs",
            @"C:\AegisEndpointJobs"
        })
            fs.AddDirectory(path);

        var manifestReader = worker is RecordingEndpointRunPreparationWorker recordingWorker
            ? (IManifestReader)new WorkerManifestReader(recordingWorker)
            : new GeneratedManifestReader();
        var clock = new FakeClock(Now);
        var wizardEngine = new WizardEngineService(
            manifestReader,
            planWriter,
            new StubProfileRepository(),
            new StubPlanReader(),
            new PreflightService(fs),
            fs,
            clock);

        return new RunPreparationDirector(
            worker,
            importer,
            manifestReader,
            wizardEngine,
            new PreflightService(fs),
            fs,
            clock);
    }

    private static RunPreparationRequestDto Request(
        string? singlePairId = null,
        string? compareMode = null) => new(
        JobName: "Backup",
        FolderPairs: BuildFolderPairRequests(singlePairId, compareMode),
        JobDefinitionName: "backup");

    private static IReadOnlyList<RunPreparationFolderPairDto> BuildFolderPairRequests(
        string? singlePairId,
        string? compareMode)
    {
        var photos = new RunPreparationFolderPairDto(
            "photos",
            "Photos",
            IsEnabled: true,
            @"D:\Photos",
            @"H:\Photos",
            LeftEndpointId: null,
            RightEndpointId: null,
            "OneWayLeftToRight",
            compareMode ?? "Checksum");
        var docs = new RunPreparationFolderPairDto(
            "docs",
            "Docs",
            IsEnabled: true,
            @"D:\Docs",
            @"H:\Docs",
            LeftEndpointId: null,
            RightEndpointId: null,
            "OneWayLeftToRight",
            compareMode ?? "Fast");

        return singlePairId switch
        {
            "photos" => [photos],
            "docs" => [docs],
            _ => [photos, docs]
        };
    }

    private static WizardWorkspaceOptions Workspace() =>
        new(
            @"C:\Jobs",
            @"C:\Scratch",
            EndpointJobRootMap.FromDictionary(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["firebird"] = @"C:\FirebirdEndpointJobs",
                ["aegis"] = @"C:\AegisEndpointJobs"
            }));

    private sealed class RecordingEndpointRunPreparationWorker(DateTimeOffset now) : IEndpointRunPreparationWorker
    {
        private readonly Dictionary<(string FolderPairId, EndpointSide Side), IReadOnlyList<ManifestFileEntry>> _entries =
            new();

        public List<EndpointRunPreparationRequest> Requests { get; } = [];
        public Dictionary<string, ManifestDocument> ManifestsByPath { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Func<EndpointRunPreparationRequest, EndpointFailureClassification?>? Failure { get; set; }
        public bool BlockRightEndpoint { get; set; }
        public TaskCompletionSource RightEndpointRunning { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void SetEntries(
            string folderPairId,
            EndpointSide side,
            params ManifestFileEntry[] entries) =>
            _entries[(folderPairId, side)] = entries;

        public async Task<EndpointPreparationResult> PrepareAsync(
            EndpointRunPreparationRequest request,
            IProgress<EndpointPreparationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            progress?.Report(new EndpointPreparationProgress(
                request.OperationId,
                request.EndpointId,
                request.Side,
                EndpointOperationStatus.Running,
                request.Roots.Count,
                0,
                0,
                now,
                now));

            if (request.Side == EndpointSide.Right && BlockRightEndpoint)
            {
                RightEndpointRunning.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            if (Failure?.Invoke(request) is { } failure)
            {
                return new EndpointPreparationResult(
                    request.OperationId,
                    request.EndpointId,
                    request.Side,
                    EndpointOperationStatus.Failed,
                    [],
                    failure);
            }

            var manifests = request.Roots.Select(root =>
            {
                var manifest = BuildManifest(request, root);
                ManifestsByPath[root.ManifestPath] = manifest;
                return new EndpointManifestResult(
                    request.OperationId,
                    request.EndpointId,
                    request.Side,
                    root.FolderPairId,
                    root.RootPath,
                    root.ManifestPath,
                    FileCount: manifest.Entries.Count,
                    ErrorCount: 0,
                    TotalBytes: manifest.Entries.Sum(e => e.SizeBytes),
                    CompletedAt: now);
            }).ToArray();

            progress?.Report(new EndpointPreparationProgress(
                request.OperationId,
                request.EndpointId,
                request.Side,
                EndpointOperationStatus.Succeeded,
                manifests.Length,
                manifests.Length,
                manifests.Sum(m => m.TotalBytes),
                now,
                now));

            return new EndpointPreparationResult(
                request.OperationId,
                request.EndpointId,
                request.Side,
                EndpointOperationStatus.Succeeded,
                manifests);
        }

        private ManifestDocument BuildManifest(
            EndpointRunPreparationRequest request,
            EndpointPreparationRoot root)
        {
            var entries = _entries.TryGetValue((root.FolderPairId, request.Side), out var configured)
                ? configured
                : DefaultEntries(root.FolderPairId, request.Side);
            var hashPaths = root.HashRelativePaths is null
                ? null
                : new HashSet<string>(root.HashRelativePaths, StringComparer.OrdinalIgnoreCase);

            var written = entries
                .Select(entry =>
                {
                    var shouldHash = request.Hash || hashPaths?.Contains(entry.RelativePath.Value) == true;
                    return shouldHash
                        ? entry
                        : entry with { Checksum = null, ChecksumAlgorithm = null };
                })
                .ToArray();

            return new ManifestDocument(
                new ManifestHeader
                {
                    RunId = request.OperationId.Value,
                    FolderPairId = root.FolderPairId,
                    RootPath = root.RootPath,
                    ScannedAt = now
                },
                written,
                [],
                new ManifestFooter
                {
                    TotalFiles = written.Length,
                    TotalErrors = 0,
                    CompletedAt = now
                });
        }

        private static IReadOnlyList<ManifestFileEntry> DefaultEntries(
            string folderPairId,
            EndpointSide side) =>
            side == EndpointSide.Left
                ? [Entry(folderPairId + ".txt", 10, Now, "abc")]
                : [];
    }

    private static ManifestFileEntry Entry(
        string relativePath,
        long sizeBytes,
        DateTimeOffset lastModifiedUtc,
        string checksum) =>
        new()
        {
            RelativePath = RelativeFilePath.Parse(relativePath),
            SizeBytes = sizeBytes,
            LastModifiedUtc = lastModifiedUtc,
            Checksum = checksum,
            ChecksumAlgorithm = "SHA-256"
        };

    private sealed class DeterministicManifestImporter : IEndpointManifestImporter
    {
        public string? InvalidFolderPairId { get; set; }

        public Task<EndpointManifestImportResult> ImportManifestAsync(
            EndpointManifestResult manifest,
            CancellationToken cancellationToken = default)
        {
            if (string.Equals(manifest.FolderPairId, InvalidFolderPairId, StringComparison.Ordinal))
                throw new InvalidDataException("bad manifest");

            return Task.FromResult(new EndpointManifestImportResult(
                manifest.OperationId,
                manifest.EndpointId,
                manifest.Side,
                manifest.FolderPairId,
                manifest.ManifestPath,
                manifest.ManifestPath,
                manifest.FileCount,
                manifest.ErrorCount,
                manifest.TotalBytes));
        }
    }

    private sealed class WorkerManifestReader(RecordingEndpointRunPreparationWorker worker) : IManifestReader
    {
        public Task<ManifestDocument> ReadAsync(
            string sourcePath,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(worker.ManifestsByPath[sourcePath]);
    }

    private sealed class GeneratedManifestReader : IManifestReader
    {
        public Task<ManifestDocument> ReadAsync(
            string sourcePath,
            CancellationToken cancellationToken = default)
        {
            var file = Path.GetFileName(sourcePath);
            var parts = file.Split('-', 2);
            var pairId = parts[0];
            var side = parts[1].StartsWith("Left", StringComparison.Ordinal) ? EndpointSide.Left : EndpointSide.Right;
            var root = (pairId, side) switch
            {
                ("photos", EndpointSide.Left) => @"D:\Photos",
                ("photos", EndpointSide.Right) => @"H:\Photos",
                ("docs", EndpointSide.Left) => @"D:\Docs",
                ("docs", EndpointSide.Right) => @"H:\Docs",
                _ => throw new InvalidDataException(sourcePath)
            };
            var entries = side == EndpointSide.Left
                ? new[]
                {
                    new ManifestFileEntry
                    {
                        RelativePath = RelativeFilePath.Parse(pairId + ".txt"),
                        SizeBytes = 10,
                        LastModifiedUtc = Now,
                        Checksum = "abc",
                        ChecksumAlgorithm = "SHA-256"
                    }
                }
                : [];

            return Task.FromResult(new ManifestDocument(
                new ManifestHeader
                {
                    RunId = Guid.NewGuid().ToString("N"),
                    FolderPairId = pairId,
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
                }));
        }
    }

    private sealed class RecordingPlanWriter : ISyncPlanWriter
    {
        public List<(SyncPlan Plan, string OutputPath)> Writes { get; } = [];

        public Task WriteAsync(
            SyncPlan plan,
            string outputPath,
            CancellationToken cancellationToken = default)
        {
            Writes.Add((plan, outputPath));
            return Task.CompletedTask;
        }
    }

    private sealed class StubPlanReader : ISyncPlanReader
    {
        public Task<SyncPlan> ReadAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class StubProfileRepository : IProfileRepository
    {
        public Task<SyncProfile> ReadAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task WriteAsync(
            SyncProfile profile,
            string outputPath,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class CaptureProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
