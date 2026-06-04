namespace AegisSync.Cli.Tests;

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
            _ => new ThrowingStagedExecutor(),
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
            _ => new ThrowingStagedExecutor(),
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
            var jobStore = new AegisSync.Infrastructure.FileSystemJobStore(jobsRoot, new FakeClock());
            var command = ExecuteCommand.Build(
                new FakePlanReader(EmptyPlan("plan-candidate")),
                jobStore,
                new LocalSyncExecutor(new ThrowingFileSystem(), new ThrowingHashCalculator(), new FakeClock()),
                _ => new ThrowingStagedExecutor(),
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
            }
            finally
            {
                Console.SetOut(originalOut);
            }

            var jobFolder = Assert.Single(Directory.EnumerateDirectories(jobsRoot));
            using var jobJson = System.Text.Json.JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(jobFolder, "job.json")));

            Assert.Equal("Completed", jobJson.RootElement.GetProperty("status").GetString());
            Assert.True(File.Exists(Path.Combine(jobFolder, "current-state.json")));
            Assert.True(File.Exists(Path.Combine(jobFolder, "reports", "report.md")));
            Assert.True(File.Exists(Path.Combine(jobFolder, "reports", "report.json")));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Execute_SafetySkippedAction_MarksJobFailedAndReturnsTwo()
    {
        var root = Path.Combine(Path.GetTempPath(), "AegisSync.Cli.Tests", Guid.NewGuid().ToString("N"));
        var endpointJobs = Path.Combine(root, "endpoint-jobs");
        Directory.CreateDirectory(endpointJobs);
        var jobStore = new SuccessfulJobStore();
        var command = ExecuteCommand.Build(
            new FakePlanReader(SingleActionPlan("plan-candidate")),
            jobStore,
            new LocalSyncExecutor(new ThrowingFileSystem(), new ThrowingHashCalculator(), new FakeClock()),
            _ => new SafetySkippedStagedExecutor(),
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

            var exitCode = await command.Parse(
                [
                    "--plan", "plan.json",
                    "--mode", "staged",
                    "--endpoint-jobs", endpointJobs,
                    "--pairing-key", "local-dev"
                ]).InvokeAsync();

            Assert.Equal(2, exitCode);
            Assert.Equal([JobStatus.Running, JobStatus.Failed], jobStore.StatusTransitions);
            Assert.Contains("Skipped:   1", output.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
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
                Reason = ActionReason.Different,
                ExpectedSizeBytes = 100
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
                Reason = ActionReason.OnlyInLeft,
                ExpectedSizeBytes = 100
            }
        ]
    };

    private static DestinationSpaceScheduler GenerousDestinationSpaceScheduler() =>
        new(new GenerousFileSystem());

    private sealed class FakePlanReader(SyncPlan plan) : ISyncPlanReader
    {
        public Task<SyncPlan> ReadAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(plan);
    }

    private sealed class RecordingJobStore : IJobStore
    {
        public int CreatedJobs { get; private set; }

        public Task<JobHandle> CreateJobAsync(
            SyncPlan plan,
            string? profileId = null,
            string? displayName = null,
            CancellationToken cancellationToken = default)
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
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task WriteReportAsync(
            JobHandle job,
            string reportFileName,
            string content,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class SuccessfulJobStore : IJobStore
    {
        private readonly InMemoryActionEventLog _eventLog = new();

        public SyncPlan? CreatedPlan { get; private set; }
        public string? CreatedRunId { get; private set; }
        public List<JobStatus> StatusTransitions { get; } = [];

        public Task<JobHandle> CreateJobAsync(
            SyncPlan plan,
            string? profileId = null,
            string? displayName = null,
            CancellationToken cancellationToken = default)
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
            throw new NotSupportedException();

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
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task WriteReportAsync(
            JobHandle job,
            string reportFileName,
            string content,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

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

    private sealed class FakeClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    private sealed class ThrowingStagedExecutor : IStagedPlanExecutor
    {
        public Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class SafetySkippedStagedExecutor : IStagedPlanExecutor
    {
        public async Task ExecuteAsync(
            JobHandle job,
            string endpointJobsFolder,
            CancellationToken cancellationToken = default)
        {
            await job.EventLog.AppendAsync(new ActionEvent
            {
                ActionId = "act-0001",
                Timestamp = Now,
                FromState = ActionState.Approved,
                ToState = ActionState.Skipped,
                Message = "Source drifted from plan."
            }, cancellationToken);
        }
    }

    private sealed class ThrowingMarkdownReportWriter : IMarkdownReportWriter
    {
        public string Render(RunReport report) => throw new NotSupportedException();
    }

    private sealed class ThrowingJsonReportWriter : IJsonReportWriter
    {
        public string Render(RunReport report) => throw new NotSupportedException();
    }

    private sealed class NoOpMarkdownReportWriter : IMarkdownReportWriter
    {
        public string Render(RunReport report) => "report";
    }

    private sealed class NoOpJsonReportWriter : IJsonReportWriter
    {
        public string Render(RunReport report) => "{}";
    }

    private sealed class ThrowingHashCalculator : IHashCalculator
    {
        public string AlgorithmName => "TEST";

        public Task<HashOutcome> ComputeAsync(
            string absolutePath,
            CancellationToken cancellationToken = default,
            IProgress<HashProgress>? progress = null) =>
            throw new NotSupportedException();
    }

    private sealed class ThrowingFileSystem : IFileSystem
    {
        public bool FileExists(string absolutePath) => throw new NotSupportedException();
        public bool DirectoryExists(string absolutePath) => throw new NotSupportedException();
        public FileMetadataSnapshot? TryGetMetadata(string absolutePath) => throw new NotSupportedException();
        public Task<CopyOutcome> CopyWithHashAsync(
            string sourcePath,
            string destinationStagingPath,
            CancellationToken cancellationToken = default,
            IProgress<CopyProgress>? progress = null) =>
            throw new NotSupportedException();
        public void Move(string fromPath, string toPath, bool overwrite) => throw new NotSupportedException();
        public void Delete(string absolutePath) => throw new NotSupportedException();
        public void EnsureDirectoryFor(string filePath) => throw new NotSupportedException();
        public void EnsureDirectory(string directoryPath) => throw new NotSupportedException();
        public long? GetAvailableFreeSpace(string anyPathOnVolume) => throw new NotSupportedException();
        public IEnumerable<string> EnumerateFiles(string directory, string searchPattern) =>
            throw new NotSupportedException();
    }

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
        public void Move(string fromPath, string toPath, bool overwrite) => throw new NotSupportedException();
        public void Delete(string absolutePath) => throw new NotSupportedException();
        public void EnsureDirectoryFor(string filePath) => throw new NotSupportedException();
        public void EnsureDirectory(string directoryPath) => throw new NotSupportedException();
        public long? GetAvailableFreeSpace(string anyPathOnVolume) => long.MaxValue;
        public IEnumerable<string> EnumerateFiles(string directory, string searchPattern) =>
            throw new NotSupportedException();
    }
}
