namespace AegisSync.Infrastructure;

public sealed class FileEndpointExecutionWorkClient : IEndpointExecutionWorkClient
{
    private readonly EndpointJobRootMap _endpointJobRoots;
    private readonly JsonEndpointWorkArtifactStore _artifactStore;
    private readonly IEndpointWorkTrustService _trustService;
    private readonly IClock _clock;
    private readonly OrchestratorIdentity _orchestratorId;
    private readonly Dictionary<EndpointOperationId, OperationRecord> _operations = [];

    public FileEndpointExecutionWorkClient(
        EndpointJobRootMap endpointJobRoots,
        JsonEndpointWorkArtifactStore artifactStore,
        IEndpointWorkTrustService trustService,
        IClock clock,
        OrchestratorIdentity orchestratorId)
    {
        _endpointJobRoots = endpointJobRoots ?? throw new ArgumentNullException(nameof(endpointJobRoots));
        _artifactStore = artifactStore ?? throw new ArgumentNullException(nameof(artifactStore));
        _trustService = trustService ?? throw new ArgumentNullException(nameof(trustService));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _orchestratorId = orchestratorId ?? throw new ArgumentNullException(nameof(orchestratorId));
    }

    public async Task<EndpointOperationSubmission> SubmitSourcePushAsync(
        EndpointSourcePushRequest request,
        CancellationToken cancellationToken = default)
    {
        request = request.Validate();
        var submittedAt = _clock.UtcNow;
        var work = new EndpointWorkRequest
        {
            OperationId = request.OperationId,
            OrchestratorId = _orchestratorId,
            EndpointId = request.SourceEndpointId,
            OperationKind = EndpointOperationKind.SourceTransfer,
            RunId = request.RunId,
            SourceEndpointId = request.SourceEndpointId,
            DestinationEndpointId = request.DestinationEndpointId,
            SourceSide = request.SourceSide,
            DestinationSide = request.DestinationSide,
            SourcePath = request.SourcePath,
            DestinationPath = request.FinalDestinationPath,
            StagedPayloadPath = request.DestinationStagedPayloadPath,
            ExpectedSizeBytes = request.PlanProof.ExpectedSizeBytes,
            ExpectedLastModifiedUtc = request.PlanProof.ExpectedLastModifiedUtc,
            ExpectedChecksum = request.PlanProof.ExpectedChecksum,
            ExpectedChecksumAlgorithm = request.PlanProof.ExpectedChecksumAlgorithm ?? "SHA-256",
            RequestedAt = submittedAt
        };

        await PublishAsync(work, cancellationToken);
        _operations[request.OperationId] = new OperationRecord(
            request.OperationId,
            request.SourceEndpointId,
            request.DestinationEndpointId,
            request.SourceEndpointId,
            request.RunId,
            request.ActionId,
            EndpointOperationKind.SourceTransfer,
            request.DestinationStagedPayloadPath,
            request.FinalDestinationPath,
            request.PlanProof.ExpectedChecksum,
            work.ExpectedChecksumAlgorithm,
            request.PlanProof.ExpectedSizeBytes,
            submittedAt);

        return new EndpointOperationSubmission(
            request.OperationId,
            request.SourceEndpointId,
            EndpointOperationKind.SourceTransfer,
            EndpointOperationStatus.Queued,
            submittedAt);
    }

    public Task<EndpointOperationSubmission> SubmitSourceTransferBatchAsync(
        EndpointSourceTransferBatchRequest request,
        CancellationToken cancellationToken = default) =>
        SubmitSourceTransferBatchCoreAsync(request, cancellationToken);

    private async Task<EndpointOperationSubmission> SubmitSourceTransferBatchCoreAsync(
        EndpointSourceTransferBatchRequest request,
        CancellationToken cancellationToken)
    {
        request = request.Validate();
        var submittedAt = _clock.UtcNow;
        var work = new EndpointWorkRequest
        {
            OperationId = request.OperationId,
            OrchestratorId = _orchestratorId,
            EndpointId = request.SourceEndpointId,
            OperationKind = EndpointOperationKind.SourceTransferBatch,
            RunId = request.RunId,
            SourceEndpointId = request.SourceEndpointId,
            DestinationEndpointId = request.DestinationEndpointId,
            RequestedAt = submittedAt,
            Items = request.Items.Select(item => new EndpointWorkItem
            {
                ActionId = item.ActionId,
                RelativePath = item.RelativePath.Value,
                SourceSide = item.SourceSide,
                DestinationSide = item.DestinationSide,
                SourcePath = item.SourcePath,
                DestinationPath = item.FinalDestinationPath,
                StagedPayloadPath = item.DestinationStagedPayloadPath,
                ExpectedSizeBytes = item.PlanProof.ExpectedSizeBytes,
                ExpectedLastModifiedUtc = item.PlanProof.ExpectedLastModifiedUtc,
                ExpectedChecksum = item.PlanProof.ExpectedChecksum,
                ExpectedChecksumAlgorithm = item.PlanProof.ExpectedChecksumAlgorithm ?? "SHA-256",
                FinalizationMode = item.FinalizationMode
            }).ToArray()
        };

        await PublishAsync(work, cancellationToken);
        _operations[request.OperationId] = new OperationRecord(
            request.OperationId,
            request.SourceEndpointId,
            request.DestinationEndpointId,
            request.SourceEndpointId,
            request.RunId,
            request.OperationId.Value,
            EndpointOperationKind.SourceTransferBatch,
            StagedPayloadPath: null,
            FinalDestinationPath: null,
            ExpectedChecksum: null,
            ExpectedChecksumAlgorithm: "SHA-256",
            ExpectedSizeBytes: request.Items.Sum(item => item.PlanProof.ExpectedSizeBytes),
            submittedAt);

        return new EndpointOperationSubmission(
            request.OperationId,
            request.SourceEndpointId,
            EndpointOperationKind.SourceTransferBatch,
            EndpointOperationStatus.Queued,
            submittedAt);
    }

    public async Task<EndpointOperationSubmission> SubmitDestinationVerifyFinalizeAsync(
        EndpointDestinationVerifyFinalizeRequest request,
        CancellationToken cancellationToken = default)
    {
        request = request.Validate();
        var submittedAt = _clock.UtcNow;
        var work = new EndpointWorkRequest
        {
            OperationId = request.OperationId,
            OrchestratorId = _orchestratorId,
            EndpointId = request.DestinationEndpointId,
            OperationKind = EndpointOperationKind.DestinationVerifyFinalize,
            RunId = request.RunId,
            SourceEndpointId = request.SourceEndpointId,
            DestinationEndpointId = request.DestinationEndpointId,
            SourceSide = request.SourceSide,
            DestinationSide = request.DestinationSide,
            DestinationPath = request.FinalDestinationPath,
            StagedPayloadPath = request.StagedPayloadPath,
            ExpectedSizeBytes = request.ExpectedSizeBytes,
            ExpectedLastModifiedUtc = request.ExpectedLastModifiedUtc,
            ExpectedChecksum = request.ExpectedChecksum,
            ExpectedChecksumAlgorithm = request.ExpectedChecksumAlgorithm,
            FinalizationMode = request.FinalizationMode,
            ExpectedDestinationSizeBytes = request.ExpectedDestinationSizeBytes,
            ExpectedDestinationLastModifiedUtc = request.ExpectedDestinationLastModifiedUtc,
            RequestedAt = submittedAt
        };

        await PublishAsync(work, cancellationToken);
        _operations[request.OperationId] = new OperationRecord(
            request.OperationId,
            request.SourceEndpointId,
            request.DestinationEndpointId,
            request.DestinationEndpointId,
            request.RunId,
            request.ActionId,
            EndpointOperationKind.DestinationVerifyFinalize,
            request.StagedPayloadPath,
            request.FinalDestinationPath,
            request.ExpectedChecksum,
            request.ExpectedChecksumAlgorithm,
            request.ExpectedSizeBytes,
            submittedAt);

        return new EndpointOperationSubmission(
            request.OperationId,
            request.DestinationEndpointId,
            EndpointOperationKind.DestinationVerifyFinalize,
            EndpointOperationStatus.Queued,
            submittedAt);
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
            _endpointJobRoots.GetRequired(sourceEndpointId),
            sourceOperationId.Value,
            actionId);
    }

    private async Task<EndpointOperationSubmission> SubmitDestinationVerifyFinalizeBatchCoreAsync(
        EndpointDestinationVerifyFinalizeBatchRequest request,
        CancellationToken cancellationToken)
    {
        request = request.Validate();
        var submittedAt = _clock.UtcNow;
        var work = new EndpointWorkRequest
        {
            OperationId = request.OperationId,
            OrchestratorId = _orchestratorId,
            EndpointId = request.DestinationEndpointId,
            OperationKind = EndpointOperationKind.DestinationVerifyFinalizeBatch,
            RunId = request.RunId,
            SourceEndpointId = request.SourceEndpointId,
            DestinationEndpointId = request.DestinationEndpointId,
            RequestedAt = submittedAt,
            Items = request.Items.Select(item => new EndpointWorkItem
            {
                ActionId = item.ActionId,
                RelativePath = item.RelativePath.Value,
                SourceSide = item.SourceSide,
                DestinationSide = item.DestinationSide,
                DestinationPath = item.FinalDestinationPath,
                StagedPayloadPath = item.StagedPayloadPath,
                SourceProofPath = item.SourceProofPath,
                ExpectedSizeBytes = item.ExpectedSizeBytes,
                ExpectedLastModifiedUtc = item.ExpectedLastModifiedUtc,
                ExpectedChecksum = item.ExpectedChecksum,
                ExpectedChecksumAlgorithm = item.ExpectedChecksumAlgorithm,
                FinalizationMode = item.FinalizationMode,
                ExpectedDestinationSizeBytes = item.ExpectedDestinationSizeBytes,
                ExpectedDestinationLastModifiedUtc = item.ExpectedDestinationLastModifiedUtc
            }).ToArray()
        };

        await PublishAsync(work, cancellationToken);
        _operations[request.OperationId] = new OperationRecord(
            request.OperationId,
            request.SourceEndpointId,
            request.DestinationEndpointId,
            request.DestinationEndpointId,
            request.RunId,
            request.OperationId.Value,
            EndpointOperationKind.DestinationVerifyFinalizeBatch,
            StagedPayloadPath: null,
            FinalDestinationPath: null,
            ExpectedChecksum: null,
            ExpectedChecksumAlgorithm: "SHA-256",
            ExpectedSizeBytes: request.Items.Sum(item => item.ExpectedSizeBytes),
            submittedAt,
            DestinationItems: request.Items);

        return new EndpointOperationSubmission(
            request.OperationId,
            request.DestinationEndpointId,
            EndpointOperationKind.DestinationVerifyFinalizeBatch,
            EndpointOperationStatus.Queued,
            submittedAt);
    }

    public async Task<EndpointExecutionStatusSnapshot?> GetExecutionStatusAsync(
        EndpointOperationId operationId,
        CancellationToken cancellationToken = default)
    {
        if (!_operations.TryGetValue(operationId, out var operation))
            return null;

        try
        {
            return await ReadExecutionStatusAsync(operation, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A disconnected share or a file changing during publication leaves the outcome unknown.
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private async Task<EndpointExecutionStatusSnapshot> ReadExecutionStatusAsync(
        OperationRecord operation,
        CancellationToken cancellationToken)
    {
        var operationId = operation.OperationId;
        var root = _endpointJobRoots.GetRequired(operation.TargetEndpointId);
        var completedPath = EndpointJobLayout.CompletedEndpointWorkResultPath(root, operationId.Value);
        if (File.Exists(completedPath))
        {
            var result = await _artifactStore.ReadResultAsync(completedPath, cancellationToken);
            if (!MatchesOperation(operation, result, out var message))
                return InvalidArtifact(operation, result.CompletedAt, message);
            return MapResult(operation, result);
        }

        var failedPath = EndpointJobLayout.FailedEndpointWorkFailurePath(root, operationId.Value);
        if (File.Exists(failedPath))
        {
            var result = await _artifactStore.ReadResultAsync(failedPath, cancellationToken);
            if (!MatchesOperation(operation, result, out var message))
                return InvalidArtifact(operation, result.CompletedAt, message);

            if (result is { Status: EndpointOperationStatus.Failed, Items: null or { Count: 0 } }
                && operation.DestinationItems is { } destinationItems)
            {
                var verifiedItems = await ReadVerifiedDestinationItemsAsync(root, operation, destinationItems, cancellationToken);
                result = result with { Items = verifiedItems };
            }

            return MapResult(operation, result);
        }

        var progressPath = Path.Combine(
            EndpointJobLayout.Working(root),
            EndpointJobLayout.EndpointWorkProgressFileName(operationId.Value));
        if (File.Exists(progressPath))
        {
            var progress = await _artifactStore.ReadProgressAsync(progressPath, cancellationToken);
            if (!MatchesOperation(operation, progress, out var message))
                return InvalidArtifact(operation, progress.UpdatedAt, message);
            return MapProgress(operation, progress);
        }

        return Queued(operation);
    }

    private async Task<IReadOnlyList<EndpointWorkResultItem>> ReadVerifiedDestinationItemsAsync(
        string root,
        OperationRecord operation,
        IReadOnlyList<EndpointDestinationVerifyFinalizeItem> destinationItems,
        CancellationToken cancellationToken)
    {
        var verified = new List<EndpointWorkResultItem>();
        foreach (var item in destinationItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = EndpointJobLayout.EndpointWorkItemStatePath(root, operation.OperationId.Value, item.ActionId);
            EndpointWorkItemState? state;
            try
            {
                state = await _artifactStore.TryReadItemStateAsync(path, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The batch failure still applies when an individual item record cannot be read.
                continue;
            }

            if (state is not { Status: EndpointWorkItemStatus.Succeeded }
                || state.OperationId != operation.OperationId
                || state.EndpointId != operation.TargetEndpointId
                || state.RunId != operation.RunId
                || state.ActionId != item.ActionId
                || state.RelativePath != item.RelativePath.Value
                || !string.Equals(state.FinalDestinationPath, item.FinalDestinationPath, StringComparison.OrdinalIgnoreCase)
                || state.FinalSizeBytes != item.ExpectedSizeBytes
                || string.IsNullOrWhiteSpace(state.ExpectedChecksum)
                || !string.Equals(state.ActualChecksum, state.ExpectedChecksum, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            verified.Add(new EndpointWorkResultItem
            {
                ActionId = state.ActionId,
                RelativePath = state.RelativePath,
                Status = EndpointOperationStatus.Succeeded,
                StagedPayloadPath = state.StagedPayloadPath,
                DestinationPath = state.FinalDestinationPath,
                ExpectedChecksum = state.ExpectedChecksum,
                ActualChecksum = state.ActualChecksum,
                ChecksumAlgorithm = state.ChecksumAlgorithm,
                FinalSizeBytes = state.FinalSizeBytes
            });
        }

        return verified;
    }

    public async Task<EndpointExecutionStatusSnapshot> CancelExecutionAsync(
        EndpointOperationId operationId,
        CancellationToken cancellationToken = default)
    {
        if (!_operations.TryGetValue(operationId, out var operation))
            throw new InvalidOperationException(
                $"Cannot cancel endpoint operation '{operationId.Value}' because no local submission evidence exists.");

        var now = _clock.UtcNow;
        var cancelOperationId = EndpointOperationId.Parse(operationId.Value + "-cancel");
        var cancelRequest = new EndpointWorkRequest
        {
            OperationId = cancelOperationId,
            OrchestratorId = _orchestratorId,
            EndpointId = operation.TargetEndpointId,
            OperationKind = EndpointOperationKind.CancelOperation,
            RequestedAt = now
        };

        await PublishAsync(cancelRequest, cancellationToken);

        return new EndpointExecutionStatusSnapshot(
            operation.OperationId,
            operation.SourceEndpointId,
            operation.DestinationEndpointId,
            operation.RunId,
            operation.ActionId,
            EndpointExecutionStatus.Cancelled,
            operation.CreatedAt,
            now,
            new EndpointFailureClassification(
                EndpointFailureKind.Cancelled,
                "Endpoint cancellation requested through durable endpoint work."));
    }

    private async Task PublishAsync(EndpointWorkRequest request, CancellationToken cancellationToken)
    {
        // A registered operation was already published or found in the endpoint spool.
        // A temporarily invisible artifact must not cause another publication during follow-up.
        if (_operations.ContainsKey(request.OperationId))
            return;

        var root = _endpointJobRoots.GetRequired(request.EndpointId);
        var incoming = EndpointJobLayout.Incoming(root);
        var path = Path.Combine(
            incoming,
            EndpointJobLayout.EndpointWorkRequestFileName(request.OperationId.Value));
        if (EndpointWorkArtifactExists(root, request.OperationId))
            return;

        Directory.CreateDirectory(incoming);
        await _artifactStore.WriteRequestAsync(_trustService.Sign(request.Validate()), path, cancellationToken);
    }

    private static bool EndpointWorkArtifactExists(string root, EndpointOperationId operationId)
    {
        var requestFileName = EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value);
        return File.Exists(EndpointJobLayout.CompletedEndpointWorkResultPath(root, operationId.Value)) ||
               File.Exists(EndpointJobLayout.FailedEndpointWorkFailurePath(root, operationId.Value)) ||
               File.Exists(Path.Combine(EndpointJobLayout.Working(root), requestFileName)) ||
               File.Exists(Path.Combine(EndpointJobLayout.Incoming(root), requestFileName));
    }

    private static EndpointExecutionStatusSnapshot Queued(OperationRecord operation) =>
        new(
            operation.OperationId,
            operation.SourceEndpointId,
            operation.DestinationEndpointId,
            operation.RunId,
            operation.ActionId,
            EndpointExecutionStatus.Queued,
            operation.CreatedAt,
            operation.CreatedAt,
            StagedPayloadPath: operation.StagedPayloadPath,
            FinalDestinationPath: operation.FinalDestinationPath,
            ExpectedChecksum: operation.ExpectedChecksum,
            ChecksumAlgorithm: operation.ExpectedChecksumAlgorithm,
            FinalSizeBytes: operation.ExpectedSizeBytes);

    private static EndpointExecutionStatusSnapshot MapProgress(
        OperationRecord operation,
        EndpointWorkProgress progress)
    {
        var status = progress.Status switch
        {
            EndpointOperationStatus.Queued => EndpointExecutionStatus.Queued,
            EndpointOperationStatus.Running => operation.OperationKind is EndpointOperationKind.SourceTransfer
                    or EndpointOperationKind.SourceTransferBatch
                ? EndpointExecutionStatus.SourceProving
                : EndpointExecutionStatus.DestinationVerifying,
            EndpointOperationStatus.Succeeded => EndpointExecutionStatus.Succeeded,
            EndpointOperationStatus.Failed => EndpointExecutionStatus.Failed,
            EndpointOperationStatus.Cancelled => EndpointExecutionStatus.Cancelled,
            EndpointOperationStatus.Rejected => EndpointExecutionStatus.Rejected,
            _ => EndpointExecutionStatus.Failed
        };

        var items = progress.Items?
            .Select(item => MapResultItem(
                operation,
                progress.UpdatedAt,
                fallbackFailureKind: null,
                fallbackMessage: progress.Message,
                item))
            .ToArray();

        return new EndpointExecutionStatusSnapshot(
            operation.OperationId,
            operation.SourceEndpointId,
            operation.DestinationEndpointId,
            operation.RunId,
            operation.ActionId,
            status,
            operation.CreatedAt,
            progress.UpdatedAt,
            StagedPayloadPath: operation.StagedPayloadPath,
            FinalDestinationPath: operation.FinalDestinationPath,
            ExpectedChecksum: operation.ExpectedChecksum,
            ChecksumAlgorithm: operation.ExpectedChecksumAlgorithm,
            FinalSizeBytes: operation.ExpectedSizeBytes,
            BytesProcessed: progress.BytesProcessed,
            TotalBytesExpected: progress.TotalBytesExpected,
            CurrentActionId: progress.CurrentActionId,
            CurrentRelativePath: string.IsNullOrWhiteSpace(progress.CurrentPath)
                ? null
                : RelativeFilePath.Parse(progress.CurrentPath),
            Items: items);
    }

    private static bool MatchesOperation(
        OperationRecord operation,
        EndpointWorkProgress progress,
        out string message)
    {
        if (!string.Equals(progress.OperationId.Value, operation.OperationId.Value, StringComparison.Ordinal))
        {
            message =
                $"Endpoint progress operation id '{progress.OperationId.Value}' does not match expected operation '{operation.OperationId.Value}'.";
            return false;
        }

        if (!string.Equals(progress.EndpointId.Value, operation.TargetEndpointId.Value, StringComparison.OrdinalIgnoreCase))
        {
            message =
                $"Endpoint progress endpoint id '{progress.EndpointId.Value}' does not match expected endpoint '{operation.TargetEndpointId.Value}'.";
            return false;
        }

        message = "";
        return true;
    }

    private static bool MatchesOperation(
        OperationRecord operation,
        EndpointWorkResult result,
        out string message)
    {
        if (!string.Equals(result.OperationId.Value, operation.OperationId.Value, StringComparison.Ordinal))
        {
            message =
                $"Endpoint result operation id '{result.OperationId.Value}' does not match expected operation '{operation.OperationId.Value}'.";
            return false;
        }

        if (!string.Equals(result.EndpointId.Value, operation.TargetEndpointId.Value, StringComparison.OrdinalIgnoreCase))
        {
            message =
                $"Endpoint result endpoint id '{result.EndpointId.Value}' does not match expected endpoint '{operation.TargetEndpointId.Value}'.";
            return false;
        }

        message = "";
        return true;
    }

    private static EndpointExecutionStatusSnapshot InvalidArtifact(
        OperationRecord operation,
        DateTimeOffset updatedAt,
        string message) =>
        new(
            operation.OperationId,
            operation.SourceEndpointId,
            operation.DestinationEndpointId,
            operation.RunId,
            operation.ActionId,
            EndpointExecutionStatus.Failed,
            operation.CreatedAt,
            updatedAt,
            new EndpointFailureClassification(
                EndpointFailureKind.InvalidOrUntrustedResponse,
                message),
            operation.StagedPayloadPath,
            operation.FinalDestinationPath,
            operation.ExpectedChecksum,
            ChecksumAlgorithm: operation.ExpectedChecksumAlgorithm,
            FinalSizeBytes: operation.ExpectedSizeBytes);

    private static EndpointExecutionStatusSnapshot MapResult(
        OperationRecord operation,
        EndpointWorkResult result)
    {
        var status = result.Status switch
        {
            EndpointOperationStatus.Succeeded => EndpointExecutionStatus.Succeeded,
            EndpointOperationStatus.Cancelled => EndpointExecutionStatus.Cancelled,
            EndpointOperationStatus.Rejected => EndpointExecutionStatus.Rejected,
            EndpointOperationStatus.Failed when IsDestinationVerificationFailure(operation, result) =>
                EndpointExecutionStatus.DestinationVerificationFailed,
            EndpointOperationStatus.Failed => EndpointExecutionStatus.Failed,
            _ => EndpointExecutionStatus.Failed
        };

        var failure = status == EndpointExecutionStatus.Succeeded
            ? null
            : new EndpointFailureClassification(
                result.FailureKind ?? EndpointFailureKind.EndpointReturnedError,
                result.Message ?? status.ToString());
        var items = result.Items?
            .Select(item => MapResultItem(
                operation,
                result.CompletedAt,
                result.FailureKind,
                result.Message,
                item))
            .ToArray();

        return new EndpointExecutionStatusSnapshot(
            operation.OperationId,
            operation.SourceEndpointId,
            operation.DestinationEndpointId,
            operation.RunId,
            operation.ActionId,
            status,
            operation.CreatedAt,
            result.CompletedAt,
            failure,
            operation.StagedPayloadPath,
            operation.FinalDestinationPath,
            result.ExpectedChecksum ?? operation.ExpectedChecksum,
            result.ActualChecksum,
            result.ChecksumAlgorithm ?? operation.ExpectedChecksumAlgorithm,
            result.FinalSizeBytes ?? operation.ExpectedSizeBytes,
            BytesProcessed: result.TotalBytes ?? items?.Sum(item => item.FinalSizeBytes ?? 0) ?? 0,
            TotalBytesExpected: operation.ExpectedSizeBytes,
            Items: items);
    }

    private static EndpointExecutionItemStatus MapResultItem(
        OperationRecord operation,
        DateTimeOffset updatedAt,
        EndpointFailureKind? fallbackFailureKind,
        string? fallbackMessage,
        EndpointWorkResultItem item)
    {
        var status = item.Status switch
        {
            EndpointOperationStatus.Succeeded => EndpointExecutionStatus.Succeeded,
            EndpointOperationStatus.Cancelled => EndpointExecutionStatus.Cancelled,
            EndpointOperationStatus.Rejected => EndpointExecutionStatus.Rejected,
            EndpointOperationStatus.Failed when IsDestinationVerificationFailure(operation, item) =>
                EndpointExecutionStatus.DestinationVerificationFailed,
            EndpointOperationStatus.Failed => EndpointExecutionStatus.Failed,
            _ => EndpointExecutionStatus.Failed
        };
        var failure = status == EndpointExecutionStatus.Succeeded
            ? null
            : new EndpointFailureClassification(
                item.FailureKind ?? fallbackFailureKind ?? EndpointFailureKind.EndpointReturnedError,
                item.Message ?? fallbackMessage ?? status.ToString());

        return new EndpointExecutionItemStatus(
            item.ActionId,
            RelativeFilePath.Parse(item.RelativePath),
            status,
            updatedAt,
            failure,
            item.StagedPayloadPath,
            item.DestinationPath,
            item.ExpectedChecksum,
            item.ActualChecksum,
            item.ChecksumAlgorithm,
            item.FinalSizeBytes);
    }

    private static bool IsDestinationVerificationFailure(OperationRecord operation, EndpointWorkResult result) =>
        operation.OperationKind == EndpointOperationKind.DestinationVerifyFinalize &&
        !string.IsNullOrWhiteSpace(result.ExpectedChecksum) &&
        !string.IsNullOrWhiteSpace(result.ActualChecksum) &&
        !string.Equals(result.ExpectedChecksum, result.ActualChecksum, StringComparison.OrdinalIgnoreCase);

    private static bool IsDestinationVerificationFailure(OperationRecord operation, EndpointWorkResultItem item) =>
        operation.OperationKind == EndpointOperationKind.DestinationVerifyFinalizeBatch &&
        !string.IsNullOrWhiteSpace(item.ExpectedChecksum) &&
        !string.IsNullOrWhiteSpace(item.ActualChecksum) &&
        !string.Equals(item.ExpectedChecksum, item.ActualChecksum, StringComparison.OrdinalIgnoreCase);

    private sealed record OperationRecord(
        EndpointOperationId OperationId,
        EndpointIdentity SourceEndpointId,
        EndpointIdentity DestinationEndpointId,
        EndpointIdentity TargetEndpointId,
        string RunId,
        string ActionId,
        EndpointOperationKind OperationKind,
        string? StagedPayloadPath,
        string? FinalDestinationPath,
        string? ExpectedChecksum,
        string? ExpectedChecksumAlgorithm,
        long? ExpectedSizeBytes,
        DateTimeOffset CreatedAt,
        IReadOnlyList<EndpointDestinationVerifyFinalizeItem>? DestinationItems = null);
}
