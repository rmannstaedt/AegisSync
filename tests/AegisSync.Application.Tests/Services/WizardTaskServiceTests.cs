namespace AegisSync.Application.Tests;

// Verifies wizard task service behavior against its callers' expectations.
public sealed class WizardTaskServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 26, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Restart_RecoversPreparationAndWaitsForRegisteredEndpoint(bool cancellationWasAlreadyRequested)
    {
        var store = new InMemoryWizardTaskStore();
        var clock = new FakeClock(Now);
        const string taskId = "interrupted";
        const string name = "prepared-job";
        store.Save(new WizardTaskDto(
            TaskId: taskId, Kind: "RunPreparation", Status: "Running", CreatedAt: Now, StartedAt: Now,
            CompletedAt: null, Progress: new WizardTaskProgressDto("Hashing", 0, 0, 0, null),
            PlanResult: null, PreflightResult: null, ErrorMessage: null, JobDefinitionName: name));
        var beforeRestart = new PreparationControlLedger(store, clock);
        beforeRestart.Register(taskId, ManagedEndpointRoles.Left, EndpointOperationId.Parse("pending-source"), default);
        if (cancellationWasAlreadyRequested)
            beforeRestart.RequestCancellation(taskId);

        var controls = new PreparationControlLedger(store, clock);
        var service = CreateService(new BlockingEndpointRunPreparationWorker(), store, preparationControl: controls);
        service.RecoverInterruptedTasks(default);

        Assert.Equal("Cancelling", service.Get(taskId)?.Status);
        Assert.Contains(taskId, service.ListActiveTaskIds());
        Assert.Equal("Shutting down", service.GetRunPreparationJobStatus(name));

        var pending = Assert.Single(controls.Pending());
        controls.Acknowledge(taskId, Assert.Single(pending.Targets));
        service.FinishPreparationCancellation(taskId);

        Assert.Equal("Cancelled", store.Read(taskId)?.Status);
        Assert.Contains("restart", store.Read(taskId)?.ErrorMessage);
        Assert.Empty(service.ListActiveTaskIds());
        Assert.Null(service.GetRunPreparationJobStatus(name));
    }

    [Fact]
    public void Restart_MissingRegisteredTaskBlocksAnotherJobUntilTheEndpointSettles()
    {
        var store = new InMemoryWizardTaskStore();
        var clock = new FakeClock(Now);
        var controls = new PreparationControlLedger(store, clock);
        controls.Register("lost", ManagedEndpointRoles.Left, EndpointOperationId.Parse("unsettled"), default);
        var restarted = new PreparationControlLedger(store, clock);
        var service = CreateService(new BlockingEndpointRunPreparationWorker(), store, preparationControl: restarted);

        service.RecoverInterruptedTasks(default);
        Assert.Contains("lost", service.ListActiveTaskIds());
        var pending = Assert.Single(restarted.Pending());
        Assert.Throws<WizardTaskStartBlockedException>(() => service.StartDeepVerification("other", DataProfile()));
        restarted.Acknowledge("lost", Assert.Single(pending.Targets));
        service.FinishPreparationCancellation("lost");
        Assert.Empty(service.ListActiveTaskIds());
        Assert.Null(service.Get("lost"));
    }

    [Fact]
    public async Task StopAsync_CancelsAndDrainsRunningWizardTasks()
    {
        var worker = new BlockingEndpointRunPreparationWorker();
        var store = new InMemoryWizardTaskStore();
        var service = CreateService(worker, store);

        var task = service.StartDeepVerification("Data", DataProfile());
        await worker.WorkStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await service.StopAsync(timeout.Token);

        var stored = store.Read(task.TaskId);
        Assert.NotNull(stored);
        Assert.Equal("Cancelled", stored!.Status);
        Assert.NotNull(stored.CompletedAt);
        Assert.True(worker.CancellationObserved.Task.IsCompleted);
    }

    [Fact]
    public async Task FailedTaskError_IncludesTaskProgressAndExceptionDetails()
    {
        var worker = new FailingEndpointRunPreparationWorker();
        var store = new InMemoryWizardTaskStore();
        var service = CreateService(worker, store);

        var task = service.StartDeepVerification("Data", DataProfile());

        await WaitUntilAsync(() => store.Read(task.TaskId)?.Status == "Failed");

        var stored = store.Read(task.TaskId);
        Assert.NotNull(stored);
        Assert.Equal("Failed", stored!.Status);
        Assert.Contains("DeepVerification failed.", stored.ErrorMessage);
        Assert.Contains("Stage: Deep verifying firebird endpoint left side...", stored.ErrorMessage);
        Assert.Contains("Progress: 1 file", stored.ErrorMessage);
        Assert.Contains("endpoint hash failed", stored.ErrorMessage);
    }

    [Fact]
    public async Task StartDeepVerification_CreatesRootScopedWizardTask()
    {
        var worker = new RecordingEndpointRunPreparationWorker();
        var store = new InMemoryWizardTaskStore();
        var service = CreateService(worker, store);

        var task = service.StartDeepVerification("Data", DataProfile());

        await WaitUntilAsync(() => store.Read(task.TaskId)?.Status == "Succeeded");

        var stored = store.Read(task.TaskId);
        Assert.NotNull(stored);
        Assert.Equal("DeepVerification", stored!.Kind);
        Assert.NotNull(stored.DeepVerificationResult);
        Assert.Contains(worker.Requests, r => r.Side == EndpointSide.Left && r.EndpointId.Value == "firebird");
        Assert.Contains(worker.Requests, r => r.Side == EndpointSide.Right && r.EndpointId.Value == "aegis");
        Assert.Contains(worker.Requests.SelectMany(r => r.Roots), root => root.RootPath == @"C:\Data");
        Assert.Contains(worker.Requests.SelectMany(r => r.Roots), root => root.RootPath == @"H:\Data");
    }

    [Fact]
    public async Task StartDeepVerification_PersistsEndpointHashActivityRows()
    {
        var worker = new RecordingEndpointRunPreparationWorker
        {
            ProgressPath = @"Brugge\one.txt"
        };
        var store = new InMemoryWizardTaskStore();
        var service = CreateService(worker, store);

        var task = service.StartDeepVerification("Data", DataProfile());

        await WaitUntilAsync(() => store.Read(task.TaskId)?.Status == "Succeeded");

        var stored = store.Read(task.TaskId);
        Assert.NotNull(stored);
        var item = Assert.Single(stored!.Activity ?? []);
        Assert.Equal("pair-1", item.FolderPairId);
        Assert.Equal("Pair 1", item.FolderPairDisplayName);
        Assert.Equal(@"Brugge\one.txt", item.RelativePath);
        Assert.Equal("Checked", item.State);
        Assert.Contains("Endpoint-local deep verification checked", item.Message);
        Assert.Equal(1, stored.Progress.FilesProcessed);
        Assert.Equal(1, stored.Progress.TotalFilesExpected);
        Assert.Equal(20, stored.Progress.BytesProcessed);
        Assert.Equal(20, stored.Progress.TotalBytesExpected);
    }

    [Fact]
    public async Task StartDeepVerification_LiveProgressCountsVisibleFilesOnce()
    {
        var worker = new PausingEndpointRunPreparationWorker
        {
            ProgressPath = @"Brugge\one.txt"
        };
        var store = new InMemoryWizardTaskStore();
        var service = CreateService(worker, store);

        var task = service.StartDeepVerification("Data", DataProfile());

        await worker.BothSidesReported.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var running = store.Read(task.TaskId);
        Assert.NotNull(running);
        Assert.Equal("Running", running!.Status);
        Assert.Equal(1, running.Progress.FilesProcessed);
        Assert.Equal(1, running.Progress.TotalFilesExpected);

        worker.AllowCompletion.SetResult();
        await WaitUntilAsync(() => store.Read(task.TaskId)?.Status == "Succeeded");
    }

    [Fact]
    public async Task StartDeepVerification_IncludesReportIssuesInResult()
    {
        var worker = new RecordingEndpointRunPreparationWorker();
        var store = new InMemoryWizardTaskStore();
        var service = CreateService(worker, store, new MissingFileManifestReader());

        var task = service.StartDeepVerification("Data", DataProfile());

        await WaitUntilAsync(() => store.Read(task.TaskId)?.Status == "Succeeded");

        var stored = store.Read(task.TaskId);
        Assert.NotNull(stored);
        var issue = Assert.Single(stored!.DeepVerificationResult!.Issues ?? []);
        Assert.Equal("missing.txt", issue.RelativePath);
        Assert.Equal("OnlyInLeft", issue.Status);
        Assert.Equal("Left", issue.Side);
        Assert.Contains("only on the left", issue.Message);
    }

    [Fact]
    public void BuildRunPreparationProgress_SeparatesMetadataAndHashMetrics()
    {
        var progress = InvokeBuildRunPreparationProgressDetails(new RunPreparationSnapshotDto(
            RunId: "run-1",
            Status: "Running",
            TotalPairs: 2,
            PlansPrepared: 0,
            FilesHashed: 1,
            BytesHashed: 10,
            Endpoints:
            [
                new RunPreparationEndpointSnapshotDto(
                    EndpointId: "firebird",
                    Side: "Left",
                    Status: "Running",
                    RootCount: 2,
                    ManifestCount: 1,
                    FilesDiscovered: 2,
                    FilesHashed: 1,
                    BytesHashed: 10,
                    BytesDiscovered: 20,
                    MetadataFilesScanned: 2,
                    MetadataBytesScanned: 20,
                    MetadataFilesExpected: 2,
                    MetadataBytesExpected: 20,
                    ContentFilesHashed: 1,
                    ContentBytesHashed: 10,
                    ContentBytesExpected: 10)
            ],
            MetadataFilesScanned: 2,
            MetadataBytesScanned: 20,
            MetadataFilesExpected: 2,
            MetadataBytesExpected: 20,
            ContentFilesHashed: 1,
            ContentBytesHashed: 10,
            ContentBytesExpected: 10));

        Assert.Equal(2, progress.MetadataFilesScanned);
        Assert.Equal(20, progress.MetadataBytesScanned);
        Assert.Equal(2, progress.MetadataFilesExpected);
        Assert.Equal(20, progress.MetadataBytesExpected);
        Assert.Equal(1, progress.ContentFilesHashed);
        Assert.Equal(10, progress.ContentBytesHashed);
        Assert.Equal(10, progress.ContentBytesExpected);
    }

    [Fact]
    public void BuildRunPreparationProgress_ChecksumProgressCountsContentHashWork()
    {
        const long gib = 1024L * 1024L * 1024L;
        const long representedBytes = 14L * gib;
        const long hashedBytes = 4L * gib;

        var progress = InvokeBuildRunPreparationProgress(new RunPreparationSnapshotDto(
            RunId: "run-1",
            Status: "Running",
            TotalPairs: 1,
            PlansPrepared: 0,
            FilesHashed: 57,
            BytesHashed: hashedBytes,
            Endpoints:
            [
                new RunPreparationEndpointSnapshotDto(
                    EndpointId: "firebird",
                    Side: "Left",
                    Status: "Running",
                    RootCount: 1,
                    ManifestCount: 1,
                    FilesDiscovered: 207,
                    FilesHashed: 57,
                    BytesHashed: hashedBytes,
                    BytesDiscovered: representedBytes,
                    MetadataFilesScanned: 207,
                    MetadataBytesScanned: representedBytes,
                    MetadataFilesExpected: 207,
                    MetadataBytesExpected: representedBytes,
                    ContentFilesHashed: 57,
                    ContentBytesHashed: hashedBytes,
                    ContentBytesExpected: representedBytes)
            ],
            MetadataFilesScanned: 207,
            MetadataBytesScanned: representedBytes,
            MetadataFilesExpected: 207,
            MetadataBytesExpected: representedBytes,
            ContentFilesHashed: 57,
            ContentBytesHashed: hashedBytes,
            ContentBytesExpected: representedBytes));

        Assert.Equal(hashedBytes, progress.BytesProcessed);
        Assert.Equal(representedBytes, progress.TotalBytesExpected);
    }

    private static WizardTaskService CreateService(
        IEndpointRunPreparationWorker worker,
        IWizardTaskStore store,
        IManifestReader? deepVerificationManifestReader = null,
        PreparationControlLedger? preparationControl = null)
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Data");
        fs.AddDirectory(@"H:\Data");
        var clock = new FakeClock(Now);
        var profiles = new StubProfileRepository();
        var engine = new WizardEngineService(
            new EmptyManifestReader(),
            new NoOpPlanWriter(),
            profiles,
            new StubPlanReader(),
            new PreflightService(fs),
            fs,
            clock);

        return new WizardTaskService(
            engine,
            store,
            new WizardWorkspaceOptions(
                @"C:\Jobs",
                @"C:\Scratch",
                EndpointJobRootMap.FromDictionary(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["firebird"] = @"C:\FirebirdEndpointJobs",
                    ["aegis"] = @"C:\EndpointJobs"
                }),
                ProfilesFolder: @"C:\Profiles"),
            clock,
            new EndpointDeepVerificationService(
                worker,
                new EchoManifestImporter(),
                deepVerificationManifestReader ?? new TaskManifestReader(),
                clock),
            new StubDeepMarkdownReportWriter(),
            new StubDeepJsonReportWriter(),
            new StubDeepVerificationReportStore(),
            preparationControl: preparationControl);
    }

    // Holds endpoint run preparation worker work at a controlled boundary so the test can observe the in-flight state.
    private sealed class BlockingEndpointRunPreparationWorker : IEndpointRunPreparationWorker
    {
        public TaskCompletionSource WorkStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CancellationObserved { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<EndpointPreparationResult> PrepareAsync(
            EndpointRunPreparationRequest request,
            IProgress<EndpointPreparationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            WorkStarted.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                CancellationObserved.TrySetResult();
                throw;
            }

            throw new InvalidOperationException("Blocking endpoint worker unexpectedly completed.");
        }
    }

    // Records endpoint run preparation worker interactions so the test can assert what was sent.
    private sealed class RecordingEndpointRunPreparationWorker : IEndpointRunPreparationWorker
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
                    BytesHashed: 10,
                    StartedAt: Now,
                    UpdatedAt: Now,
                    BytesDiscovered: 10,
                    CurrentPath: ProgressPath,
                    Activities:
                    [
                        new EndpointWorkActivity
                        {
                            OperationId = PreparationRootOperation.For(request.OperationId, 0),
                            EndpointId = request.EndpointId,
                            SequenceNumber = 1,
                            RelativePath = ProgressPath,
                            State = "Hashing",
                            Message = "Endpoint-local deep verification hashing.",
                            Timestamp = Now
                        },
                        new EndpointWorkActivity
                        {
                            OperationId = PreparationRootOperation.For(request.OperationId, 0),
                            EndpointId = request.EndpointId,
                            SequenceNumber = 2,
                            RelativePath = ProgressPath,
                            State = "Checked",
                            Message = "Endpoint-local deep verification checked.",
                            Timestamp = Now
                        }
                    ]));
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
                TotalBytes: 10,
                CompletedAt: Now)).ToArray();

            return Task.FromResult(new EndpointPreparationResult(
                request.OperationId,
                request.EndpointId,
                request.Side,
                EndpointOperationStatus.Succeeded,
                manifests));
        }
    }

    // Holds endpoint run preparation worker work until the test releases it to check the ordering of outcomes.
    private sealed class PausingEndpointRunPreparationWorker : IEndpointRunPreparationWorker
    {
        private int _progressReports;

        public string? ProgressPath { get; init; }
        public TaskCompletionSource BothSidesReported { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowCompletion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<EndpointPreparationResult> PrepareAsync(
            EndpointRunPreparationRequest request,
            IProgress<EndpointPreparationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (!string.IsNullOrWhiteSpace(ProgressPath))
            {
                progress?.Report(new EndpointPreparationProgress(
                    request.OperationId,
                    request.EndpointId,
                    request.Side,
                    EndpointOperationStatus.Running,
                    FilesDiscovered: 1,
                    FilesHashed: 1,
                    BytesHashed: 10,
                    StartedAt: Now,
                    UpdatedAt: Now,
                    BytesDiscovered: 10,
                    CurrentPath: ProgressPath,
                    Activities:
                    [
                        new EndpointWorkActivity
                        {
                            OperationId = request.OperationId,
                            EndpointId = request.EndpointId,
                            SequenceNumber = 1,
                            RelativePath = ProgressPath,
                            State = "Checked",
                            Message = "Endpoint-local deep verification checked.",
                            Timestamp = Now
                        }
                    ]));
            }

            if (Interlocked.Increment(ref _progressReports) == 2)
                BothSidesReported.SetResult();

            await AllowCompletion.Task.WaitAsync(cancellationToken);

            var manifests = request.Roots.Select(root => new EndpointManifestResult(
                request.OperationId,
                request.EndpointId,
                request.Side,
                root.FolderPairId,
                root.RootPath,
                $"{root.FolderPairId}-{request.Side}.endpoint.manifest.jsonl",
                FileCount: 1,
                ErrorCount: 0,
                TotalBytes: 10,
                CompletedAt: Now)).ToArray();

            return new EndpointPreparationResult(
                request.OperationId,
                request.EndpointId,
                request.Side,
                EndpointOperationStatus.Succeeded,
                manifests);
        }
    }

    // Injects a endpoint run preparation worker failure to exercise the caller's error path.
    private sealed class FailingEndpointRunPreparationWorker : IEndpointRunPreparationWorker
    {
        public Task<EndpointPreparationResult> PrepareAsync(
            EndpointRunPreparationRequest request,
            IProgress<EndpointPreparationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (request.Side == EndpointSide.Right)
            {
                var manifests = request.Roots.Select(root => new EndpointManifestResult(
                    request.OperationId,
                    request.EndpointId,
                    request.Side,
                    root.FolderPairId,
                    root.RootPath,
                    $"{root.FolderPairId}-{request.Side}.endpoint.manifest.jsonl",
                    FileCount: 1,
                    ErrorCount: 0,
                    TotalBytes: 10,
                    CompletedAt: Now)).ToArray();

                return Task.FromResult(new EndpointPreparationResult(
                    request.OperationId,
                    request.EndpointId,
                    request.Side,
                    EndpointOperationStatus.Succeeded,
                    manifests));
            }

            progress?.Report(new EndpointPreparationProgress(
                request.OperationId,
                request.EndpointId,
                request.Side,
                EndpointOperationStatus.Running,
                FilesDiscovered: 1,
                FilesHashed: 1,
                BytesHashed: 10,
                StartedAt: Now,
                UpdatedAt: Now));

            return Task.FromResult(new EndpointPreparationResult(
                request.OperationId,
                request.EndpointId,
                request.Side,
                EndpointOperationStatus.Failed,
                [],
                new EndpointFailureClassification(
                    EndpointFailureKind.EndpointReturnedError,
                    "endpoint hash failed")));
        }
    }

    // Retains task and cancellation records so tests can create a fresh ledger from persisted state.
    private sealed class InMemoryWizardTaskStore : IWizardTaskStore, IPreparationControlStore
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, WizardTaskDto> _tasks = new(StringComparer.OrdinalIgnoreCase);
        private IReadOnlyList<PreparationControlTask> _controls = [];

        public IReadOnlyList<PreparationControlTask> ReadPreparationControls() => _controls;

        public void SavePreparationControls(IReadOnlyCollection<PreparationControlTask> tasks) =>
            _controls = tasks.ToArray();

        public WizardTaskDto? Read(string taskId)
        {
            lock (_gate)
            {
                return _tasks.TryGetValue(taskId, out var task) ? task : null;
            }
        }

        public IReadOnlyList<WizardTaskState> ListForMaintenance(CancellationToken ct) =>
            Inspect(ct).Select(t => new WizardTaskState(t.TaskId, t.Status)).ToArray();

        public IReadOnlyList<WizardTaskDto> Inspect(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                return _tasks.Values.ToArray();
            }
        }

        public void Save(WizardTaskDto task)
        {
            lock (_gate)
            {
                _tasks[task.TaskId] = task;
            }
        }

        public bool Delete(string taskId)
        {
            lock (_gate)
            {
                return _tasks.Remove(taskId);
            }
        }

        public int DeleteAll()
        {
            lock (_gate)
            {
                var count = _tasks.Count;
                _tasks.Clear();
                return count;
            }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(2);
        while (!condition() && DateTimeOffset.UtcNow < deadline)
            await Task.Delay(10);

        Assert.True(condition());
    }

    private static RunPreparationProgressDto InvokeBuildRunPreparationProgressDetails(
        RunPreparationSnapshotDto snapshot)
    {
        var method = typeof(WizardTaskService).GetMethod(
            "BuildRunPreparationProgressDetails",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        var result = method.Invoke(null, [snapshot]);
        return Assert.IsType<RunPreparationProgressDto>(result);
    }

    private static WizardTaskProgressDto InvokeBuildRunPreparationProgress(
        RunPreparationSnapshotDto snapshot)
    {
        var method = typeof(WizardTaskService).GetMethod(
            "BuildRunPreparationProgress",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        var result = method.Invoke(null, [snapshot]);
        return Assert.IsType<WizardTaskProgressDto>(result);
    }

    // Supplies repeatable empty manifest input without opening production data.
    private sealed class EmptyManifestReader : IManifestReader
    {
        public Task<ManifestDocument> ReadAsync(
            string sourcePath,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    // Supplies repeatable task manifest input without opening production data.
    private sealed class TaskManifestReader : IManifestReader
    {
        public Task<ManifestDocument> ReadAsync(
            string sourcePath,
            CancellationToken cancellationToken = default)
        {
            var side = sourcePath.Contains("-Left.", StringComparison.OrdinalIgnoreCase)
                ? EndpointSide.Left
                : EndpointSide.Right;
            var root = side == EndpointSide.Left ? @"C:\Data" : @"H:\Data";
            var entry = new ManifestFileEntry
            {
                RelativePath = RelativeFilePath.Parse("one.txt"),
                SizeBytes = 10,
                LastModifiedUtc = Now,
                Checksum = "same",
                ChecksumAlgorithm = "SHA-256",
                Status = FileStatus.Ok
            };

            return Task.FromResult(new ManifestDocument(
                new ManifestHeader
                {
                    RunId = "task-manifest",
                    FolderPairId = "pair-1",
                    RootPath = root,
                    ScannedAt = Now
                },
                [entry],
                [],
                new ManifestFooter
                {
                    TotalFiles = 1,
                    TotalErrors = 0,
                    CompletedAt = Now
                }));
        }
    }

    // Supplies repeatable missing file manifest input without opening production data.
    private sealed class MissingFileManifestReader : IManifestReader
    {
        public Task<ManifestDocument> ReadAsync(
            string sourcePath,
            CancellationToken cancellationToken = default)
        {
            var side = sourcePath.Contains("-Left.", StringComparison.OrdinalIgnoreCase)
                ? EndpointSide.Left
                : EndpointSide.Right;
            var root = side == EndpointSide.Left ? @"C:\Data" : @"H:\Data";
            var entries = new List<ManifestFileEntry>
            {
                Entry("one.txt", 10, "same")
            };
            if (side == EndpointSide.Left)
                entries.Add(Entry("missing.txt", 12, null));

            return Task.FromResult(new ManifestDocument(
                new ManifestHeader
                {
                    RunId = "task-manifest",
                    FolderPairId = "pair-1",
                    RootPath = root,
                    ScannedAt = Now
                },
                entries,
                [],
                new ManifestFooter
                {
                    TotalFiles = entries.Count,
                    TotalErrors = 0,
                    CompletedAt = Now
                }));
        }

        private static ManifestFileEntry Entry(string relativePath, long sizeBytes, string? checksum) => new()
        {
            RelativePath = RelativeFilePath.Parse(relativePath),
            SizeBytes = sizeBytes,
            LastModifiedUtc = Now,
            Checksum = checksum,
            ChecksumAlgorithm = checksum is null ? null : "SHA-256",
            Status = FileStatus.Ok
        };
    }

    // Supplies echo manifest importer state for wizard task service.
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

    // Supplies no op plan writer state for wizard task service.
    private sealed class NoOpPlanWriter : ISyncPlanWriter
    {
        public Task WriteAsync(
            SyncPlan plan,
            string outputPath,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    // Provides a controllable plan reader so the test can exercise its caller in isolation.
    private sealed class StubPlanReader : ISyncPlanReader
    {
        public Task<SyncPlan> ReadAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private static SyncProfile DataProfile() => new()
    {
        Id = "Data",
        Name = "Data",
        FolderPairs =
        [
            new FolderPair
            {
                Id = "pair-1",
                DisplayName = "Pair 1",
                IsEnabled = true,
                LeftPath = @"C:\Data",
                RightPath = @"H:\Data",
                SyncMode = SyncMode.OneWayLeftToRight,
                CompareMode = CompareMode.Checksum
            }
        ]
    };

    // Provides a controllable profile repository so the test can exercise its caller in isolation.
    private sealed class StubProfileRepository : IProfileRepository
    {
        public Task<SyncProfile> ReadAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(DataProfile());

        public Task WriteAsync(
            SyncProfile profile,
            string outputPath,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    // Provides a controllable deep markdown report writer so the test can exercise its caller in isolation.
    private sealed class StubDeepMarkdownReportWriter : IDeepVerificationMarkdownReportWriter
    {
        public string Render(DeepVerificationReport report) => "";
    }

    // Provides a controllable deep JSON report writer so the test can exercise its caller in isolation.
    private sealed class StubDeepJsonReportWriter : IDeepVerificationJsonReportWriter
    {
        public string Render(DeepVerificationReport report) => "{}";
    }

    // Provides a controllable deep verification report store so the test can exercise its caller in isolation.
    private sealed class StubDeepVerificationReportStore : IDeepVerificationReportStore
    {
        public Task<DeepVerificationReportArtifacts> WriteAsync(
            string outputFolder,
            string markdown,
            string json,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new DeepVerificationReportArtifacts(
                outputFolder,
                Path.Combine(outputFolder, "deep-verification.md"),
                Path.Combine(outputFolder, "deep-verification.json")));
    }
}
