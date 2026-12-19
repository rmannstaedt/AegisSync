namespace AegisSync.Presentation;

// Defines the lifecycle states for named job.
public enum NamedJobStatus
{
    New,
    Preparing,
    Running,
    Paused,
    Cancelled,
    Succeeded,
    Failed,
    Verifying,
    Unverified
}
