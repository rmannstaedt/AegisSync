namespace AegisSync.Application;

// Conventions for the endpoint jobs folder protocol. All paths are computed; no I/O.
public static class EndpointJobLayout
{
    public const string IncomingDir = "incoming";
    public const string WorkingDir = "working";
    public const string CompletedDir = "completed";
    public const string FailedDir = "failed";
    // Phase 7: terminal endpoint state for unsafe restart residue (SR-STAGE-008).
    public const string AbandonedDir = "abandoned";

    public static string Incoming(string jobsRoot) => Path.Combine(jobsRoot, IncomingDir);
    public static string Working(string jobsRoot) => Path.Combine(jobsRoot, WorkingDir);
    public static string Completed(string jobsRoot, string runId, string actionId) =>
        Path.Combine(jobsRoot, CompletedDir, EnsureSafeSegment(runId), EnsureSafeSegment(actionId));
    public static string Failed(string jobsRoot, string runId, string actionId) =>
        Path.Combine(jobsRoot, FailedDir, EnsureSafeSegment(runId), EnsureSafeSegment(actionId));
    public static string Abandoned(string jobsRoot, string runId, string actionId) =>
        Path.Combine(jobsRoot, AbandonedDir, EnsureSafeSegment(runId), EnsureSafeSegment(actionId));

    public static string MarkerFileName(string runId, string actionId) =>
        $"{EnsureSafeSegment(runId)}.{EnsureSafeSegment(actionId)}.ready.json";

    // Phase 7: per-claim endpoint event log. Lives next to the marker; moves with it.
    public static string ClaimEventLogFileName(string runId, string actionId) =>
        $"{EnsureSafeSegment(runId)}.{EnsureSafeSegment(actionId)}.endpoint-events.jsonl";

    public static string EndpointWorkRequestFileName(string operationId) =>
        $"{EnsureSafeSegment(operationId)}.endpoint-work.json";

    public static string EndpointWorkRequestTempFileName(string operationId) =>
        EndpointWorkRequestFileName(operationId) + ".tmp";

    public static string EndpointWorkProgressFileName(string operationId) =>
        $"{EnsureSafeSegment(operationId)}.endpoint-progress.json";

    // Parses (runId, actionId) out of either filename form, returning null on mismatch.
    public static (string RunId, string ActionId)? TryParseClaimIds(string fileName)
    {
        string? stem = null;
        if (fileName.EndsWith(".ready.json", StringComparison.Ordinal))
            stem = fileName[..^".ready.json".Length];
        else if (fileName.EndsWith(".endpoint-events.jsonl", StringComparison.Ordinal))
            stem = fileName[..^".endpoint-events.jsonl".Length];
        if (stem is null) return null;
        var dot = stem.LastIndexOf('.');
        if (dot <= 0 || dot >= stem.Length - 1) return null;
        return (stem[..dot], stem[(dot + 1)..]);
    }

    public static string CompletedResultPath(string jobsRoot, string runId, string actionId) =>
        Path.Combine(Completed(jobsRoot, runId, actionId), "result.json");

    public static string FailedFailurePath(string jobsRoot, string runId, string actionId) =>
        Path.Combine(Failed(jobsRoot, runId, actionId), "failure.json");

    public static string FailedPayloadPath(string jobsRoot, string runId, string actionId) =>
        Path.Combine(Failed(jobsRoot, runId, actionId), "payload.aegissync-failed");

    public static string AbandonedRecordPath(string jobsRoot, string runId, string actionId) =>
        Path.Combine(Abandoned(jobsRoot, runId, actionId), "abandoned.json");

    public static string CompletedEndpointWorkResultPath(string jobsRoot, string operationId) =>
        Path.Combine(jobsRoot, CompletedDir, EnsureSafeSegment(operationId), "result.json");

    public static string FailedEndpointWorkFailurePath(string jobsRoot, string operationId) =>
        Path.Combine(jobsRoot, FailedDir, EnsureSafeSegment(operationId), "failure.json");

    public static string AbandonedEndpointWorkRecordPath(string jobsRoot, string operationId) =>
        Path.Combine(jobsRoot, AbandonedDir, EnsureSafeSegment(operationId), "abandoned.json");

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
