namespace AegisSync.Application;

// Checks that endpoint claims describe the approved file and the required checksum proof.
public static class EndpointCompletionEvidence
{
    public static bool IsSha256(string? digest, string? algorithm) =>
        string.Equals(algorithm, "SHA-256", StringComparison.OrdinalIgnoreCase) &&
        digest is { Length: 64 } && digest.All(Uri.IsHexDigit);

    public static bool MatchesDestination(
        string destination, long expectedSize, string? approvedChecksum, string expectedAlgorithm,
        string? actualDestination, long? actualSize, string? expectedChecksum, string? actualChecksum, string? algorithm) =>
        !string.IsNullOrWhiteSpace(destination) && string.Equals(destination, actualDestination, StringComparison.OrdinalIgnoreCase) &&
        expectedSize >= 0 && expectedSize == actualSize &&
        string.Equals(expectedAlgorithm, "SHA-256", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(expectedAlgorithm, algorithm, StringComparison.OrdinalIgnoreCase) &&
        MatchesChecksum(approvedChecksum, expectedChecksum, actualChecksum);

    public static bool MatchesChecksum(string? approvedChecksum, string? expectedChecksum, string? actualChecksum) =>
        IsSha256(expectedChecksum, "SHA-256") &&
        string.Equals(expectedChecksum, actualChecksum, StringComparison.OrdinalIgnoreCase) &&
        (approvedChecksum is null || string.Equals(approvedChecksum, expectedChecksum, StringComparison.OrdinalIgnoreCase));

    internal static TransferProof? ReadFinalization(ActionEvent ev)
    {
        if (ev.ToState != ActionState.Finalized || ev.Details is not { } fields ||
            !fields.TryGetValue("destinationOperationId", out var operation) ||
            !fields.TryGetValue("hashAlgorithm", out var algorithm) ||
            !fields.TryGetValue("verifiedSourceHash", out var digest) ||
            !fields.TryGetValue("expectedHash", out var expected) ||
            !fields.TryGetValue("actualHash", out var actual) ||
            !fields.TryGetValue("bytes", out var bytes) ||
            !long.TryParse(bytes, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var size) ||
            !IsSha256(digest, algorithm) || !MatchesChecksum(digest, expected, actual))
            return null;
        return new(operation, ev.ActionId, size, algorithm, digest);
    }

    internal static bool MatchesReport(JobHandle job, SyncAction action, ActionReportEntry result) =>
        MatchesFinalization(job, action, result.TransferProof, result.ExpectedChecksum, result.ActualChecksum);

    internal static bool MatchesFinalization(JobHandle job, SyncAction action, TransferProof? proof,
        string? expected, string? actual)
    {
        var source = TwoWayOperations.SourceFor(job.Plan, action);
        var receiver = job.Plan.SyncMode == SyncMode.TwoWay
            ? TwoWayOperations.Copy(job.RunId, source, false) : EndpointCopyBatchOperations.DestinationFor(job.RunId);
        return proof is not null && proof.ReceiverOperation == receiver.Value &&
            proof.ActionId == action.ActionId && proof.SizeBytes == action.ExpectedSizeBytes &&
            Equal(proof.Algorithm, action.ExpectedChecksumAlgorithm ?? "SHA-256") &&
            IsSha256(proof.SourceChecksum, proof.Algorithm) &&
            Equal(proof.SourceChecksum, expected) && MatchesChecksum(action.ExpectedChecksum, expected, actual);
    }

    // The executor also accepts in-process clients. Bind terminal observations to the same
    // approved receiver paths and source digest before writing any Finalized event.
    internal static void RequireLiveBatch(EndpointDestinationVerifyFinalizeBatchRequest batch,
        EndpointExecutionStatusSnapshot status, EndpointExecutionStatusSnapshot? sender = null)
    {
        if (status.SourceEndpointId != batch.SourceEndpointId || status.DestinationEndpointId != batch.DestinationEndpointId ||
            status.RunId != batch.RunId)
            throw new InvalidDataException("Unexpected endpoint identity in transfer result.");
        var rows = (status.Items ?? []).ToDictionary(r => r.ActionId, StringComparer.Ordinal);
        var sources = sender?.Items?.ToDictionary(r => r.ActionId, StringComparer.Ordinal);
        foreach (var item in batch.Items)
        {
            if (!rows.TryGetValue(item.ActionId, out var row) || row.Status != EndpointExecutionStatus.Succeeded)
            {
                if (status.Status == EndpointExecutionStatus.Succeeded)
                    throw new InvalidDataException($"Missing transfer result for {item.ActionId}.");
                continue;
            }

            var source = sender is null ? row : sources?.GetValueOrDefault(item.ActionId);
            var view = sender is null ? item.SourcePathView : null;
            var digest = item.ExpectedChecksum ?? source?.ActualChecksum;
            if (source is not { Status: EndpointExecutionStatus.Succeeded } ||
                !IsSha256(digest, item.ExpectedChecksumAlgorithm) || !Equal(item.ExpectedChecksumAlgorithm, row.ChecksumAlgorithm) ||
                row.Failure is not null || row.RelativePath != item.RelativePath || row.FinalSizeBytes != item.ExpectedSizeBytes ||
                !SamePath(view?.StagedPayloadPath ?? item.StagedPayloadPath, row.StagedPayloadPath) ||
                !SamePath(view?.DestinationPath ?? item.FinalDestinationPath, row.FinalDestinationPath) ||
                !(sender is null ? MatchesSource(digest!, row.ExpectedChecksum, row.ActualChecksum)
                    : MatchesChecksum(digest, row.ExpectedChecksum, row.ActualChecksum)))
                throw new InvalidDataException($"Missing or inconsistent transfer proof for {item.ActionId}.");
        }
    }

    public static bool MatchesTransfer(EndpointWorkRequest request, EndpointWorkItem item,
        EndpointWorkResultItem row, EndpointSourceProof? proof)
    {
        var source = request.OperationKind == EndpointOperationKind.SourceTransferBatch;
        if ((!source && request.OperationKind != EndpointOperationKind.DestinationVerifyFinalizeBatch) ||
            item.SourceSide is not { } side || item.DestinationSide != side.Opposite() ||
            request.SourceEndpointId != ManagedEndpointRoles.ForSide(side) ||
            request.DestinationEndpointId != ManagedEndpointRoles.ForSide(side.Opposite()) ||
            request.EndpointId != (source ? request.SourceEndpointId : request.DestinationEndpointId) ||
            request.SourceSide is not null && request.SourceSide != side ||
            request.DestinationSide is not null && request.DestinationSide != item.DestinationSide ||
            row.Status != EndpointOperationStatus.Succeeded || row.FailureKind is not null ||
            row.AttemptCount is not (>= 0 and < EndpointItemEvidence.MaxItemAttempts) ||
            row.ActionId != item.ActionId || row.RelativePath != item.RelativePath ||
            item.ExpectedSizeBytes is not { } size || size < 0 ||
            !SamePath(item.StagedPayloadPath, row.StagedPayloadPath) ||
            !SamePath(item.DestinationPath, row.DestinationPath) ||
            row.FinalSizeBytes != size || !Equal(item.ExpectedChecksumAlgorithm, row.ChecksumAlgorithm))
            return false;

        if (proof is not null && !SourceProofMatches(request, item, proof))
            return false;
        var digest = item.ExpectedChecksum ?? proof?.Checksum;
        if (!IsSha256(digest, row.ChecksumAlgorithm))
            return false;
        // A precomputed source digest avoids hashing the source a second time during staging.
        return source
            ? MatchesSource(digest!, row.ExpectedChecksum, row.ActualChecksum)
            : MatchesChecksum(digest, row.ExpectedChecksum, row.ActualChecksum);
    }

    public static bool MatchesSource(string digest, string? expected, string? actual) =>
        IsSha256(digest, "SHA-256") && (expected is not null || actual is not null) &&
        (expected is null || Equal(expected, digest)) && (actual is null || Equal(actual, digest));

    public static bool SamePath(string? approved, string? actual) =>
        !string.IsNullOrWhiteSpace(approved) && Equal(approved, actual);

    private static bool Equal(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    public static bool SourceProofMatches(
        EndpointWorkRequest request,
        EndpointWorkItem item,
        EndpointSourceProof proof) =>
        IsSha256(proof.Checksum, proof.ChecksumAlgorithm) &&
        proof.ActionId == item.ActionId &&
        (request.ExpectedSyncRoot is null ||
         proof.OperationId == TwoWayOperations.Copy(request.RunId!, item.SourceSide!.Value, onSource: true)) &&
        (item.SourceProofPath is null
            ? proof.OperationId == request.OperationId
            : EndpointJobLayout.IsSafeSegment(proof.OperationId.Value) &&
              string.Equals(Path.GetFileName(item.SourceProofPath),
                  EndpointJobLayout.EndpointSourceProofFileName(proof.OperationId.Value, item.ActionId),
                  StringComparison.OrdinalIgnoreCase)) &&
        string.Equals(proof.RunId, request.RunId, StringComparison.Ordinal) &&
        string.Equals(proof.RelativePath, item.RelativePath, StringComparison.Ordinal) &&
        proof.SourceSide == item.SourceSide &&
        proof.DestinationSide == item.DestinationSide &&
        Equals(proof.SourceEndpointId, request.SourceEndpointId) &&
        Equals(proof.DestinationEndpointId, request.DestinationEndpointId) &&
        string.Equals(proof.StagedPayloadPath, item.SourcePathView?.StagedPayloadPath ?? item.StagedPayloadPath,
            StringComparison.OrdinalIgnoreCase) &&
        string.Equals(proof.FinalDestinationPath, item.SourcePathView?.DestinationPath ?? item.DestinationPath,
            StringComparison.OrdinalIgnoreCase) &&
        proof.FinalSizeBytes == item.ExpectedSizeBytes &&
        (item.ExpectedChecksum is null ||
         string.Equals(proof.Checksum, item.ExpectedChecksum, StringComparison.OrdinalIgnoreCase)) &&
        string.Equals(proof.ChecksumAlgorithm, item.ExpectedChecksumAlgorithm, StringComparison.OrdinalIgnoreCase) &&
        proof.ExpectedSourceSizeBytes == item.ExpectedSizeBytes &&
        proof.ExpectedSourceLastModifiedUtc == item.ExpectedLastModifiedUtc &&
        proof.FinalizationMode == item.FinalizationMode;

    public static bool MatchesIdentity(
        EndpointWorkItemState state, EndpointOperationId operationId, EndpointIdentity endpointId,
        string runId, string actionId, string relativePath, EndpointSide sourceSide) =>
        state.OperationId == operationId && state.EndpointId == endpointId && state.RunId == runId &&
        state.ActionId == actionId && state.RelativePath == relativePath &&
        state.SourceSide == sourceSide && state.DestinationSide == sourceSide.Opposite();
}
