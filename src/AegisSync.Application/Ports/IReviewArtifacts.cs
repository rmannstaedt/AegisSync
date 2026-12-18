namespace AegisSync.Application;

// A process ID can be reused. A desktop instance identifies the process and its creation time.
public sealed record ReviewDesktop(int ProcessId, long StartedUtcTicks, Guid Instance)
{
    public const string Header = "X-AegisSync-Desktop";
}

// Only a committed receipt ends Review through Run. A staged request can still be retried.
public sealed record ReviewLease(ReviewDesktop Desktop, string? AdmissionId = null, string? Closed = null, string? RootTaskId = null)
{
    public const string Accepted = "Run accepted";
    public const string Exited = "Desktop exited";
    public const string Discarded = "Review closed";
    public const string LegacyDiscarded = "Legacy Review discarded by operator";

    public bool IsDiscarded() => Closed is Exited or Discarded;
}

// Record exact files at creation. Unknown objects and replacements are never ours to reclaim.
public interface IReviewArtifacts
{
    void Register(string path, string? taskId);
    string? ReviewTask(string planPath);
    void Reclaim(IReadOnlySet<string> tasks, IReadOnlySet<string> protectedPlans, CancellationToken ct);
    void LogClosure(string taskId, string reason, DateTimeOffset at);
}

// Lack of access to the process is inconclusive. Only a confirmed exit allows abandonment.
public interface IDesktopProcesses
{
    bool HasExited(ReviewDesktop desktop);
}
