namespace AegisSync.Application;

// Rejects a control request when the target has reached a terminal state.
public sealed class JobControlTerminalException(JobStatus? status = null) : InvalidOperationException
{
    public JobStatus? Status { get; } = status;
}

// Applies operator intent to a run or its committed nonterminal children.
public sealed class OrchestratorControlService(IJobReader jobs, IJobGroupStore groups, IJobPauseController control)
{
    public async Task<JobControlResult> RequestAsync(string runId, JobControlMode mode, CancellationToken ct)
    {
        var metadata = await jobs.ReadMetadataAsync(runId, ct);
        if (JobStatuses.IsTerminal(metadata.Status) || metadata.PendingCompletion is not null)
            throw new JobControlTerminalException(metadata.Status);

        return Apply(runId, [runId], mode, group: false);
    }

    public async Task<JobControlResult> RequestGroupAsync(string groupId, JobControlMode mode, CancellationToken ct)
    {
        var group = await groups.LoadAsync(groupId, ct);
        var targets = new List<string>(group.Children.Count);
        foreach (var child in group.Children)
        {
            try
            {
                var metadata = await jobs.ReadMetadataAsync(child.RunId, ct);
                if (JobStatuses.IsTerminal(metadata.Status) || metadata.PendingCompletion is not null)
                    continue;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                if (await groups.ReadFailureAsync(child.RunId, ct) is not null)
                    continue;
                // A queued child must observe the same command when the Orchestrator claims it.
            }
            targets.Add(child.RunId);
        }
        if (targets.Count == 0)
            throw new JobControlTerminalException();

        return Apply(groupId, targets, mode, group: true);
    }

    private JobControlResult Apply(string id, IReadOnlyList<string> targets, JobControlMode mode, bool group)
    {
        var effects = control.ApplyGroup(targets, mode);
        var cancelled = effects.Count(effect => effect.Mode == JobControlMode.Cancel);
        var outcome = cancelled > 0
            ? cancelled == effects.Count ? "cancel-requested" : "control-partially-applied"
            : mode switch
            {
                JobControlMode.Pause => effects.Any(effect => !effect.Acknowledged) ? "pause-requested" : "paused",
                JobControlMode.Resume => effects.Any(effect => !effect.Acknowledged) ? "resume-requested" : "resumed",
                _ => throw new ArgumentOutOfRangeException(nameof(mode))
            };
        return new(id, group ? "group-" + outcome : outcome,
            effects.All(effect => effect.Mode == JobControlMode.Pause), cancelled > 0, effects);
    }
}
