namespace AegisSync.Application;

// Conventions for the endpoint jobs folder protocol. All paths are computed; no I/O.
public static class EndpointJobLayout
{
    public const string IncomingDir = "incoming";
    public const string WorkingDir = "working";
    public const string CompletedDir = "completed";
    public const string FailedDir = "failed";

    public static string Incoming(string jobsRoot) => Path.Combine(jobsRoot, IncomingDir);
    public static string Working(string jobsRoot) => Path.Combine(jobsRoot, WorkingDir);
    public static string Completed(string jobsRoot, string runId, string actionId) =>
        Path.Combine(jobsRoot, CompletedDir, EnsureSafeSegment(runId), EnsureSafeSegment(actionId));
    public static string Failed(string jobsRoot, string runId, string actionId) =>
        Path.Combine(jobsRoot, FailedDir, EnsureSafeSegment(runId), EnsureSafeSegment(actionId));

    public static string MarkerFileName(string runId, string actionId) =>
        $"{EnsureSafeSegment(runId)}.{EnsureSafeSegment(actionId)}.ready.json";

    public static string CompletedResultPath(string jobsRoot, string runId, string actionId) =>
        Path.Combine(Completed(jobsRoot, runId, actionId), "result.json");

    public static string FailedFailurePath(string jobsRoot, string runId, string actionId) =>
        Path.Combine(Failed(jobsRoot, runId, actionId), "failure.json");

    public static string FailedPayloadPath(string jobsRoot, string runId, string actionId) =>
        Path.Combine(Failed(jobsRoot, runId, actionId), "payload.aegissync-failed");

    public static bool IsSafeSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (value is "." or "..") return false;
        if (Path.IsPathRooted(value)) return false;
        if (value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        return !value.Contains(Path.DirectorySeparatorChar)
            && !value.Contains(Path.AltDirectorySeparatorChar);
    }

    public static string EnsureSafeSegment(string value)
    {
        if (!IsSafeSegment(value))
            throw new InvalidDataException($"Identifier '{value}' is not safe as a filesystem path segment.");
        return value;
    }
}
