namespace AegisSync.Application;

// Reconstructs job status snapshots from the stored plan and action journal.
public sealed class JobStatusService
{
    private readonly IJobReader _jobStore;

    public JobStatusService(IJobReader jobStore) => _jobStore = jobStore;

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
            try
            {
                var job = await _jobStore.LoadJobAsync(summary.RunId, cancellationToken);
                snapshots.Add(await BuildSnapshotAsync(job, cancellationToken));
            }
            catch (Exception ex) when (IsJobArtifactNotMaterialized(ex))
            {
                // A listed job can still be in the narrow publication window where its
                // folder or marker files are not visible yet. The next status poll can pick it up.
            }
        }

        return snapshots;
    }

    private static bool IsJobArtifactNotMaterialized(Exception ex) =>
        ex is DirectoryNotFoundException or FileNotFoundException;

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
            Status = job.Metadata.Status,
            TotalActions = states.Count,
            Approved = Count(states, ActionState.Approved),
            CopyingToStaging = Count(states, ActionState.CopyingToStaging)
                + Count(states, ActionState.CopiedToStaging),
            DestinationVerifying = Count(states, ActionState.DestinationVerifying),
            Finalizing = Count(states, ActionState.Finalizing),
            Finalized = Count(states, ActionState.Finalized),
            Skipped = Count(states, ActionState.Skipped),
            Failed = Count(states, ActionState.Failed),
            VerificationFailed = Count(states, ActionState.DestinationVerificationFailed),
            IsComplete = states.All(s => IsTerminal(s.State))
        };
    }

    private static int Count(IEnumerable<ActionCurrentState> states, ActionState state) =>
        states.Count(s => s.State == state);

    private static bool IsTerminal(ActionState state) => ActionStates.IsTerminal(state);
}
