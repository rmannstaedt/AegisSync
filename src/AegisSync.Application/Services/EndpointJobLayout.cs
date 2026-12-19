namespace AegisSync.Application;

// Conventions for the endpoint-work folder protocol. All paths are computed; no I/O.
public static class EndpointJobLayout
{
    public const string IncomingDir = "incoming";
    public const string WorkingDir = "working";
    public const string CompletedDir = "completed";
    public const string FailedDir = "failed";

    public static string Incoming(string jobsRoot) => Path.Combine(jobsRoot, IncomingDir);
    public static string Working(string jobsRoot) => Path.Combine(jobsRoot, WorkingDir);
    public static string ActiveRun(string jobsRoot) => Path.Combine(Working(jobsRoot), "active-run.json");
    public static string ControlRequestPath(string jobsRoot, string operationId) =>
        Path.Combine(jobsRoot, "control", EndpointWorkRequestFileName(operationId));

    public static EndpointOperationId ControlTicket(EndpointOperationId operationId, long revision) =>
        EndpointOperationId.Parse(operationId.Value + "-control-" +
            revision.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public static string EndpointWorkRequestFileName(string operationId) =>
        $"{EnsureSafeSegment(operationId)}.endpoint-work.json";

    public static string EndpointWorkRequestTempFileName(string operationId) =>
        EndpointWorkRequestFileName(operationId) + ".tmp";

    public static string EndpointWorkProgressFileName(string operationId) =>
        $"{EnsureSafeSegment(operationId)}.endpoint-progress.json";

    public static string EndpointWorkActivityFileName(string operationId) =>
        $"{EnsureSafeSegment(operationId)}.endpoint-activity.jsonl";

    internal static string RecoveredClaimPath(string jobsRoot, string operationId) =>
        Path.Combine(Working(jobsRoot), $"{EnsureSafeSegment(operationId)}.endpoint-recovered-claim.json");

    public static string EndpointWorkItemStateFileName(string operationId, string actionId) =>
        $"{EnsureSafeSegment(operationId)}.{EnsureSafeSegment(actionId)}.endpoint-item-state.json";

    public static string EndpointSourceProofFileName(string operationId, string actionId) =>
        $"{EnsureSafeSegment(operationId)}.{EnsureSafeSegment(actionId)}.endpoint-source-proof.json";

    public static string EndpointWorkItemStatePath(string jobsRoot, string operationId, string actionId) =>
        Path.Combine(Working(jobsRoot), EndpointWorkItemStateFileName(operationId, actionId));

    public static string EndpointSourceProofPath(string jobsRoot, string operationId, string actionId) =>
        Path.Combine(Working(jobsRoot), EndpointSourceProofFileName(operationId, actionId));

    public static string CompletedEndpointWorkResultPath(string jobsRoot, string operationId) =>
        Path.Combine(jobsRoot, CompletedDir, EnsureSafeSegment(operationId), "result.json");

    public static string CompletedEndpointWorkManifestPath(string jobsRoot, string operationId) =>
        Path.Combine(jobsRoot, CompletedDir, EnsureSafeSegment(operationId), "manifest.jsonl");

    public static string FailedEndpointWorkFailurePath(string jobsRoot, string operationId) =>
        Path.Combine(jobsRoot, FailedDir, EnsureSafeSegment(operationId), "failure.json");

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
