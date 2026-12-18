using AegisSync.Infrastructure;

namespace AegisSync.Cli.Tests;

// Checks diagnostic CLI admission, run identity, cancellation and exit outcomes.
public sealed class ExecuteCommandTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 26, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Execute_SuspiciousPlan_ReturnsTwoAndDoesNotCreateJob()
    {
        var jobStore = new RecordingJobStore();
        var command = ExecuteCommand.Build(
            new FakePlanReader(SuspiciousOverwritePlan()),
            jobStore,
            new LocalSyncExecutor(new ThrowingFileSystem(), new ThrowingHashCalculator(), new FakeClock()),
            new ReportBuilder(new FakeClock()),
            new ThrowingMarkdownReportWriter(),
            new ThrowingJsonReportWriter(),
            new SuspiciousBatchPlanSafetyGuard(),
            GenerousDestinationSpaceScheduler());

        var originalError = Console.Error;
        using var error = new StringWriter();
        try
        {
            Console.SetError(error);

            var exitCode = await command.Parse("--plan plan.json").InvokeAsync();

            Assert.Equal(2, exitCode);
            Assert.Equal(0, jobStore.CreatedJobs);
            Assert.Contains("Plan blocked by suspicious-batch guard", error.ToString());
            Assert.Contains("SUSPICIOUS_OVERWRITE_WAVE", error.ToString());
        }
        finally
        {
            Console.SetError(originalError);
        }
    }

    [Fact]
    public async Task Execute_CreatesFreshRunIdForEachExecution()
    {
        var jobStore = new SuccessfulJobStore();
        var command = ExecuteCommand.Build(
            new FakePlanReader(EmptyPlan("plan-candidate")),
            jobStore,
            new LocalSyncExecutor(new ThrowingFileSystem(), new ThrowingHashCalculator(), new FakeClock()),
            new ReportBuilder(new FakeClock()),
            new NoOpMarkdownReportWriter(),
            new NoOpJsonReportWriter(),
            new SuspiciousBatchPlanSafetyGuard(),
            GenerousDestinationSpaceScheduler());

        var originalOut = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);

            var exitCode = await command.Parse("--plan plan.json").InvokeAsync();

            Assert.Equal(0, exitCode);
            Assert.NotNull(jobStore.CreatedPlan);
            Assert.NotEqual("plan-candidate", jobStore.CreatedPlan!.RunIdCandidate);
            Assert.Matches("^[a-f0-9]{32}$", jobStore.CreatedPlan.RunIdCandidate);
            Assert.Equal(jobStore.CreatedPlan.RunIdCandidate, jobStore.CreatedRunId);
            Assert.Equal([JobStatus.Running, JobStatus.Completed], jobStore.StatusTransitions);
            Assert.Contains($"Run id:    {jobStore.CreatedRunId}", output.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }

    [Fact]
    public async Task Execute_UpdatesDurableJobJsonStatus()
    {
        var root = Path.Combine(Path.GetTempPath(), "AegisSync.Cli.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var jobsRoot = Path.Combine(root, "jobs");
            var jobStore = new FileSystemJobStore(jobsRoot, new FakeClock(), JobOwner.Diagnostic);
            var command = ExecuteCommand.Build(
                new FakePlanReader(EmptyPlan("plan-candidate")),
                jobStore,
                new LocalSyncExecutor(new ThrowingFileSystem(), new ThrowingHashCalculator(), new FakeClock()),
                new ReportBuilder(new FakeClock()),
                new MarkdownReportWriter(),
                new JsonReportWriter(),
                new SuspiciousBatchPlanSafetyGuard(),
                GenerousDestinationSpaceScheduler());

            var originalOut = Console.Out;
            using var output = new StringWriter();
            try
            {
                Console.SetOut(output);

                var exitCode = await command.Parse("--plan plan.json").InvokeAsync();

                Assert.Equal(0, exitCode);
            }
            finally
            {
                Console.SetOut(originalOut);
            }

            var jobFolder = Assert.Single(Directory.EnumerateDirectories(jobsRoot),
                path => File.Exists(Path.Combine(path, "job.json")));
            using var jobJson = System.Text.Json.JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(jobFolder, "job.json")));

            Assert.Equal("Completed", jobJson.RootElement.GetProperty("status").GetString());
            Assert.True(File.Exists(Path.Combine(jobFolder, "current-state.json")));
            Assert.True(File.Exists(Path.Combine(jobFolder, "reports", "report.md")));
            var reportPath = Path.Combine(jobFolder, "reports", "report.json");
            var runId = Path.GetFileName(jobFolder);
            var contents = await File.ReadAllTextAsync(reportPath);
            Assert.Contains("\"coordinatorRole\": \"CLI\"", contents);
            Assert.Contains("\"executionModel\": \"LocalDiagnostic\"", contents);
            var reportCommand = ReportCommand.Build(jobStore, new ReportBuilder(new FakeClock()),
                new MarkdownReportWriter(), new JsonReportWriter());
            Assert.Equal(0, await reportCommand.Parse($"--job {runId} --format json").InvokeAsync());
            Assert.Equal(0, await reportCommand.Parse($"--job {runId} --format md").InvokeAsync());
            await File.WriteAllTextAsync(reportPath, contents.Replace(runId, "another-run"));
            await File.WriteAllTextAsync(Path.Combine(jobFolder, "reports", "report.md"), "stale");
            Assert.Equal(1, await reportCommand.Parse($"--job {runId} --format json").InvokeAsync());
            Assert.Equal(1, await reportCommand.Parse($"--job {runId} --format md").InvokeAsync());
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PlanAndExecute_RightToLeft_CopiesVerifiedDataToTheLeft()
    {
        using var root = new TestDirectory();
        var (fixture, store, source) = await SeedCopyAsync(root.Path, SyncMode.OneWayRightToLeft);
        var clock = new FakeClock();
        var hashes = new StreamingSha256HashCalculator();
        var scan = new ScanService(new FileSystemReader(), hashes, new JsonlManifestWriter(), clock);
        var left = Path.Combine(root.Path, "left.jsonl");
        var right = Path.Combine(root.Path, "right.jsonl");
        var planPath = Path.Combine(root.Path, "reverse.json");
        await scan.ScanAsync(new ScanRequest(fixture.LeftRoot, left, ComputeHash: true));
        await scan.ScanAsync(new ScanRequest(fixture.RightRoot, right, ComputeHash: true));

        var planCommand = PlanCommand.Build(new JsonlManifestReader(), new JsonSyncPlanWriter(), clock);
        Assert.Equal(0, await planCommand.Parse(["--left", left, "--right", right, "--mode", "oneway-rl",
            "--compare", "checksum", "--out", planPath]).InvokeAsync());
        var fs = new SystemFileSystem();
        var execute = ExecuteCommand.Build(new JsonSyncPlanReader(), store,
            new LocalSyncExecutor(fs, hashes, clock), new ReportBuilder(clock), new MarkdownReportWriter(),
            new JsonReportWriter(), new SuspiciousBatchPlanSafetyGuard(), GenerousDestinationSpaceScheduler(), clock, fs);
        Assert.Equal(0, await execute.Parse(["--plan", planPath]).InvokeAsync());

        var destination = Path.Combine(fixture.LeftRoot, "file.txt");
        Assert.Equal("source payload", await File.ReadAllTextAsync(source));
        Assert.Equal((await hashes.ComputeAsync(source)).Hash, (await hashes.ComputeAsync(destination)).Hash);
        Assert.Equal(JobStatus.Completed, Assert.Single(await store.ListJobsAsync()).Status);
    }

    [Fact]
    public async Task Execute_CancelledWhileWritingStaging_PublishesCancelledReportAndRemovesItsOwnStage()
    {
        using var root = new TestDirectory();
        using var interrupt = new CancellationTokenSource();
        var (plan, store, source) = await SeedCopyAsync(root.Path);
        var action = Assert.Single(plan.Actions);
        var otherStage = Path.Combine(plan.RightRoot, StagedPayloadName.GenerateDiagnostic("another-run", action.ActionId));
        await File.WriteAllTextAsync(otherStage, "another run");
        var neighbouringFile = Path.Combine(plan.RightRoot, "file.txt.aegissync-part");
        await File.WriteAllTextAsync(neighbouringFile, "user data");

        var command = ExecuteCommand.Build(new FakePlanReader(plan), store,
            new LocalSyncExecutor(new CancellingCopyFileSystem(interrupt), new ThrowingHashCalculator(), new FakeClock()),
            new ReportBuilder(new FakeClock()), new MarkdownReportWriter(), new JsonReportWriter(),
            new SuspiciousBatchPlanSafetyGuard(), GenerousDestinationSpaceScheduler(), new FakeClock());

        var result = await command.Parse("--plan plan.json").InvokeAsync(cancellationToken: interrupt.Token);

        Assert.Equal(130, result);
        var summary = Assert.Single(await store.ListJobsAsync());
        Assert.Equal(JobStatus.Cancelled, summary.Status);
        var status = Assert.Single(await new JobStatusService(store).GetSnapshotsAsync(summary.RunId));
        Assert.Equal(JobStatus.Cancelled, status.Status);
        var job = await store.LoadJobAsync(summary.RunId);
        Assert.NotNull(job.Metadata.CompletionRevision);
        var staged = Path.Combine(plan.RightRoot, StagedPayloadName.GenerateDiagnostic(job.RunId, action.ActionId));
        Assert.NotEqual(otherStage, staged);
        Assert.False(File.Exists(staged));
        Assert.False(File.Exists(Path.Combine(plan.RightRoot, "file.txt")));
        Assert.Equal("source payload", await File.ReadAllTextAsync(source));
        Assert.Equal("user data", await File.ReadAllTextAsync(neighbouringFile));
        Assert.Equal("another run", await File.ReadAllTextAsync(otherStage));
        await using var opened = await store.OpenPublishedMarkdownAsync(job.RunId, CancellationToken.None);
        Assert.NotNull(opened);
        using var reader = new StreamReader(opened);
        Assert.Contains("**Run status** Cancelled", await reader.ReadToEndAsync());
        Assert.True(File.Exists(Path.Combine(job.JobFolder, "current-state.json")));
        Assert.True(File.Exists(Path.Combine(job.JobFolder, "reports", "report.json")));
    }

    private sealed class InterruptedReport : IJsonReportWriter
    {
        public string Render(RunReport report) => throw new IOException("Report publication interrupted.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DiagnosticRecoveryPreservesPendingJournal(bool damage)
    {
        using var root = new TestDirectory();
        var (plan, store, _) = await SeedCopyAsync(root.Path);
        var ct = TestContext.Current.CancellationToken;
        var clock = new FakeClock();
        var executor = new LocalSyncExecutor(new SystemFileSystem(), new StreamingSha256HashCalculator(), clock);
        var first = new DiagnosticRunService(store, executor, clock, new ReportBuilder(clock),
            new MarkdownReportWriter(), new InterruptedReport());
        await Assert.ThrowsAsync<IOException>(() => first.ExecuteAsync(plan, _ => { }, ct));
        var job = await store.LoadJobAsync(plan.RunIdCandidate, ct);
        var original = Assert.IsType<JobCompletion>(job.Metadata.PendingCompletion);
        Assert.Equal(JobStatus.Completed, original.Status);
        var path = Path.Combine(job.JobFolder, "action-events.jsonl");
        if (damage)
            await File.AppendAllTextAsync(path, "{", ct);
        var before = await File.ReadAllTextAsync(path, ct);
        var recovery = new DiagnosticRunService(store, executor, clock, new ReportBuilder(clock),
            new MarkdownReportWriter(), new JsonReportWriter());
        await recovery.RecoverInterruptedAsync(ct);
        var completed = await store.LoadJobAsync(job.RunId, ct);
        Assert.Equal(before, await File.ReadAllTextAsync(path, ct));
        Assert.Equal(damage ? JobStatus.Unverified : JobStatus.Completed, completed.Metadata.Status);
        Assert.Equal(!damage, completed.Metadata.CompletionRevision == original.Revision);
        Assert.Equal(damage ? original : null, completed.Metadata.DisputedCompletion);
        var report = Assert.IsType<RunReport>(await store.ReadPublishedReportAsync(completed, ct));
        Assert.Equal(completed.Metadata.Status, report.TerminalStatus);
        Assert.Equal(completed.Metadata.CompletionRevision, report.CompletionRevision);
    }

    [Theory]
    [InlineData(SyncMode.OneWayLeftToRight)]
    [InlineData(SyncMode.OneWayRightToLeft)]
    public async Task Execute_RecoversOnlyDiagnosticRunsWhoseWriterHasExited(SyncMode direction)
    {
        using var root = new TestDirectory();
        var (plan, store, _) = await SeedCopyAsync(root.Path, direction);
        var executor = new LocalSyncExecutor(new SystemFileSystem(), new ThrowingHashCalculator(), new FakeClock());
        var service = new DiagnosticRunService(store, executor, new FakeClock(), new ReportBuilder(new FakeClock()),
            new MarkdownReportWriter(), new JsonReportWriter());
        var action = Assert.Single(plan.Actions);
        var generatedName = StagedPayloadName.GenerateDiagnostic(plan.RunIdCandidate, action.ActionId);
        var staged = Path.Combine(plan.DestinationRoot, generatedName);
        var sourceNeighbour = Path.Combine(plan.SourceRoot, generatedName);
        await File.WriteAllTextAsync(sourceNeighbour, "source-side file");

        await using (var lease = await store.TryAcquireRunWriterAsync(plan.RunIdCandidate, CancellationToken.None))
        {
            Assert.NotNull(lease);
            var job = await store.CreateJobAsync(plan);
            await store.UpdateStatusAsync(job, JobStatus.Running);
            await job.EventLog.AppendAsync(new ActionEvent
            {
                ActionId = action.ActionId, Timestamp = Now, FromState = ActionState.Approved, ToState = ActionState.CopyingToStaging
            });
            await File.WriteAllTextAsync(staged, "partial");

            await service.RecoverInterruptedAsync(CancellationToken.None);
            Assert.Equal(JobStatus.Running, (await store.LoadJobAsync(plan.RunIdCandidate)).Metadata.Status);
            Assert.True(File.Exists(staged));
        }

        await service.RecoverInterruptedAsync(CancellationToken.None);
        Assert.Equal(JobStatus.Cancelled, (await store.LoadJobAsync(plan.RunIdCandidate)).Metadata.Status);
        Assert.False(File.Exists(staged));
        Assert.Equal("source-side file", await File.ReadAllTextAsync(sourceNeighbour));
    }

    private static async Task<(SyncPlan Plan, FileSystemJobStore Store, string Source)> SeedCopyAsync(
        string root, SyncMode direction = SyncMode.OneWayLeftToRight)
    {
        var plan = SingleActionPlan("diagnostic-copy") with
        {
            LeftRoot = Directory.CreateDirectory(Path.Combine(root, "left")).FullName,
            RightRoot = Directory.CreateDirectory(Path.Combine(root, "right")).FullName,
            SyncMode = direction
        };
        var source = Path.Combine(plan.SourceRoot, "file.txt");
        await File.WriteAllTextAsync(source, "source payload");
        var metadata = new FileInfo(source);
        plan = plan with
        {
            Actions = [plan.Actions[0] with
            {
                Reason = direction.DestinationSide().MissingReason(),
                ExpectedSizeBytes = metadata.Length, ExpectedLastModifiedUtc = metadata.LastWriteTimeUtc
            }]
        };
        return (plan, new FileSystemJobStore(Path.Combine(root, "jobs"), new FakeClock(), JobOwner.Diagnostic), source);
    }

    // Test-only directory owns the isolated job and payload fixtures for a single command invocation.
    private sealed class TestDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("AegisSync-Cli-");
        public string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }

    // Writes a real partial file and delivers the same cancellation token used by Ctrl+C.
    private sealed class CancellingCopyFileSystem(CancellationTokenSource interruption) : ThrowingFileSystem
    {
        private readonly SystemFileSystem _disk = new();
        public override bool FileExists(string absolutePath) => _disk.FileExists(absolutePath);
        public override FileMetadataSnapshot? TryGetMetadata(string absolutePath) => _disk.TryGetMetadata(absolutePath);
        public override void Delete(string absolutePath) => _disk.Delete(absolutePath);
        public override void EnsureDirectoryFor(string filePath) => _disk.EnsureDirectoryFor(filePath);

        public override async Task<CopyOutcome> CopyWithHashAsync(
            string sourcePath, string destinationStagingPath, CancellationToken cancellationToken,
            IProgress<CopyProgress>? progress)
        {
            await File.WriteAllTextAsync(destinationStagingPath, "part", cancellationToken);
            interruption.Cancel();
            throw new OperationCanceledException(cancellationToken);
        }
    }

    [Fact]
    public async Task Execute_StagedMode_ReturnsOneAndDoesNotCreateJob()
    {
        var jobStore = new SuccessfulJobStore();
        var command = ExecuteCommand.Build(
            new FakePlanReader(SingleActionPlan("plan-candidate")),
            jobStore,
            new LocalSyncExecutor(new ThrowingFileSystem(), new ThrowingHashCalculator(), new FakeClock()),
            new ReportBuilder(new FakeClock()),
            new NoOpMarkdownReportWriter(),
            new NoOpJsonReportWriter(),
            new SuspiciousBatchPlanSafetyGuard(),
            GenerousDestinationSpaceScheduler());

        var originalError = Console.Error;
        using var error = new StringWriter();
        try
        {
            Console.SetError(error);

            var exitCode = await command.Parse(
                [
                    "--plan", "plan.json",
                    "--mode", "staged"
                ]).InvokeAsync();

            Assert.Equal(1, exitCode);
            Assert.Empty(jobStore.StatusTransitions);
            Assert.Contains("Use 'local'", error.ToString());
        }
        finally
        {
            Console.SetError(originalError);
        }
    }

    private static SyncPlan SuspiciousOverwritePlan() => new()
    {
        RunIdCandidate = "run-suspicious",
        LeftRoot = @"C:\Left",
        RightRoot = @"D:\Right",
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        Actions = Enumerable.Range(1, 20)
            .Select(i => new SyncAction
            {
                ActionId = $"act-{i:0000}",
                RelativePath = RelativeFilePath.Parse($"file-{i}.txt"),
                Type = SyncActionType.CopyOverwrite,
                Reason = ActionReason.NewerLeft,
                ExpectedSizeBytes = 100,
                ExpectedLastModifiedUtc = DateTimeOffset.UtcNow,
                ExpectedDestinationSizeBytes = 90,
                ExpectedDestinationLastModifiedUtc = DateTimeOffset.UtcNow
            })
            .ToArray()
    };

    private static SyncPlan EmptyPlan(string runIdCandidate) => new()
    {
        RunIdCandidate = runIdCandidate,
        LeftRoot = @"C:\Left",
        RightRoot = @"D:\Right",
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        Actions = []
    };

    private static SyncPlan SingleActionPlan(string runIdCandidate) => EmptyPlan(runIdCandidate) with
    {
        Actions =
        [
            new SyncAction
            {
                ActionId = "act-0001",
                RelativePath = RelativeFilePath.Parse("file.txt"),
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.MissingRight,
                ExpectedSizeBytes = 100,
                ExpectedLastModifiedUtc = DateTimeOffset.UtcNow
            }
        ]
    };

    private static DestinationSpaceScheduler GenerousDestinationSpaceScheduler() =>
        new(new GenerousFileSystem());

    // Provides a controllable plan reader so the test can exercise its caller in isolation.
    private sealed class FakePlanReader(SyncPlan plan) : ISyncPlanReader
    {
        public Task<SyncPlan> ReadAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(plan);
    }

    // Records job store interactions so the test can assert what was sent.
    private sealed class RecordingJobStore : IJobExecutionStore
    {
        public int CreatedJobs { get; private set; }

        public Task<IAsyncDisposable?> TryAcquireRunWriterAsync(string runId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The refused request must never acquire a writer.");

        public Task WriteCompletionAsync(JobHandle job, JobCompletion completion, JobActionFailureSummary? publishedOutcome,
            CancellationToken cancellationToken) => throw new InvalidOperationException("The refused request must never publish.");

        public Task<JobHandle> CreateJobAsync(
            SyncPlan plan,
            string? profileId = null,
            string? displayName = null,
            CancellationToken cancellationToken = default,
            string? folderPairId = null,
            JobExecutionDispatchProof? dispatchProof = null,
            JobRecoveryContext? recovery = null)
        {
            CreatedJobs++;
            throw new InvalidOperationException("The suspicious plan should be blocked before job creation.");
        }

        public Task<JobHandle> LoadJobAsync(string runId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<JobSummary>> ListJobsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<JobSummary>> ListNonTerminalJobsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task UpdateStatusAsync(JobHandle job, JobStatus status, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task UpdateExecutionDispatchProofAsync(
            JobHandle job,
            JobExecutionDispatchProof proof,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task WriteCurrentStateAsync(
            JobHandle job,
            IReadOnlyList<ActionCurrentState> states,
            Guid? revision, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task WriteReportAsync(
            JobHandle job,
            string reportFileName,
            string content,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    // Supplies successful job store state for execute command.
    private sealed class SuccessfulJobStore : IJobExecutionStore
    {
        private readonly InMemoryActionEventLog _eventLog = new();

        public SyncPlan? CreatedPlan { get; private set; }
        public string? CreatedRunId { get; private set; }
        public List<JobStatus> StatusTransitions { get; } = [];

        public Task<JobHandle> CreateJobAsync(
            SyncPlan plan,
            string? profileId = null,
            string? displayName = null,
            CancellationToken cancellationToken = default,
            string? folderPairId = null,
            JobExecutionDispatchProof? dispatchProof = null,
            JobRecoveryContext? recovery = null)
        {
            CreatedPlan = plan;
            CreatedRunId = plan.RunIdCandidate;
            return Task.FromResult(new JobHandle
            {
                RunId = plan.RunIdCandidate,
                JobFolder = @"C:\AegisSyncTests\Jobs\" + plan.RunIdCandidate,
                Metadata = new JobMetadata
                {
                    RunId = plan.RunIdCandidate,
                    CreatedAt = Now,
                    Status = JobStatus.Created
                },
                Plan = plan,
                EventLog = _eventLog
            });
        }

        public Task<JobHandle> LoadJobAsync(string runId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<JobSummary>> ListJobsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<JobSummary>> ListNonTerminalJobsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JobSummary>>([]);

        public Task<IAsyncDisposable?> TryAcquireRunWriterAsync(string runId, CancellationToken cancellationToken) =>
            Task.FromResult<IAsyncDisposable?>(new MemoryStream());

        public Task WriteCompletionAsync(JobHandle job, JobCompletion completion, JobActionFailureSummary? publishedOutcome,
            CancellationToken cancellationToken) => publishedOutcome is null
                ? Task.CompletedTask
                : UpdateStatusAsync(job, completion.Status, cancellationToken);

        public Task UpdateStatusAsync(JobHandle job, JobStatus status, CancellationToken cancellationToken = default)
        {
            StatusTransitions.Add(status);
            return Task.CompletedTask;
        }

        public Task UpdateExecutionDispatchProofAsync(
            JobHandle job,
            JobExecutionDispatchProof proof,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task WriteCurrentStateAsync(
            JobHandle job,
            IReadOnlyList<ActionCurrentState> states,
            Guid? revision, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task WriteReportAsync(
            JobHandle job,
            string reportFileName,
            string content,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    // Keeps action event log state in memory so tests can inspect its application-level effects.
    private sealed class InMemoryActionEventLog : IActionEventLog
    {
        private readonly List<ActionEvent> _events = [];

        public Task AppendAsync(ActionEvent ev, CancellationToken cancellationToken = default)
        {
            _events.Add(ev);
            return Task.CompletedTask;
        }

        public async IAsyncEnumerable<ActionEvent> ReadAllAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var ev in _events)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return ev;
                await Task.Yield();
            }
        }
    }

    // Provides a controllable clock so the test can exercise its caller in isolation.
    private sealed class FakeClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    // Makes markdown report writer calls fail to detect unexpected use or exercise the failure boundary.
    private sealed class ThrowingMarkdownReportWriter : IMarkdownReportWriter
    {
        public string Render(RunReport report) => throw new NotSupportedException();
    }

    // Makes JSON report writer calls fail to detect unexpected use or exercise the failure boundary.
    private sealed class ThrowingJsonReportWriter : IJsonReportWriter
    {
        public string Render(RunReport report) => throw new NotSupportedException();
    }

    // Supplies no op markdown report writer state for execute command.
    private sealed class NoOpMarkdownReportWriter : IMarkdownReportWriter
    {
        public string Render(RunReport report) => "report";
    }

    // Supplies no op JSON report writer state for execute command.
    private sealed class NoOpJsonReportWriter : IJsonReportWriter
    {
        public string Render(RunReport report) => "{}";
    }

    // Makes hash calculator calls fail to detect unexpected use or exercise the failure boundary.
    private sealed class ThrowingHashCalculator : IHashCalculator
    {
        public string AlgorithmName => "TEST";

        public Task<HashOutcome> ComputeAsync(
            string absolutePath,
            CancellationToken cancellationToken = default,
            IProgress<HashProgress>? progress = null) =>
            throw new NotSupportedException();
    }

    // Makes file system calls fail to detect unexpected use or exercise the failure boundary.
    private class ThrowingFileSystem : IFileSystem
    {
        public virtual bool FileExists(string absolutePath) => throw new NotSupportedException();
        public bool DirectoryExists(string absolutePath) => throw new NotSupportedException();
        public virtual FileMetadataSnapshot? TryGetMetadata(string absolutePath) => throw new NotSupportedException();
        public virtual Task<CopyOutcome> CopyWithHashAsync(
            string sourcePath,
            string destinationStagingPath,
            CancellationToken cancellationToken = default,
            IProgress<CopyProgress>? progress = null) =>
            throw new NotSupportedException();
        public Task<CopyOutcome> CopyAsync(
            string sourcePath,
            string destinationStagingPath,
            CancellationToken cancellationToken = default,
            IProgress<CopyProgress>? progress = null) =>
            throw new NotSupportedException();
        public void Move(string fromPath, string toPath, bool overwrite) => throw new NotSupportedException();
        public void SetLastModifiedUtc(string absolutePath, DateTimeOffset lastModifiedUtc) =>
            throw new NotSupportedException();
        public virtual void Delete(string absolutePath) => throw new NotSupportedException();
        public virtual void EnsureDirectoryFor(string filePath) => throw new NotSupportedException();
        public void EnsureDirectory(string directoryPath) => throw new NotSupportedException();
        public long? GetAvailableFreeSpace(string anyPathOnVolume) => throw new NotSupportedException();
        public IEnumerable<string> EnumerateFiles(string directory, string searchPattern) =>
            throw new NotSupportedException();
    }

    // Supplies generous file system state for execute command.
    private sealed class GenerousFileSystem : IFileSystem
    {
        public bool FileExists(string absolutePath) => false;
        public bool DirectoryExists(string absolutePath) => true;
        public FileMetadataSnapshot? TryGetMetadata(string absolutePath) => null;
        public Task<CopyOutcome> CopyWithHashAsync(
            string sourcePath,
            string destinationStagingPath,
            CancellationToken cancellationToken = default,
            IProgress<CopyProgress>? progress = null) =>
            throw new NotSupportedException();
        public Task<CopyOutcome> CopyAsync(
            string sourcePath,
            string destinationStagingPath,
            CancellationToken cancellationToken = default,
            IProgress<CopyProgress>? progress = null) =>
            throw new NotSupportedException();
        public void Move(string fromPath, string toPath, bool overwrite) => throw new NotSupportedException();
        public void SetLastModifiedUtc(string absolutePath, DateTimeOffset lastModifiedUtc) =>
            throw new NotSupportedException();
        public void Delete(string absolutePath) => throw new NotSupportedException();
        public void EnsureDirectoryFor(string filePath) => throw new NotSupportedException();
        public void EnsureDirectory(string directoryPath) => throw new NotSupportedException();
        public long? GetAvailableFreeSpace(string anyPathOnVolume) => long.MaxValue;
        public IEnumerable<string> EnumerateFiles(string directory, string searchPattern) =>
            throw new NotSupportedException();
    }
}
