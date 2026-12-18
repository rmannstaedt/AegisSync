namespace AegisSync.Application;

// Projects durable job outcomes and progress for the control surface without owning execution.
public sealed class OrchestratorStatusQueries(
    IJobReader jobs,
    IJobGroupStore groups,
    IJobAdmissionQueue queue,
    IJobPauseController control,
    IPerformanceHistoryStore historyStore,
    IFileSystem fileSystem,
    IClock clock,
    JobProgressRepairQueue? progressRepairs = null,
    EndpointFileWaits? fileWaits = null,
    EndpointObservations? observations = null)
{
    private readonly Dictionary<string, (JobExecutionProgressDto[] Inputs, JobExecutionProgressDto? Output)> _groupProgress =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, SpaceSample> _shareSpace = new(StringComparer.OrdinalIgnoreCase);
    private int _shareProbes;

    public async Task<IReadOnlyList<JobSummaryDto>> ListJobsAsync(CancellationToken ct)
    {
        var results = (await jobs.ListJobsAsync(ct)).ToDictionary(job => job.RunId, job =>
            new JobSummaryDto(job.RunId, job.CreatedAt, job.LastUpdatedAt, job.Status, job.JobFolder,
                job.DisplayName, job.JobDefinitionName, control.IsPaused(job.RunId), job.FailedActions,
                job.VerificationFailedActions, job.JobDefinitionId, Observation(job.RunId, job.Status)), StringComparer.Ordinal);
        foreach (var failure in await groups.ListFailuresAsync(ct))
            results.TryAdd(failure.RunId, new(failure.RunId, failure.FailedAt, failure.FailedAt, JobStatus.Failed,
                string.Empty, failure.DisplayName, failure.Definition, JobDefinitionId: failure.DefinitionId));
        return results.Values.OrderByDescending(job => job.CreatedAt).ToArray();
    }

    public async Task<IReadOnlyList<JobGroupSummaryDto>> ListGroupsAsync(CancellationToken ct)
    {
        var records = await groups.ListAsync(ct);
        var summaries = (await jobs.ListJobsAsync(ct)).ToDictionary(job => job.RunId, StringComparer.Ordinal);
        var results = new List<JobGroupSummaryDto>(records.Count);
        foreach (var group in records.Where(record => !record.IsSingleSubmission)
                     .OrderByDescending(record => record.CreatedAt))
            results.Add(await ProjectGroupAsync(group, includeProgress: false, summaries, ct));
        return results;
    }

    public async Task<JobGroupSummaryDto> ReadGroupAsync(string groupId, bool includeProgress, CancellationToken ct) =>
        await ProjectGroupAsync(await groups.LoadAsync(groupId, ct), includeProgress, summaries: null, ct);

    public async Task<JobStatusDto> ReadJobAsync(string runId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        JobMetadata metadata;
        try { metadata = await jobs.ReadMetadataAsync(runId, ct); }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
        {
            if (await groups.ReadFailureAsync(runId, ct) is not { } failure)
                throw;
            return new(runId, JobStatus.Failed, failure.FailedAt, failure.FailedAt, 0, 0, 0, 0, 0, 0, 0, 0,
                false, false, failure.DisplayName, failure.Definition, JobDefinitionId: failure.DefinitionId,
                SubmissionFailure: failure.Message);
        }
        var checkpoint = await jobs.ReadProgressAsync(runId, ct);
        var progress = await ProjectProgressAsync(metadata, checkpoint, now, ct);
        if (JobStatuses.IsTerminal(metadata.Status))
        {
            // Only the published decision owns terminal counts. A checkpoint may
            // still describe an earlier phase of this run, even after restart.
            var summary = metadata.CompletionSummary;
            return ProjectStatus(metadata, summary?.Planned ?? metadata.PlannedActions, state => state switch
            {
                ActionState.Finalized => summary?.Finalized ?? checkpoint?.Count(state) ?? 0,
                ActionState.Skipped => summary?.Skipped ?? checkpoint?.Count(state) ?? 0,
                ActionState.Failed => summary?.Failed ?? metadata.FailedActions,
                ActionState.DestinationVerificationFailed => summary?.VerificationFailed ?? metadata.VerificationFailedActions,
                _ => 0
            }, progress, checkpoint?.DestinationRoots);
        }
        if (checkpoint is not null)
            return ProjectStatus(metadata, checkpoint.TotalActions, checkpoint.Count, progress, checkpoint.DestinationRoots);

        return ProjectStatus(metadata, metadata.PlannedActions, state => state switch
        {
            ActionState.Failed => metadata.FailedActions,
            ActionState.DestinationVerificationFailed => metadata.VerificationFailedActions,
            _ => 0
        }, progress, destination: null);
    }

    private async Task<JobExecutionProgressDto?> ProjectProgressAsync(JobMetadata metadata,
        JobProgressCheckpoint? checkpoint, DateTimeOffset now, CancellationToken ct)
    {
        var wait = fileWaits?.For(metadata);
        var writing = metadata.PendingCompletion is not null;
        if (checkpoint?.Matches(metadata) != true)
        {
            RequestProgressRepair(metadata);
            return JobExecutionProgressDto.Notice(wait, writing);
        }
        return checkpoint.ToProgress(now, await LoadHistoryAsync(checkpoint.HistoryKey, ct)) with
        {
            IsWritingFinalReports = writing, FileWait = wait
        };
    }

    private JobStatusDto ProjectStatus(
        JobMetadata metadata, int total, Func<ActionState, int> count, JobExecutionProgressDto? progress, string[]? destination) =>
        new(metadata.RunId, metadata.Status, metadata.CreatedAt, metadata.LastUpdatedAt,
            total, count(ActionState.Approved), count(ActionState.CopyingToStaging) + count(ActionState.CopiedToStaging),
            count(ActionState.DestinationVerifying), count(ActionState.Finalized), count(ActionState.Skipped),
            count(ActionState.Failed), count(ActionState.DestinationVerificationFailed), control.IsPaused(metadata.RunId),
            control.IsCancelRequested(metadata.RunId), metadata.DisplayName, metadata.ProfileId,
            progress,
            (destination ?? []).DistinctBy(path => Path.GetPathRoot(path), StringComparer.OrdinalIgnoreCase)
            .SelectMany(DestinationFreeSpace).ToArray(), count(ActionState.Finalizing), ControlPhase(metadata.RunId, metadata.Status),
            metadata.JobDefinitionId, FolderPairId: metadata.FolderPairId,
            EndpointObservation: Observation(metadata.RunId, metadata.Status));

    private EndpointObservationDto? Observation(string runId, JobStatus status) =>
        observations?.For(runId, status, control.IsPaused(runId), clock.UtcNow);

    private async Task<JobGroupSummaryDto> ProjectGroupAsync(
        JobGroupRecord group, bool includeProgress, IReadOnlyDictionary<string, JobSummary>? summaries, CancellationToken ct)
    {
        var children = new List<JobGroupChildDto>(group.Children.Count);
        var snapshots = new List<JobExecutionProgressDto>(group.Children.Count);
        string? displayName = null;
        string? jobDefinitionName = null;
        var progressUnavailable = false;
        var now = clock.UtcNow;
        foreach (var child in group.Children)
        {
            JobStatus status = JobStatus.Created;
            string? submissionFailure = null;
            string? folder = null;
            DateTimeOffset? updated = null;
            var failed = 0;
            var verifyFailed = 0;
            // A worker publishes the job before removing its claim. Sample in that order's reverse
            // so a handoff between reads cannot briefly mark the child as failed.
            var pending = summaries?.ContainsKey(child.RunId) != true && queue.HasPendingSubmission(child.RunId);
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
                    var metadata = await jobs.ReadMetadataAsync(child.RunId, ct);
                    status = metadata.Status;
                    folder = checkpoint?.JobFolder;
                    updated = metadata.LastUpdatedAt;
                    failed = metadata.FailedActions;
                    verifyFailed = metadata.VerificationFailedActions;
                    displayName ??= metadata.DisplayName;
                    jobDefinitionName ??= metadata.ProfileId;
                    if (includeProgress)
                    {
                        var progress = await ProjectProgressAsync(metadata, checkpoint, now, ct);
                        if (progress is not null)
                            snapshots.Add(progress);
                        progressUnavailable |= progress is null || progress.IsTelemetryUnavailable;
                    }
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                var failure = await groups.ReadFailureAsync(child.RunId, ct);
                if (failure is not null || queue.HasFailedSubmission(child.RunId) || !pending)
                {
                    status = JobStatus.Failed;
                    updated = failure?.FailedAt;
                    submissionFailure = failure?.Message ?? "No active submission or job was found for this child.";
                    displayName ??= child.JobName;
                    jobDefinitionName ??= child.JobDefinitionName;
                }
                else if (includeProgress)
                {
                    if (child.QueuedProgress is { } queued)
                        snapshots.Add(queued.ToProgress(now, await LoadHistoryAsync(queued.HistoryKey, ct)));
                    else
                        progressUnavailable = true;
                }
            }
            children.Add(new(child.RunId, child.PlanPath, child.FolderPairId, child.DisplayName, status, folder, updated,
                control.IsPaused(child.RunId), failed, verifyFailed, ControlPhase(child.RunId, status), submissionFailure,
                Observation(child.RunId, status)));
        }

        var active = children.Where(child => !JobStatuses.IsTerminal(child.Status)).ToArray();
        var allPaused = active.Length > 0 && active.All(child => child.IsPaused);
        var phase = new[] { "Cancelling", "Pausing", "Resuming" }
            .FirstOrDefault(candidate => active.Any(child => child.ControlPhase == candidate));
        if (phase is null && allPaused)
            phase = "Paused";
        var definitionIds = group.Children.Select(child => child.JobDefinitionId).Distinct(StringComparer.Ordinal).Take(2).ToArray();
        return new(group.GroupId, group.CreatedAt,
            children.Where(child => child.LastUpdatedAt is not null).Select(child => child.LastUpdatedAt)
                .DefaultIfEmpty(group.LastUpdatedAt).Max(),
            JobGroupStatus.Aggregate(children.Select(child => child.Status)), group.GroupFolder, children,
            displayName, jobDefinitionName, !includeProgress ? null : progressUnavailable
                ? JobExecutionProgressDto.Notice(EndpointFileWaits.Combine(snapshots.Select(s => s.FileWait)),
                    snapshots.Any(s => s.IsWritingFinalReports))
                : Aggregate(group.GroupId, snapshots),
            allPaused, phase, definitionIds.Length == 1 ? definitionIds[0] : null,
            EndpointObservations.Combine(active.Select(c => c.EndpointObservation)));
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

    private void RequestProgressRepair(JobMetadata metadata)
    {
        if (metadata.Owner == JobOwner.Orchestrator)
            progressRepairs?.Request(metadata.RunId);
    }

    private async Task<PerformanceHistoryRecord?> LoadHistoryAsync(PerformanceHistoryKey? key, CancellationToken ct)
    {
        if (key is null || !PerformanceHistoryPolicy.CanUseForHistory(key))
            return null;
        try { return await historyStore.TryLoadAsync(key, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
    }

    private string? ControlPhase(string runId, JobStatus status) =>
        JobStatuses.IsTerminal(status) ? null : control.ControlPhase(runId);

    private IReadOnlyList<DestinationVolumeFreeSpaceDto> DestinationFreeSpace(string? destination)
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

    // Keeps space sample information together while orchestrator status queries processes it.
    private sealed record SpaceSample(long? Bytes, DateTimeOffset NextProbe, bool InFlight);
}
