namespace AegisSync.Domain;

// SR-JOB-004: jobs carry an explicit lifecycle marker so master-host recovery can identify
// non-terminal jobs without inferring from the event log alone. Created → Running → Completed.
//   Created   — job folder exists; executor has not been invoked yet.
//   Running   — executor is in flight, OR the master died mid-execute and the job is now a
//               recovery candidate.
//   Completed — executor finished normally. Individual action outcomes (success / failure /
//               skipped) are read from the event log; "Completed" carries no per-action verdict.
public enum JobStatus
{
    Created,
    Running,
    Completed,
    // Phase 8: user cancelled the job via the control channel. Terminal — recovery
    // does not re-run cancelled jobs.
    Cancelled
}

public static class JobStatuses
{
    public static bool IsTerminal(JobStatus status) =>
        status is JobStatus.Completed or JobStatus.Cancelled;
}
