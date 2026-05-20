namespace AegisSync.Application;

public sealed class JobStatusService
{
    private readonly IJobStore _jobStore;

    public JobStatusService(IJobStore jobStore) => _jobStore = jobStore;

    public async Task<IReadOnlyList<JobStatusSnapshot>> GetSnapshotsAsync(
        string? runId = null,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(runId))
        {
            var job = await _jobStore.LoadJobAsync(runId, cancellationToken);
            return [await BuildSnapshotAsync(job, cancellationToken)];
        }

        var summaries = await _jobStore.ListJobsAsync(cancellationToken);
        var snapshots = new List<JobStatusSnapshot>(summaries.Count);

        foreach (var summary in summaries.OrderByDescending(s => s.CreatedAt))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var job = await _jobStore.LoadJobAsync(summary.RunId, cancellationToken);
            snapshots.Add(await BuildSnapshotAsync(job, cancellationToken));
        }

        return snapshots;
    }

    private static async Task<JobStatusSnapshot> BuildSnapshotAsync(
        JobHandle job,
        CancellationToken cancellationToken)
    {
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, cancellationToken);

        return new JobStatusSnapshot
        {
            RunId = job.RunId,
            CreatedAt = job.Metadata.CreatedAt,
            JobFolder = job.JobFolder,
            TotalActions = states.Count,
            Approved = Count(states, ActionState.Approved),
            CopyingToStaging = Count(states, ActionState.CopyingToStaging)
                + Count(states, ActionState.CopiedToStaging),
            DestinationVerifying = Count(states, ActionState.DestinationVerifying),
            Finalized = Count(states, ActionState.Finalized),
            Skipped = Count(states, ActionState.Skipped),
            Failed = Count(states, ActionState.Failed),
            VerificationFailed = Count(states, ActionState.DestinationVerificationFailed),
            IsComplete = states.All(s => IsTerminal(s.State))
        };
    }

    private static int Count(IEnumerable<ActionCurrentState> states, ActionState state) =>
        states.Count(s => s.State == state);

    private static bool IsTerminal(ActionState state) =>
        state is ActionState.Finalized
            or ActionState.Skipped
            or ActionState.Failed
            or ActionState.DestinationVerificationFailed;
}
