namespace AegisSync.Application;

// Validates durable rows against the authorized batch before any retry, cancellation or projection.
internal sealed class EndpointItemEvidence(IEndpointWorkArtifactStore artifacts, IFileSystem files, EndpointPayloadPaths paths, IClock clock)
{
    internal sealed class ProofUnavailable(EndpointWorkItemState success, FileBusyException error)
        : IOException(error.Message, error)
    {
        internal EndpointWorkItemState Success => success;
        internal FileBusyException Error => error;
    }

    internal const int MaxItemAttempts = 3;

    public static bool HasSettledDisposition(EndpointWorkItemState state) =>
        (state.Status != EndpointWorkItemStatus.Succeeded || state.RecordWait is null) &&
        (state.Status != EndpointWorkItemStatus.DestinationVerificationFailed || state.FailedPayloadSettled);

    internal static bool IsSettledFailure(EndpointWorkItemState state) =>
        state.Status == EndpointWorkItemStatus.Failed &&
        (state.AttemptCount >= MaxItemAttempts || state.LastFailureKind == EndpointFailureKind.FileLocked);

    public static EndpointWorkResultItem? Terminal(EndpointWorkItem item, EndpointWorkItemState? state) =>
        state is not null && HasSettledDisposition(state) && EndpointWorkItemStatusRules.IsTerminal(state.Status) &&
        (state.Status != EndpointWorkItemStatus.Failed || IsSettledFailure(state))
            ? ItemFromState(item, state)
            : null;

    public async Task<EndpointWorkItemState?> ReadAsync(string root, EndpointWorkRequest request,
        EndpointWorkItem item, CancellationToken ct, IPathAllowlist? recoveryPolicy = null, bool duringWork = false)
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
            if (source || state.FailedPayloadPath is not null &&
                !SamePath(state.FailedPayloadPath, item.StagedPayloadPath) && !SamePath(state.FailedPayloadPath, failed))
                throw InvalidRow(item);
            if (!state.FailedPayloadSettled)
            {
                // Recheck local policy after restart. Expired requests have no authority to probe payload paths.
                var location = recoveryPolicy is not null && state.LockedSinceUtc is null &&
                    paths.DestinationProblem(request, item, recoveryPolicy) is null
                        ? RetainedLocation(files, item.StagedPayloadPath!, failed) : null;
                state = state with
                {
                    FailedPayloadSettled = true,
                    FailedPayloadPath = location,
                    LastFailureMessage = location is null
                        ? $"{state.LastFailureMessage} Could not confirm a unique retained payload location."
                        : state.LastFailureMessage
                };
                await artifacts.WriteItemStateAsync(state, path, ct);
            }
        }

        if (state.Status != EndpointWorkItemStatus.Succeeded)
            return state;
        if (!SamePath(proofPath, state.SourceProofPath))
            throw InvalidRow(item);

        // A prior success may still be awaiting proof validation. Expiry forbids even a
        // read-only probe of that record. Preserve its recorded checksum for diagnosis.
        if (!duringWork && state.RecordWait is not null && EndpointLockDeadline.Expired(state, clock.UtcNow, request.Waits))
        {
            state = state with
            {
                Status = EndpointWorkItemStatus.Failed, LastFailureKind = EndpointFailureKind.FileLocked,
                LastFailureMessage = $"Proof lock timed out. Outcome unconfirmed. {state.LastFailureMessage}",
                RecordWait = null, RetryAfterUtc = null, UpdatedAt = clock.UtcNow
            };
            await artifacts.WriteItemStateAsync(state, path, ct);
            return state;
        }

        EndpointSourceProof? proof;
        try
        {
            proof = source || item.ExpectedChecksum is null
                ? await artifacts.TryReadSourceProofAsync(proofPath!, ct) : null;
        }
        catch (FileBusyException ex) { throw new ProofUnavailable(state, ex); }
        if (source && proof is null ||
            !EndpointCompletionEvidence.MatchesTransfer(request, item, RecordedSuccess(state), proof))
            throw InvalidRow(item);
        if (state.RecordWait is not null)
        {
            state = state with
            {
                LockedSinceUtc = null, RecordWait = null, RetryAfterUtc = null, StorageRetryCount = 0,
                LastFailureMessage = null, UpdatedAt = clock.UtcNow
            };
            await artifacts.WriteItemStateAsync(state, path, ct);
        }
        return source
            ? state with { ExpectedChecksum = proof!.Checksum, ActualChecksum = proof.Checksum, ChecksumAlgorithm = proof.ChecksumAlgorithm }
            : state;
    }

    internal static string FailedPath(string root, EndpointOperationId operation, string actionId) =>
        Path.Combine(root, EndpointJobLayout.FailedDir, operation.Value, actionId + ".payload.aegissync-failed");

    internal static string? RetainedLocation(IFileSystem files, string stage, string archive)
    {
        var staged = files.FileExists(stage);
        var archived = files.FileExists(archive);
        return staged == archived ? null : staged ? stage : archive;
    }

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
            PerformedAt = state.PerformedAt,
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

    internal static EndpointWorkResultItem RecordedSuccess(EndpointWorkItemState state) => new()
    {
        ActionId = state.ActionId, RelativePath = state.RelativePath, AttemptCount = state.AttemptCount,
        Status = EndpointOperationStatus.Succeeded, PerformedAt = state.PerformedAt, Message = state.CompletionMessage,
        StagedPayloadPath = state.StagedPayloadPath, DestinationPath = state.FinalDestinationPath,
        ExpectedChecksum = state.ExpectedChecksum, ActualChecksum = state.ActualChecksum,
        ChecksumAlgorithm = state.ChecksumAlgorithm, FinalSizeBytes = state.FinalSizeBytes,
        VerifiedCopyRoots = state.VerifiedCopyRoots, FailureKind = state.LastFailureKind
    };
}
