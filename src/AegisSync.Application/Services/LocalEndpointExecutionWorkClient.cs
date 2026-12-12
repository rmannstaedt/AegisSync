namespace AegisSync.Application;

// Exercises endpoint coordination against a local processor without a remote spool.
public sealed class LocalEndpointExecutionWorkClient : IEndpointExecutionWorkClient
{
    private readonly IFileSystem _fs;
    private readonly IHashCalculator _hashCalculator;
    private readonly IClock _clock;
    private readonly IPathAllowlist _destinationAllowlist;
    private readonly Dictionary<EndpointOperationId, EndpointExecutionStatusSnapshot> _statuses = [];

    public LocalEndpointExecutionWorkClient(
        IFileSystem fs,
        IHashCalculator hashCalculator,
        IClock clock,
        IPathAllowlist? destinationAllowlist = null)
    {
        _fs = fs;
        _hashCalculator = hashCalculator;
        _clock = clock;
        _destinationAllowlist = destinationAllowlist ?? UnrestrictedEndpointPathPolicy.Instance;
    }

    public async Task<EndpointOperationSubmission> SubmitSourcePushAsync(
        EndpointSourcePushRequest request,
        CancellationToken cancellationToken = default)
    {
        request = request.Validate();
        var startedAt = _clock.UtcNow;

        var status = EndpointExecutionStatusSnapshot.Queued(
            request.OperationId,
            request.SourceEndpointId,
            request.DestinationEndpointId,
            request.RunId,
            request.ActionId,
            startedAt);

        _statuses[request.OperationId] = status.TransitionTo(EndpointExecutionStatus.SourceProving, startedAt);

        if (_destinationAllowlist.RestrictedModeEnabled &&
            !_destinationAllowlist.IsAllowed(request.FinalDestinationPath))
        {
            return CompleteSourceFailure(
                request,
                startedAt,
                "Final destination is outside endpoint path policy.",
                EndpointExecutionStatus.Rejected,
                EndpointFailureKind.PathPolicyRejected);
        }

        if (_destinationAllowlist.RestrictedModeEnabled &&
            !_destinationAllowlist.IsAllowed(request.DestinationStagedPayloadPath))
        {
            return CompleteSourceFailure(
                request,
                startedAt,
                "Staged payload is outside endpoint path policy.",
                EndpointExecutionStatus.Rejected,
                EndpointFailureKind.PathPolicyRejected);
        }

        var meta = _fs.TryGetMetadata(request.SourcePath);
        if (meta is null)
        {
            return CompleteSourceFailure(
                request,
                startedAt,
                "Source file was missing at execution time.");
        }

        if (meta.SizeBytes != request.PlanProof.ExpectedSizeBytes ||
            meta.LastModifiedUtc != request.PlanProof.ExpectedLastModifiedUtc)
        {
            return CompleteSourceFailure(
                request,
                startedAt,
                "Source metadata changed since the approved plan.");
        }

        _fs.EnsureDirectoryFor(request.DestinationStagedPayloadPath);
        _statuses[request.OperationId] = _statuses[request.OperationId]
            .TransitionTo(EndpointExecutionStatus.StagingPayload, _clock.UtcNow);

        var shouldHashWhileStaging = string.IsNullOrWhiteSpace(request.PlanProof.ExpectedChecksum);
        var copyProgress = new ImmediateProgress<CopyProgress>(progress =>
            {
                _statuses[request.OperationId] = _statuses[request.OperationId] with
                {
                    BytesProcessed = progress.BytesCopied,
                    TotalBytesExpected = progress.TotalBytes
                };
            });
        var copy = shouldHashWhileStaging
            ? await _fs.CopyWithHashAsync(
                request.SourcePath,
                request.DestinationStagedPayloadPath,
                cancellationToken,
                copyProgress)
            : await _fs.CopyAsync(
                request.SourcePath,
                request.DestinationStagedPayloadPath,
                cancellationToken,
                copyProgress);

        if (copy.Status != FileStatus.Ok ||
            (shouldHashWhileStaging && string.IsNullOrWhiteSpace(copy.Hash)))
        {
            TryDelete(request.DestinationStagedPayloadPath);
            return CompleteSourceFailure(
                request,
                startedAt,
                "Source file was unstable during endpoint source push.");
        }

        _statuses[request.OperationId] = new EndpointExecutionStatusSnapshot(
            request.OperationId,
            request.SourceEndpointId,
            request.DestinationEndpointId,
            request.RunId,
            request.ActionId,
            EndpointExecutionStatus.Succeeded,
            startedAt,
            _clock.UtcNow,
            StagedPayloadPath: request.DestinationStagedPayloadPath,
            FinalDestinationPath: request.FinalDestinationPath,
            ExpectedChecksum: request.PlanProof.ExpectedChecksum,
            ActualChecksum: shouldHashWhileStaging ? copy.Hash : null,
            ChecksumAlgorithm: shouldHashWhileStaging ? copy.AlgorithmName : request.PlanProof.ExpectedChecksumAlgorithm,
            FinalSizeBytes: copy.SizeBytes);

        return Submission(request.OperationId, request.SourceEndpointId, request.OperationKind, EndpointOperationStatus.Succeeded);
    }

    public Task<EndpointOperationSubmission> SubmitSourceTransferBatchAsync(
        EndpointSourceTransferBatchRequest request,
        CancellationToken cancellationToken = default) =>
        SubmitSourceTransferBatchCoreAsync(request, cancellationToken);

    public async Task<EndpointOperationSubmission> SubmitDestinationVerifyFinalizeAsync(
        EndpointDestinationVerifyFinalizeRequest request,
        CancellationToken cancellationToken = default)
    {
        request = request.Validate();
        var startedAt = _clock.UtcNow;
        _statuses[request.OperationId] = EndpointExecutionStatusSnapshot.Queued(
            request.OperationId,
            request.SourceEndpointId,
            request.DestinationEndpointId,
            request.RunId,
            request.ActionId,
            startedAt);

        if (!_destinationAllowlist.IsAllowed(request.FinalDestinationPath))
        {
            return CompleteDestinationFailure(
                request,
                EndpointExecutionStatus.Rejected,
                EndpointFailureKind.PathPolicyRejected,
                "Final destination is outside endpoint path policy.",
                actualChecksum: null,
                actualSize: null);
        }

        var stagingRoot = DestinationVolumeStagingPaths.ResolveStagingRoot(request.FinalDestinationPath);
        if (!new PathAllowlist([stagingRoot]).IsAllowed(request.StagedPayloadPath))
        {
            return CompleteDestinationFailure(
                request,
                EndpointExecutionStatus.Rejected,
                EndpointFailureKind.PathPolicyRejected,
                "Staged payload is outside the expected destination-volume staging root.",
                actualChecksum: null,
                actualSize: null);
        }
        if (_destinationAllowlist.RestrictedModeEnabled &&
            !_destinationAllowlist.IsAllowed(request.StagedPayloadPath))
        {
            return CompleteDestinationFailure(
                request,
                EndpointExecutionStatus.Rejected,
                EndpointFailureKind.PathPolicyRejected,
                "Staged payload is outside endpoint path policy.",
                actualChecksum: null,
                actualSize: null);
        }

        var stagedMeta = _fs.TryGetMetadata(request.StagedPayloadPath);
        if (stagedMeta is null)
        {
            return CompleteDestinationFailure(
                request,
                EndpointExecutionStatus.Failed,
                EndpointFailureKind.EndpointReturnedError,
                "Staged payload was missing.",
                actualChecksum: null,
                actualSize: null);
        }

        if (stagedMeta.SizeBytes != request.ExpectedSizeBytes)
        {
            return CompleteDestinationFailure(
                request,
                EndpointExecutionStatus.DestinationVerificationFailed,
                EndpointFailureKind.EndpointReturnedError,
                "Staged payload size did not match expected size.",
                actualChecksum: null,
                actualSize: stagedMeta.SizeBytes);
        }

        _statuses[request.OperationId] = _statuses[request.OperationId]
            .TransitionTo(EndpointExecutionStatus.DestinationVerifying, _clock.UtcNow);
        var hash = await _hashCalculator.ComputeAsync(
            request.StagedPayloadPath,
            cancellationToken,
            new ImmediateProgress<HashProgress>(progress =>
            {
                _statuses[request.OperationId] = _statuses[request.OperationId] with
                {
                    BytesProcessed = progress.BytesHashed,
                    TotalBytesExpected = progress.TotalBytes
                };
            }));
        if (hash.Status != FileStatus.Ok ||
            string.IsNullOrWhiteSpace(hash.Hash) ||
            !string.Equals(hash.Hash, request.ExpectedChecksum, StringComparison.OrdinalIgnoreCase))
        {
            return CompleteDestinationFailure(
                request,
                EndpointExecutionStatus.DestinationVerificationFailed,
                EndpointFailureKind.EndpointReturnedError,
                "Endpoint-local hash did not match expected.",
                hash.Hash,
                stagedMeta.SizeBytes);
        }

        _statuses[request.OperationId] = _statuses[request.OperationId]
            .TransitionTo(EndpointExecutionStatus.DestinationFinalizing, _clock.UtcNow);

        var preconditionFailure = CheckDestinationPrecondition(request);
        if (preconditionFailure is not null)
        {
            return CompleteDestinationFailure(
                request,
                EndpointExecutionStatus.Failed,
                EndpointFailureKind.EndpointReturnedError,
                preconditionFailure,
                hash.Hash,
                stagedMeta.SizeBytes);
        }

        _fs.EnsureDirectoryFor(request.FinalDestinationPath);
        _fs.Move(
            request.StagedPayloadPath,
            request.FinalDestinationPath,
            overwrite: request.FinalizationMode == FinalizationMode.Overwrite);
        _fs.SetLastModifiedUtc(request.FinalDestinationPath, request.ExpectedLastModifiedUtc!.Value);

        _statuses[request.OperationId] = new EndpointExecutionStatusSnapshot(
            request.OperationId,
            request.SourceEndpointId,
            request.DestinationEndpointId,
            request.RunId,
            request.ActionId,
            EndpointExecutionStatus.Succeeded,
            startedAt,
            _clock.UtcNow,
            StagedPayloadPath: request.StagedPayloadPath,
            FinalDestinationPath: request.FinalDestinationPath,
            ExpectedChecksum: request.ExpectedChecksum,
            ActualChecksum: hash.Hash,
            ChecksumAlgorithm: hash.AlgorithmName,
            FinalSizeBytes: stagedMeta.SizeBytes);

        return Submission(request.OperationId, request.DestinationEndpointId, request.OperationKind, EndpointOperationStatus.Succeeded);
    }

    public Task<EndpointOperationSubmission> SubmitDestinationVerifyFinalizeBatchAsync(
        EndpointDestinationVerifyFinalizeBatchRequest request,
        CancellationToken cancellationToken = default) =>
        SubmitDestinationVerifyFinalizeBatchCoreAsync(request, cancellationToken);

    public string GetSourceProofPath(
        EndpointIdentity sourceEndpointId,
        EndpointOperationId sourceOperationId,
        string actionId)
    {
        ArgumentNullException.ThrowIfNull(sourceEndpointId);
        ArgumentNullException.ThrowIfNull(sourceOperationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        return EndpointJobLayout.EndpointSourceProofPath(
            Path.Combine("local-endpoint-jobs", sourceEndpointId.Value),
            sourceOperationId.Value,
            actionId);
    }

    public Task<EndpointExecutionStatusSnapshot?> GetExecutionStatusAsync(
        EndpointOperationId operationId,
        CancellationToken cancellationToken = default)
    {
        _statuses.TryGetValue(operationId, out var snapshot);
        return Task.FromResult<EndpointExecutionStatusSnapshot?>(snapshot);
    }

    public Task<EndpointExecutionStatusSnapshot> CancelExecutionAsync(
        EndpointOperationId operationId,
        CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        if (!_statuses.TryGetValue(operationId, out var current))
        {
            current = new EndpointExecutionStatusSnapshot(
                operationId,
                EndpointIdentity.Parse("unknown-source"),
                EndpointIdentity.Parse("unknown-destination"),
                RunId: "unknown",
                ActionId: "unknown",
                EndpointExecutionStatus.Cancelled,
                now,
                now,
                new EndpointFailureClassification(EndpointFailureKind.Cancelled, "Endpoint execution cancelled."));
        }
        else if (!EndpointExecutionStatusRules.IsTerminal(current.Status))
        {
            current = current.TransitionTo(
                EndpointExecutionStatus.Cancelled,
                now,
                new EndpointFailureClassification(EndpointFailureKind.Cancelled, "Endpoint execution cancelled."));
        }

        _statuses[operationId] = current;
        return Task.FromResult(current);
    }

    private EndpointOperationSubmission CompleteSourceFailure(
        EndpointSourcePushRequest request,
        DateTimeOffset startedAt,
        string message,
        EndpointExecutionStatus status = EndpointExecutionStatus.Failed,
        EndpointFailureKind failureKind = EndpointFailureKind.EndpointReturnedError)
    {
        _statuses[request.OperationId] = new EndpointExecutionStatusSnapshot(
            request.OperationId,
            request.SourceEndpointId,
            request.DestinationEndpointId,
            request.RunId,
            request.ActionId,
            status,
            startedAt,
            _clock.UtcNow,
            new EndpointFailureClassification(failureKind, message),
            StagedPayloadPath: request.DestinationStagedPayloadPath,
            FinalDestinationPath: request.FinalDestinationPath,
            ExpectedChecksum: request.PlanProof.ExpectedChecksum,
            ChecksumAlgorithm: request.PlanProof.ExpectedChecksumAlgorithm,
            FinalSizeBytes: request.PlanProof.ExpectedSizeBytes);

        return Submission(request.OperationId, request.SourceEndpointId, request.OperationKind, EndpointOperationStatus.Failed);
    }

    private async Task<EndpointOperationSubmission> SubmitSourceTransferBatchCoreAsync(
        EndpointSourceTransferBatchRequest request,
        CancellationToken cancellationToken)
    {
        request = request.Validate();
        var startedAt = _clock.UtcNow;
        var itemStatuses = new List<EndpointExecutionItemStatus>(request.Items.Count);
        foreach (var item in request.Items)
        {
            var itemOperationId = EndpointOperationId.Parse($"{request.OperationId.Value}-{item.ActionId}");
            await SubmitSourcePushAsync(
                new EndpointSourcePushRequest(
                    itemOperationId,
                    request.SourceEndpointId,
                    request.DestinationEndpointId,
                    request.RunId,
                    item.ActionId,
                    item.RelativePath,
                    item.SourceSide,
                    item.DestinationSide,
                    item.SourcePath,
                    item.DestinationStagedPayloadPath,
                    item.FinalDestinationPath,
                    item.FinalizationMode,
                    item.PlanProof,
                    request.DispatchPreconditions),
                cancellationToken);
            var status = await GetExecutionStatusAsync(itemOperationId, cancellationToken) ??
                throw new InvalidOperationException($"Missing local source item status for '{item.ActionId}'.");
            itemStatuses.Add(ItemStatusFrom(status, item.RelativePath));
        }

        _statuses[request.OperationId] = BatchStatus(
            request.OperationId,
            request.SourceEndpointId,
            request.DestinationEndpointId,
            request.RunId,
            startedAt,
            itemStatuses);
        return Submission(
            request.OperationId,
            request.SourceEndpointId,
            request.OperationKind,
            itemStatuses.All(item => item.Status == EndpointExecutionStatus.Succeeded)
                ? EndpointOperationStatus.Succeeded
                : EndpointOperationStatus.Failed);
    }

    private async Task<EndpointOperationSubmission> SubmitDestinationVerifyFinalizeBatchCoreAsync(
        EndpointDestinationVerifyFinalizeBatchRequest request,
        CancellationToken cancellationToken)
    {
        request = request.Validate();
        var startedAt = _clock.UtcNow;
        var itemStatuses = new List<EndpointExecutionItemStatus>(request.Items.Count);
        foreach (var item in request.Items)
        {
            var itemOperationId = EndpointOperationId.Parse($"{request.OperationId.Value}-{item.ActionId}");
            await SubmitDestinationVerifyFinalizeAsync(
                new EndpointDestinationVerifyFinalizeRequest(
                    itemOperationId,
                    request.SourceEndpointId,
                    request.DestinationEndpointId,
                    request.RunId,
                    item.ActionId,
                    item.RelativePath,
                    item.SourceSide,
                    item.DestinationSide,
                    item.StagedPayloadPath,
                    item.FinalDestinationPath,
                    item.ExpectedSizeBytes,
                    item.ExpectedChecksum,
                    item.ExpectedChecksumAlgorithm,
                    item.FinalizationMode,
                    item.ExpectedDestinationSizeBytes,
                    item.ExpectedDestinationLastModifiedUtc,
                    item.ExpectedLastModifiedUtc),
                cancellationToken);
            var status = await GetExecutionStatusAsync(itemOperationId, cancellationToken) ??
                throw new InvalidOperationException($"Missing local destination item status for '{item.ActionId}'.");
            itemStatuses.Add(ItemStatusFrom(status, item.RelativePath));
        }

        _statuses[request.OperationId] = BatchStatus(
            request.OperationId,
            request.SourceEndpointId,
            request.DestinationEndpointId,
            request.RunId,
            startedAt,
            itemStatuses);
        return Submission(
            request.OperationId,
            request.DestinationEndpointId,
            request.OperationKind,
            itemStatuses.All(item => item.Status == EndpointExecutionStatus.Succeeded)
                ? EndpointOperationStatus.Succeeded
                : EndpointOperationStatus.Failed);
    }

    private EndpointExecutionStatusSnapshot BatchStatus(
        EndpointOperationId operationId,
        EndpointIdentity sourceEndpointId,
        EndpointIdentity destinationEndpointId,
        string runId,
        DateTimeOffset startedAt,
        IReadOnlyList<EndpointExecutionItemStatus> items)
    {
        var failed = items.FirstOrDefault(item => item.Status != EndpointExecutionStatus.Succeeded);
        return new EndpointExecutionStatusSnapshot(
            operationId,
            sourceEndpointId,
            destinationEndpointId,
            runId,
            operationId.Value,
            failed is null ? EndpointExecutionStatus.Succeeded : EndpointExecutionStatus.Failed,
            startedAt,
            _clock.UtcNow,
            failed?.Failure,
            BytesProcessed: items.Sum(item => item.FinalSizeBytes ?? 0),
            TotalBytesExpected: items.Sum(item => item.FinalSizeBytes ?? 0),
            Items: items);
    }

    private static EndpointExecutionItemStatus ItemStatusFrom(
        EndpointExecutionStatusSnapshot status,
        RelativeFilePath relativePath) =>
        new(
            status.ActionId,
            relativePath,
            status.Status,
            status.UpdatedAt,
            status.Failure,
            status.StagedPayloadPath,
            status.FinalDestinationPath,
            status.ExpectedChecksum,
            status.ActualChecksum,
            status.ChecksumAlgorithm,
            status.FinalSizeBytes);

    private EndpointOperationSubmission CompleteDestinationFailure(
        EndpointDestinationVerifyFinalizeRequest request,
        EndpointExecutionStatus status,
        EndpointFailureKind failureKind,
        string message,
        string? actualChecksum,
        long? actualSize)
    {
        _statuses[request.OperationId] = new EndpointExecutionStatusSnapshot(
            request.OperationId,
            request.SourceEndpointId,
            request.DestinationEndpointId,
            request.RunId,
            request.ActionId,
            status,
            _statuses.TryGetValue(request.OperationId, out var current) ? current.CreatedAt : _clock.UtcNow,
            _clock.UtcNow,
            new EndpointFailureClassification(failureKind, message),
            StagedPayloadPath: request.StagedPayloadPath,
            FinalDestinationPath: request.FinalDestinationPath,
            ExpectedChecksum: request.ExpectedChecksum,
            ActualChecksum: actualChecksum,
            ChecksumAlgorithm: request.ExpectedChecksumAlgorithm,
            FinalSizeBytes: actualSize);

        return Submission(request.OperationId, request.DestinationEndpointId, request.OperationKind, EndpointOperationStatus.Failed);
    }

    private string? CheckDestinationPrecondition(EndpointDestinationVerifyFinalizeRequest request)
    {
        var destExists = _fs.FileExists(request.FinalDestinationPath);
        if (request.FinalizationMode == FinalizationMode.CreateNew && destExists)
            return "Final destination already exists and endpoint requested CreateNew.";
        if (request.FinalizationMode != FinalizationMode.Overwrite)
            return null;

        var meta = _fs.TryGetMetadata(request.FinalDestinationPath);
        if (meta is null)
            return "Final destination is missing and endpoint requested Overwrite.";
        if (request.ExpectedDestinationSizeBytes is { } expectedSize && expectedSize != meta.SizeBytes)
            return "Final destination changed since planning (size differs).";
        if (request.ExpectedDestinationLastModifiedUtc is { } expectedMtime && expectedMtime != meta.LastModifiedUtc)
            return "Final destination changed since planning (mtime differs).";

        return null;
    }

    private EndpointOperationSubmission Submission(
        EndpointOperationId operationId,
        EndpointIdentity endpointId,
        EndpointOperationKind kind,
        EndpointOperationStatus status) =>
        new(operationId, endpointId, kind, status, _clock.UtcNow);

    private void TryDelete(string path)
    {
        try { _fs.Delete(path); }
        catch { /* best-effort cleanup for failed local endpoint work */ }
    }

    // Carries immediate progress observations for status and work estimates.
    private sealed class ImmediateProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
