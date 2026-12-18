namespace AegisSync.Cli.Tests;

// Verifies current topology command behavior against its callers' expectations.
public sealed class CurrentTopologyCommandTests
{
    [Fact]
    public void CliProgramDoesNotRegisterRemovedCompatibilityCommands()
    {
        var program = ReadRepoFile("src/AegisSync.Cli/Program.cs");

        Assert.DoesNotContain("Mas" + "terCommand.Build", program, StringComparison.Ordinal);
        Assert.DoesNotContain("OrchestratorCommand.Build", program, StringComparison.Ordinal);
        Assert.DoesNotContain("EndpointCommand.Build", program, StringComparison.Ordinal);
        Assert.DoesNotContain("Mas" + "terStagingService", program, StringComparison.Ordinal);
        Assert.DoesNotContain("Staged" + "TransferExecutor", program, StringComparison.Ordinal);
    }

    [Fact]
    public void ExecuteCommandOnlyAcceptsLocalMode()
    {
        var command = ExecuteCommand.Build(
            new ThrowingPlanReader(),
            new ThrowingJobStore(),
            new LocalSyncExecutor(new ThrowingFileSystem(), new ThrowingHashCalculator(), new FixedClock()),
            new ReportBuilder(new FixedClock()),
            new ThrowingMarkdownReportWriter(),
            new ThrowingJsonReportWriter(),
            new SuspiciousBatchPlanSafetyGuard(),
            new DestinationSpaceScheduler(new ThrowingFileSystem()));

        Assert.DoesNotContain(command.Options, o => o.Name == "--endpoint-" + "jobs");
        Assert.DoesNotContain(command.Options, o => o.Name == "--pairing-key");
    }

    [Fact]
    public void SubmitCommandDoesNotExposeRemovedCompatibilityAliases()
    {
        var command = SubmitCommand.Build(
            new ThrowingPlanReader(),
            new SuspiciousBatchPlanSafetyGuard());

        Assert.Contains(command.Options, o => o.Name == "--submit-folder");
        Assert.DoesNotContain(command.Options, o => o.Name == "--" + "mas" + "ter-folder");
        Assert.DoesNotContain(command.Options, o => o.Name == "--endpoint-" + "jobs");
    }

    private static string ReadRepoFile(string relativePath)
    {
        var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar);
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, normalized);
            if (File.Exists(path))
                return File.ReadAllText(path);
        }

        throw new FileNotFoundException($"Could not locate repository file '{relativePath}'.");
    }

    // Makes plan reader calls fail to detect unexpected use or exercise the failure boundary.
    private sealed class ThrowingPlanReader : ISyncPlanReader
    {
        public Task<SyncPlan> ReadAsync(string path, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    // Makes job store calls fail to detect unexpected use or exercise the failure boundary.
    private sealed class ThrowingJobStore : IJobExecutionStore
    {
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
            JobRecoveryContext? recovery = null) =>
            throw new NotSupportedException();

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

    // Provides predictable clock values so assertions can depend on stable evidence.
    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 6, 4, 12, 0, 0, TimeSpan.Zero);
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
        public long? GetAvailableFreeSpace(string anyPathOnVolume) => throw new NotSupportedException();
        public IEnumerable<string> EnumerateFiles(string directory, string searchPattern) =>
            throw new NotSupportedException();
    }
}
