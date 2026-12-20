namespace AegisSync.Application.Tests;

// Verifies job status service behavior against its callers' expectations.
public sealed class JobStatusServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 19, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetSnapshotsAsync_ReplaysEventLogIntoStatusCounts()
    {
        var log = new FakeActionEventLog();
        await log.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = Now,
            FromState = ActionState.Approved,
            ToState = ActionState.Finalized
        });
        await log.AppendAsync(new ActionEvent
        {
            ActionId = "act-0002",
            Timestamp = Now,
            FromState = ActionState.Approved,
            ToState = ActionState.DestinationVerifying
        });
        await log.AppendAsync(new ActionEvent
        {
            ActionId = "act-0003",
            Timestamp = Now,
            FromState = ActionState.DestinationVerifying,
            ToState = ActionState.Finalizing
        });

        var store = new SingleJobStore(new JobHandle
        {
            RunId = "run-1",
            JobFolder = @"C:\jobs\run-1",
            Metadata = new JobMetadata { RunId = "run-1", CreatedAt = Now },
            Plan = new SyncPlan
            {
                RunIdCandidate = "run-1",
                Actions =
                [
                    Action("act-0001"),
                    Action("act-0002"),
                    Action("act-0003")
                ]
            },
            EventLog = log
        });

        var snapshots = await new JobStatusService(store).GetSnapshotsAsync();

        var snapshot = Assert.Single(snapshots);
        Assert.Equal(3, snapshot.TotalActions);
        Assert.Equal(1, snapshot.Finalized);
        Assert.Equal(1, snapshot.DestinationVerifying);
        Assert.Equal(1, snapshot.Finalizing);
        Assert.False(snapshot.IsComplete);
    }

    [Fact]
    public async Task GetSnapshotsAsync_SkipsListedJobWhoseArtifactsAreNotMaterializedYet()
    {
        var store = new NotMaterializedJobStore();

        var snapshots = await new JobStatusService(store).GetSnapshotsAsync();

        Assert.Empty(snapshots);
    }

    private static SyncAction Action(string id) => new()
    {
        ActionId = id,
        RelativePath = RelativeFilePath.Parse($"{id}.txt"),
        Type = SyncActionType.CopyNew,
        Reason = ActionReason.MissingRight
    };

    // Supplies single job store state for job status service.
    private sealed class SingleJobStore(JobHandle job) : IJobReader
    {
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
            Task.FromResult(job);

        public Task<IReadOnlyList<JobSummary>> ListJobsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JobSummary>>(
                [new JobSummary(job.RunId, job.Metadata.CreatedAt, job.JobFolder, job.Metadata.Status)]);

        public Task<IReadOnlyList<JobSummary>> ListNonTerminalJobsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JobSummary>>(
                job.Metadata.Status == JobStatus.Completed
                    ? []
                    : [new JobSummary(job.RunId, job.Metadata.CreatedAt, job.JobFolder, job.Metadata.Status)]);

        public Task UpdateStatusAsync(JobHandle job, JobStatus status, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task UpdateExecutionDispatchProofAsync(
            JobHandle job,
            JobExecutionDispatchProof proof,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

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

    // Supplies not materialized job store state for job status service.
    private sealed class NotMaterializedJobStore : IJobReader
    {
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
            throw new FileNotFoundException("job.json is not materialized yet.");

        public Task<IReadOnlyList<JobSummary>> ListJobsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JobSummary>>(
                [new JobSummary("run-not-ready", Now, @"C:\jobs\run-not-ready", JobStatus.Created)]);

        public Task<IReadOnlyList<JobSummary>> ListNonTerminalJobsAsync(CancellationToken cancellationToken = default) =>
            ListJobsAsync(cancellationToken);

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
}
