namespace AegisSync.Application;

public sealed class OrchestratorStatusQueries(
    IJobStore jobs,
    IJobGroupStore groups,
    IJobAdmissionQueue queue,
    IJobPauseController control,
    IPerformanceHistoryStore historyStore,
    ISyncPlanReader planReader,
    IFileSystem fileSystem,
    IClock clock)
{
    private readonly Dictionary<string, (JobExecutionProgressDto[] Inputs, JobExecutionProgressDto? Output)> _groupProgress =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, SpaceSample> _shareSpace = new(StringComparer.OrdinalIgnoreCase);
    private int _shareProbes;

    public async Task<IReadOnlyList<JobSummaryDto>> ListJobsAsync(CancellationToken ct) =>
        (await jobs.ListJobsAsync(ct)).OrderByDescending(job => job.CreatedAt)
            .Select(job => new JobSummaryDto(job.RunId, job.CreatedAt, job.LastUpdatedAt, job.Status, job.JobFolder,
                job.DisplayName, job.JobDefinitionName, control.IsPaused(job.RunId), job.FailedActions,
                job.VerificationFailedActions)).ToArray();

    public async Task<IReadOnlyList<JobGroupSummaryDto>> ListGroupsAsync(CancellationToken ct)
    {
        var records = await groups.ListAsync(ct);
        var summaries = (await jobs.ListJobsAsync(ct)).ToDictionary(job => job.RunId, StringComparer.Ordinal);
        var results = new List<JobGroupSummaryDto>(records.Count);
        foreach (var group in records.OrderByDescending(record => record.CreatedAt))
            results.Add(await ProjectGroupAsync(group, includeProgress: false, summaries, ct));
        return results;
    }

    public async Task<JobGroupSummaryDto> ReadGroupAsync(string groupId, bool includeProgress, CancellationToken ct) =>
        await ProjectGroupAsync(await groups.LoadAsync(groupId, ct), includeProgress, summaries: null, ct);

    public async Task<JobStatusDto> ReadJobAsync(string runId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var checkpoint = await jobs.ReadProgressAsync(runId, ct);
        if (checkpoint is not null)
        {
            var metadata = await jobs.ReadMetadataAsync(runId, ct);
            return ProjectStatus(metadata, checkpoint.TotalActions, checkpoint.Count,
                checkpoint.ToProgress(now, await LoadHistoryAsync(checkpoint.HistoryKey, ct)), checkpoint.DestinationRoot);
        }

        var job = await jobs.LoadJobAsync(runId, ct);
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, ct);
        var count = new int[Enum.GetValues<ActionState>().Length];
        foreach (var state in states)
            count[(int)state.State]++;
        var progress = await JobExecutionProgressCalculator.CalculateAsync(job, now, states, ct, await LoadHistoryAsync(Key(job), ct));
        return ProjectStatus(job.Metadata, states.Count, state => count[(int)state], progress, job.Plan.RightRoot);
    }

    private JobStatusDto ProjectStatus(
        JobMetadata metadata, int total, Func<ActionState, int> count, JobExecutionProgressDto progress, string destination) =>
        new(metadata.RunId, metadata.Status, metadata.CreatedAt, metadata.LastUpdatedAt,
            total, count(ActionState.Approved), count(ActionState.CopyingToStaging) + count(ActionState.CopiedToStaging),
            count(ActionState.DestinationVerifying), count(ActionState.Finalized), count(ActionState.Skipped),
            count(ActionState.Failed), count(ActionState.DestinationVerificationFailed), control.IsPaused(metadata.RunId),
            control.IsCancelRequested(metadata.RunId), metadata.DisplayName, metadata.ProfileId,
            progress with { IsWritingFinalReports = metadata.PendingCompletion is not null },
            DestinationFreeSpace(destination), count(ActionState.Finalizing), ControlPhase(metadata.RunId, metadata.Status));

    private async Task<JobGroupSummaryDto> ProjectGroupAsync(
        JobGroupRecord group, bool includeProgress, IReadOnlyDictionary<string, JobSummary>? summaries, CancellationToken ct)
    {
        var children = new List<JobGroupChildDto>(group.Children.Count);
        var snapshots = new List<JobExecutionProgressDto>(group.Children.Count);
        string? displayName = null;
        string? jobDefinitionName = null;
        var now = clock.UtcNow;
        foreach (var child in group.Children)
        {
            JobStatus status = JobStatus.Created;
            string? folder = null;
            DateTimeOffset? updated = null;
            var failed = 0;
            var verifyFailed = 0;
            try
            {
                if (summaries?.TryGetValue(child.RunId, out var summary) == true)
                {
                    status = summary.Status;
                    folder = summary.JobFolder;
                    updated = summary.LastUpdatedAt;
                    failed = summary.FailedActions;
                    verifyFailed = summary.VerificationFailedActions;
                    displayName ??= summary.DisplayName;
                    jobDefinitionName ??= summary.JobDefinitionName;
                }
                else
                {
                    var checkpoint = await jobs.ReadProgressAsync(child.RunId, ct);
                    var job = checkpoint is null ? await jobs.LoadJobAsync(child.RunId, ct) : null;
                    var metadata = job?.Metadata ?? await jobs.ReadMetadataAsync(child.RunId, ct);
                    status = metadata.Status;
                    folder = checkpoint?.JobFolder ?? job?.JobFolder;
                    updated = metadata.LastUpdatedAt;
                    failed = metadata.FailedActions;
                    verifyFailed = metadata.VerificationFailedActions;
                    displayName ??= metadata.DisplayName;
                    jobDefinitionName ??= metadata.ProfileId;
                    if (includeProgress)
                    {
                        if (checkpoint is not null)
                            snapshots.Add(checkpoint.ToProgress(now, await LoadHistoryAsync(checkpoint.HistoryKey, ct))
                                with { IsWritingFinalReports = metadata.PendingCompletion is not null });
                        else
                            snapshots.Add(await JobExecutionProgressCalculator.CalculateAsync(job!, now,
                                cancellationToken: ct, history: await LoadHistoryAsync(Key(job!), ct)));
                    }
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                if (queue.HasFailedSubmission(child.RunId))
                    status = JobStatus.Failed;
                else if (includeProgress && await ReadQueuedProgressAsync(child, now, ct) is { } queued)
                    snapshots.Add(queued);
            }
            children.Add(new(child.RunId, child.PlanPath, child.FolderPairId, child.DisplayName, status, folder, updated,
                control.IsPaused(child.RunId), failed, verifyFailed, ControlPhase(child.RunId, status)));
        }

        var active = children.Where(child => !JobStatuses.IsTerminal(child.Status)).ToArray();
        var allPaused = active.Length > 0 && active.All(child => child.IsPaused);
        var phase = new[] { "Cancelling", "Pausing", "Resuming" }
            .FirstOrDefault(candidate => active.Any(child => child.ControlPhase == candidate));
        if (phase is null && allPaused)
            phase = "Paused";
        return new(group.GroupId, group.CreatedAt,
            children.Where(child => child.LastUpdatedAt is not null).Select(child => child.LastUpdatedAt)
                .DefaultIfEmpty(group.LastUpdatedAt).Max(),
            JobGroupStatus.Aggregate(children.Select(child => child.Status)), group.GroupFolder, children,
            displayName, jobDefinitionName, includeProgress ? Aggregate(group.GroupId, snapshots) : null,
            allPaused, phase);
    }

    private JobExecutionProgressDto? Aggregate(string groupId, List<JobExecutionProgressDto> snapshots)
    {
        lock (_groupProgress)
        {
            if (_groupProgress.TryGetValue(groupId, out var cached) && snapshots.SequenceEqual(cached.Inputs))
                return cached.Output;
            if (_groupProgress.Count >= 128 && cached.Inputs is null)
                _groupProgress.Clear();
            var progress = JobExecutionProgressAggregator.Aggregate(snapshots);
            _groupProgress[groupId] = (snapshots.ToArray(), progress);
            return progress;
        }
    }

    private async Task<JobExecutionProgressDto?> ReadQueuedProgressAsync(
        JobGroupChildRecord child, DateTimeOffset now, CancellationToken ct)
    {
        if (child.QueuedProgress is { } queued)
            return queued.ToProgress(now, await LoadHistoryAsync(queued.HistoryKey, ct));
        try
        {
            var plan = await planReader.ReadAsync(child.PlanPath, ct);
            var key = PerformanceHistoryKeyBuilder.TryBuild(plan, child.JobDefinitionName, child.FolderPairId);
            return JobExecutionProgressCalculator.FromPendingPlan(plan, await LoadHistoryAsync(key, ct));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            // A missing retained plan is reported by the Review query.
            return null;
        }
    }

    private static PerformanceHistoryKey? Key(JobHandle job) =>
        PerformanceHistoryKeyBuilder.TryBuild(job.Plan, job.Metadata.ProfileId,
            job.Metadata.FolderPairId, job.Metadata.ExecutionDispatchProof?.ExecutorKind);

    private async Task<PerformanceHistoryRecord?> LoadHistoryAsync(PerformanceHistoryKey? key, CancellationToken ct)
    {
        if (key is null)
            return null;
        try { return await historyStore.TryLoadAsync(key, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
    }

    private string? ControlPhase(string runId, JobStatus status) =>
        JobStatuses.IsTerminal(status) ? null : control.ControlPhase(runId);

    private IReadOnlyList<DestinationVolumeFreeSpaceDto> DestinationFreeSpace(string destination)
    {
        if (string.IsNullOrWhiteSpace(destination))
            return [];

        var volume = Path.GetPathRoot(destination);
        var label = string.IsNullOrWhiteSpace(volume) ? destination : volume;
        if (!label.StartsWith(@"\\", StringComparison.Ordinal))
            return [new(label, ProbeFreeSpace(destination))];

        lock (_shareSpace)
        {
            _shareSpace.TryGetValue(label, out var saved);
            if (_shareProbes < 2 && (saved is null || !saved.InFlight && clock.UtcNow >= saved.NextProbe))
            {
                if (_shareSpace.Count >= 128 && saved is null)
                    _shareSpace.Clear();
                _shareSpace[label] = new(saved?.Bytes, DateTimeOffset.MaxValue, InFlight: true);
                _shareProbes++;
                _ = Task.Run(() =>
                {
                    long? bytes = null;
                    try { bytes = ProbeFreeSpace(destination); }
                    finally
                    {
                        lock (_shareSpace)
                        {
                            _shareProbes--;
                            _shareSpace[label] = new(bytes, clock.UtcNow.AddSeconds(30), InFlight: false);
                        }
                    }
                });
            }
            return [new(label, saved?.Bytes)];
        }
    }

    private long? ProbeFreeSpace(string destination)
    {
        try { return fileSystem.GetAvailableFreeSpace(destination); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
    }

    private sealed record SpaceSample(long? Bytes, DateTimeOffset NextProbe, bool InFlight);
}
