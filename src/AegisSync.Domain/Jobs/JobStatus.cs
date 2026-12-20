namespace AegisSync.Domain;

// SR-JOB-004: jobs carry an explicit lifecycle marker so orchestrator recovery can identify
// non-terminal jobs without inferring from the event log alone. Created -> Running -> terminal.
//   Created   — job folder exists; executor has not been invoked yet.
//   Running   — executor is in flight, OR the orchestrator died mid-execute and the job is now a
//               recovery candidate.
//   Completed — executor finished with only successful or user-ignored action outcomes.
//   Failed    — executor finished, but one or more actions failed or were safety-skipped.
public enum JobStatus
{
    Created,
    Running,
    Completed,
    Failed,
    // User cancelled the job via the control channel. Terminal — recovery does not re-run
    // cancelled jobs.
    Cancelled,
    // All writers have stopped but required completion evidence is missing or contradictory.
    Unverified
}

// Identifies the lifecycle states after which the job no longer accepts execution controls.
public static class JobStatuses
{
    public static bool IsTerminal(JobStatus status) =>
        status is JobStatus.Completed or JobStatus.Failed or JobStatus.Cancelled or JobStatus.Unverified;
}
