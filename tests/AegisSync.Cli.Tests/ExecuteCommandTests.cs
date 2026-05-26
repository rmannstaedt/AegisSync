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
            new SuspiciousBatchPlanSafetyGuard());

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

    private sealed class ThrowingMarkdownReportWriter : IMarkdownReportWriter
    {
        public string Render(RunReport report) => throw new NotSupportedException();
    }

    private sealed class ThrowingJsonReportWriter : IJsonReportWriter
    {
        public string Render(RunReport report) => throw new NotSupportedException();
    }

    private sealed class ThrowingHashCalculator : IHashCalculator
    {
        public string AlgorithmName => "TEST";

        public Task<HashOutcome> ComputeAsync(string absolutePath, CancellationToken cancellationToken = default) =>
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
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public void Move(string fromPath, string toPath, bool overwrite) => throw new NotSupportedException();
        public void Delete(string absolutePath) => throw new NotSupportedException();
        public void EnsureDirectoryFor(string filePath) => throw new NotSupportedException();
        public void EnsureDirectory(string directoryPath) => throw new NotSupportedException();
        public long? GetAvailableFreeSpace(string anyPathOnVolume) => throw new NotSupportedException();
        public IEnumerable<string> EnumerateFiles(string directory, string searchPattern) =>
            throw new NotSupportedException();
    }
}
