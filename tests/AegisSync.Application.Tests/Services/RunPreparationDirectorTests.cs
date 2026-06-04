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

        Assert.Equal(2, worker.Requests.Count);
        var left = Assert.Single(worker.Requests, r => r.Side == EndpointSide.Left);
        var right = Assert.Single(worker.Requests, r => r.Side == EndpointSide.Right);
        Assert.Equal("firebird", left.EndpointId.Value);
        Assert.Equal("aegis", right.EndpointId.Value);
        Assert.Equal([@"D:\Photos", @"D:\Docs"], left.Roots.Select(r => r.RootPath).ToArray());
        Assert.Equal([@"H:\Photos", @"H:\Docs"], right.Roots.Select(r => r.RootPath).ToArray());

        Assert.Equal(2, result.Plans.Count);
        Assert.Equal([@"D:\Photos", @"D:\Docs"], result.Plans.Select(p => p.LeftRoot).ToArray());
        Assert.Equal([@"H:\Photos", @"H:\Docs"], result.Plans.Select(p => p.RightRoot).ToArray());
        Assert.Equal(["Checksum", "Fast"], result.Plans.Select(p => p.CompareMode).ToArray());
        Assert.Equal(2, planWriter.Writes.Count);
        Assert.Equal("Succeeded", result.Snapshot.Status);
        Assert.Equal(2, result.Snapshot.Endpoints.Count);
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

        var manifestReader = new GeneratedManifestReader();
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
            wizardEngine,
            new PreflightService(fs),
            fs,
            clock);
    }

    private static RunPreparationRequestDto Request() => new(
        JobName: "Backup",
        FolderPairs:
        [
            new RunPreparationFolderPairDto(
                "photos",
                "Photos",
                IsEnabled: true,
                @"D:\Photos",
                @"H:\Photos",
                LeftEndpointId: null,
                RightEndpointId: null,
                "OneWayLeftToRight",
                "Checksum"),
            new RunPreparationFolderPairDto(
                "docs",
                "Docs",
                IsEnabled: true,
                @"D:\Docs",
                @"H:\Docs",
                LeftEndpointId: null,
                RightEndpointId: null,
                "OneWayLeftToRight",
                "Fast")
        ],
        JobDefinitionName: "backup");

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
        public List<EndpointRunPreparationRequest> Requests { get; } = [];
        public Func<EndpointRunPreparationRequest, EndpointFailureClassification?>? Failure { get; set; }
        public bool BlockRightEndpoint { get; set; }
        public TaskCompletionSource RightEndpointRunning { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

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
                new EndpointManifestResult(
                    request.OperationId,
                    request.EndpointId,
                    request.Side,
                    root.FolderPairId,
                    root.RootPath,
                    root.ManifestPath,
                    FileCount: 1,
                    ErrorCount: 0,
                    TotalBytes: 10,
                    CompletedAt: now)).ToArray();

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
    }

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
                $"imported/{manifest.FolderPairId}-{manifest.Side}.manifest.jsonl",
                manifest.FileCount,
                manifest.ErrorCount,
                manifest.TotalBytes));
        }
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
