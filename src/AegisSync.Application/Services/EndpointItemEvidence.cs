namespace AegisSync.Application;

// Validates durable rows against the authorized batch before any retry, cancellation or projection.
internal sealed class EndpointItemEvidence(IEndpointWorkArtifactStore artifacts, IFileSystem files)
{
    internal const int MaxItemAttempts = 3;

    public static EndpointWorkResultItem? Terminal(EndpointWorkItem item, EndpointWorkItemState? state) =>
        state is not null && EndpointWorkItemStatusRules.IsTerminal(state.Status) &&
        (state.Status != EndpointWorkItemStatus.Failed || state.AttemptCount >= MaxItemAttempts ||
         state.LastFailureKind == EndpointFailureKind.FileLocked)
            ? ItemFromState(item, state)
            : null;

    public async Task<EndpointWorkItemState?> ReadAsync(string root, EndpointWorkRequest request,
        EndpointWorkItem item, CancellationToken ct)
    {
        var path = EndpointJobLayout.EndpointWorkItemStatePath(root, request.OperationId.Value, item.ActionId);
        var state = await artifacts.TryReadItemStateAsync(path, ct);
        if (state is null)
            return null;

        if (!EndpointCompletionEvidence.MatchesIdentity(state, request.OperationId, request.EndpointId,
                request.RunId!, item.ActionId, item.RelativePath, item.SourceSide!.Value))
            throw InvalidRow(item);

        if (request.OperationKind == EndpointOperationKind.MirrorSourceCheck)
        {
            if (state.Status != EndpointWorkItemStatus.Queued && state.LockedSinceUtc is null)
                throw InvalidRow(item);
            return state;
        }

        if (request.OperationKind == EndpointOperationKind.MirrorDestinationApply)
        {
            if (state.Status == EndpointWorkItemStatus.Succeeded &&
                (!SamePath(state.FinalDestinationPath, Path.GetFullPath(Path.Combine(request.RootPath!, item.RelativePath))) ||
                 item.MirrorAction == SyncActionType.Delete && !MatchesRemoval(item, state)))
                throw InvalidRow(item);
            return state;
        }

        var source = request.OperationKind == EndpointOperationKind.SourceTransferBatch;
        var proofPath = source
            ? EndpointJobLayout.EndpointSourceProofPath(root, request.OperationId.Value, item.ActionId)
            : item.SourceProofPath;
        if (!SamePath(item.StagedPayloadPath, state.StagedPayloadPath) ||
            !SamePath(item.DestinationPath, state.FinalDestinationPath) ||
            state.SourceProofPath is not null && !SamePath(proofPath, state.SourceProofPath) ||
            item.ExpectedChecksum is not null && !string.Equals(item.ExpectedChecksum, state.ExpectedChecksum, StringComparison.OrdinalIgnoreCase) ||
            state.ChecksumAlgorithm is not null && !string.Equals(item.ExpectedChecksumAlgorithm, state.ChecksumAlgorithm, StringComparison.OrdinalIgnoreCase))
            throw InvalidRow(item);

        if (state.Status == EndpointWorkItemStatus.DestinationVerificationFailed)
        {
            var failed = FailedPath(root, request.OperationId, item.ActionId);
            if (source)
                throw InvalidRow(item);
            // The archive may have committed between the two failure state writes.
            if (SamePath(state.FailedPayloadPath, item.StagedPayloadPath) && files.FileExists(failed))
                return state with { FailedPayloadPath = failed };
        }

        if (state.Status != EndpointWorkItemStatus.Succeeded)
            return state;
        if (state.AttemptCount >= MaxItemAttempts || state.FinalSizeBytes != item.ExpectedSizeBytes ||
            !SamePath(proofPath, state.SourceProofPath))
            throw InvalidRow(item);

        if (source)
        {
            var proof = await artifacts.TryReadSourceProofAsync(proofPath!, ct);
            if (proof is null || !SourceProofMatches(request, item, proof) ||
                state.ActualChecksum is not null && !string.Equals(state.ActualChecksum, proof.Checksum, StringComparison.OrdinalIgnoreCase))
                throw InvalidRow(item);
            return state with { ExpectedChecksum = proof.Checksum, ActualChecksum = proof.Checksum, ChecksumAlgorithm = proof.ChecksumAlgorithm };
        }

        if (!EndpointCompletionEvidence.MatchesDestination(item.DestinationPath!, item.ExpectedSizeBytes!.Value,
                item.ExpectedChecksum, item.ExpectedChecksumAlgorithm, state.FinalDestinationPath, state.FinalSizeBytes,
                state.ExpectedChecksum, state.ActualChecksum, state.ChecksumAlgorithm))
            throw InvalidRow(item);
        // Fast comparison binds the actual digest only when the source publishes its proof.
        if (item.ExpectedChecksum is null)
        {
            var proof = await artifacts.TryReadSourceProofAsync(proofPath!, ct);
            if (proof is null || !SourceProofMatches(request, item, proof) ||
                !string.Equals(proof.Checksum, state.ActualChecksum, StringComparison.OrdinalIgnoreCase))
                throw InvalidRow(item);
        }
        return state;
    }

    internal static string FailedPath(string root, EndpointOperationId operation, string actionId) =>
        Path.Combine(root, EndpointJobLayout.FailedDir, operation.Value, actionId + ".payload.aegissync-failed");

    private static bool SamePath(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static InvalidDataException InvalidRow(EndpointWorkItem item) =>
        new($"Saved endpoint evidence does not match the authorized action '{item.ActionId}'.");

    private static EndpointWorkResultItem ItemFromState(EndpointWorkItem item, EndpointWorkItemState state) =>
        new()
        {
            ActionId = state.ActionId,
            RelativePath = state.RelativePath,
            Status = state.Status switch
            {
                EndpointWorkItemStatus.Succeeded => EndpointOperationStatus.Succeeded,
                EndpointWorkItemStatus.Rejected => EndpointOperationStatus.Rejected,
                EndpointWorkItemStatus.Cancelled => EndpointOperationStatus.Cancelled,
                _ => EndpointOperationStatus.Failed
            },
            AttemptCount = state.AttemptCount,
            FailureKind = state.LastFailureKind,
            Message = state.LastFailureMessage ?? state.CompletionMessage ?? state.Status switch
            {
                EndpointWorkItemStatus.Succeeded => "Endpoint item already completed.",
                EndpointWorkItemStatus.Rejected => "Endpoint item was previously rejected.",
                EndpointWorkItemStatus.Cancelled => "Endpoint item was previously cancelled.",
                _ => "Endpoint item previously exhausted retry attempts."
            },
            StagedPayloadPath = state.StagedPayloadPath ?? item.StagedPayloadPath,
            FailedPayloadPath = state.FailedPayloadPath,
            DestinationPath = state.FinalDestinationPath ?? item.DestinationPath,
            ExpectedChecksum = state.ExpectedChecksum ?? item.ExpectedChecksum,
            ActualChecksum = state.ActualChecksum,
            ChecksumAlgorithm = item.MetadataOnlyRemoval ? null : state.ChecksumAlgorithm ?? item.ExpectedChecksumAlgorithm,
            FinalSizeBytes = state.FinalSizeBytes,
            VerifiedCopyRoots = state.VerifiedCopyRoots
        };

    private static bool MatchesRemoval(EndpointWorkItem item, EndpointWorkItemState state) =>
        item.MetadataOnlyRemoval
            ? state.ExpectedChecksum is null && state.ActualChecksum is null && !string.IsNullOrWhiteSpace(state.StagedPayloadPath)
            : EndpointCompletionEvidence.MatchesChecksum(item.ExpectedChecksum, state.ExpectedChecksum, state.ActualChecksum);

    public static bool SourceProofMatches(
        EndpointWorkRequest request,
        EndpointWorkItem item,
        EndpointSourceProof proof) =>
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
        (string.IsNullOrWhiteSpace(item.ExpectedChecksum) ||
         string.Equals(proof.Checksum, item.ExpectedChecksum, StringComparison.OrdinalIgnoreCase)) &&
        string.Equals(proof.ChecksumAlgorithm, item.ExpectedChecksumAlgorithm, StringComparison.OrdinalIgnoreCase) &&
        proof.ExpectedSourceSizeBytes == item.ExpectedSizeBytes &&
        proof.ExpectedSourceLastModifiedUtc == item.ExpectedLastModifiedUtc &&
        proof.FinalizationMode == item.FinalizationMode;
}
