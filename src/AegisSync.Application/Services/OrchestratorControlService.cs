namespace AegisSync.Application;

public sealed class JobControlTerminalException(JobStatus? status = null) : InvalidOperationException
{
    public JobStatus? Status { get; } = status;
}

public sealed class OrchestratorControlService(IJobStore jobs, IJobGroupStore groups, IJobPauseController control)
{
    public async Task<JobControlResult> RequestAsync(string runId, JobControlMode mode, CancellationToken ct)
    {
        var metadata = await jobs.ReadMetadataAsync(runId, ct);
        if (JobStatuses.IsTerminal(metadata.Status))
            throw new JobControlTerminalException(metadata.Status);

        switch (mode)
        {
            case JobControlMode.Pause: control.Pause(runId); break;
            case JobControlMode.Resume: control.Resume(runId); break;
            case JobControlMode.Cancel: control.RequestCancel(runId); break;
            default: throw new ArgumentOutOfRangeException(nameof(mode));
        }
        return new(runId, Outcome(mode, [runId]), control.IsPaused(runId), control.IsCancelRequested(runId));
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
                if (JobStatuses.IsTerminal(metadata.Status))
                    continue;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // A queued child must observe the same command when the Orchestrator claims it.
            }
            targets.Add(child.RunId);
        }
        if (targets.Count == 0)
            throw new JobControlTerminalException();

        control.ApplyGroup(targets, mode);
        return new(groupId, "group-" + Outcome(mode, targets),
            targets.All(control.IsPaused), targets.Any(control.IsCancelRequested));
    }

    private string Outcome(JobControlMode mode, IReadOnlyList<string> targets) => mode switch
    {
        JobControlMode.Cancel => "cancel-requested",
        JobControlMode.Pause => targets.Any(runId => control.ControlPhase(runId) == "Pausing") ? "pause-requested" : "paused",
        JobControlMode.Resume => targets.Any(runId => control.ControlPhase(runId) == "Resuming") ? "resume-requested" : "resumed",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };
}
