namespace AegisSync.Application;

// Publication can follow a long wait for another endpoint. Recheck the current permission
// at the last point before each new delivery. Observing an existing request needs no permission.
public sealed class EndpointPublicationGuard
{
    private readonly JobMetadata _job;
    private readonly IClock _clock;
    private readonly IJobPauseController? _control;

    internal EndpointPublicationGuard(JobMetadata job, IClock clock, IJobPauseController? control)
    {
        _job = job;
        _clock = clock;
        _control = control;
    }

    public int RecoveryHours => _job.RecoveryHours;
    public WaitLimits Waits => _job.Waits;

    internal bool Expired => (_job.OrchestratorExecutionInterrupted || _job.InterruptedAt.HasValue) &&
        RecoveryWindow.Closed(_job, _control?.CurrentIntent(_job.RunId), _clock.UtcNow);

    public void RequireOpen()
    {
        if (_control?.CurrentIntent(_job.RunId) is { } intent &&
            (intent.Mode != JobControlMode.Resume || !intent.Acknowledged))
            throw new EndpointWorkStillRunningException(intent.Phase ?? "Operator control is pending.");
        if (Expired)
            throw new EndpointWorkStillRunningException("Recovery expired before dispatch. Waiting for endpoint settlement.");
    }
}
