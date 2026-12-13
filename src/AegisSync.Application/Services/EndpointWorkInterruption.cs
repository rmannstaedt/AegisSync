namespace AegisSync.Application;

// Interruption evidence labels completed copies without changing how they are verified or finalized.
public static class EndpointWorkInterruption
{
    internal const string RecoveredRename = "Recovered verified destination rename.";
    internal const string RecoveredRenameBeforeCancellation =
        "Recovered verified destination rename before settling cancellation.";

    internal static bool IsRecoveredRename(string? message) =>
        message is RecoveredRename or RecoveredRenameBeforeCancellation;

    internal static string CopyCompletionMessage(bool recovered, string? destinationMessage) =>
        recovered || IsRecoveredRename(destinationMessage)
            ? "Recovered after interruption. Copied and verified."
            : "Copied and verified.";

    public static async Task<bool> WasRecoveredAsync(IEndpointWorkArtifactStore artifacts, string jobsRoot,
        EndpointOperationId operationId, EndpointIdentity endpointId, string runId, CancellationToken cancellationToken)
    {
        try
        {
            var claim = await artifacts.TryReadRecoveredClaimAsync(EndpointJobLayout.RecoveredClaimPath(jobsRoot, operationId.Value),
                cancellationToken);
            return claim is not null && claim.OperationId == operationId.Value &&
                   claim.EndpointId == endpointId.Value && claim.RunId == runId;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                                   System.Text.Json.JsonException)
        {
            // History may lack this optional evidence. An absent or unreadable record gives no basis to claim recovery.
            return false;
        }
    }
}
