namespace AegisSync.Application;

// Checks that endpoint claims describe the approved file and the required checksum proof.
public static class EndpointCompletionEvidence
{
    public static bool MatchesDestination(
        string destination, long expectedSize, string? approvedChecksum, string expectedAlgorithm,
        string? actualDestination, long? actualSize, string? expectedChecksum, string? actualChecksum, string? algorithm) =>
        string.Equals(destination, actualDestination, StringComparison.OrdinalIgnoreCase) &&
        expectedSize == actualSize &&
        string.Equals(expectedAlgorithm, algorithm, StringComparison.OrdinalIgnoreCase) &&
        MatchesChecksum(approvedChecksum, expectedChecksum, actualChecksum);

    public static bool MatchesChecksum(string? approvedChecksum, string? expectedChecksum, string? actualChecksum) =>
        !string.IsNullOrWhiteSpace(expectedChecksum) &&
        string.Equals(expectedChecksum, actualChecksum, StringComparison.OrdinalIgnoreCase) &&
        (approvedChecksum is null || string.Equals(approvedChecksum, expectedChecksum, StringComparison.OrdinalIgnoreCase));

    public static bool MatchesIdentity(
        EndpointWorkItemState state, EndpointOperationId operationId, EndpointIdentity endpointId,
        string runId, string actionId, string relativePath, EndpointSide sourceSide) =>
        state.OperationId == operationId && state.EndpointId == endpointId && state.RunId == runId &&
        state.ActionId == actionId && state.RelativePath == relativePath &&
        state.SourceSide == sourceSide && state.DestinationSide == sourceSide.Opposite();
}
