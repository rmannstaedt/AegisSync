namespace AegisSync.Infrastructure;

// Publishes signed execution batches and reads endpoint evidence through the work spools.
public sealed class FileEndpointExecutionWorkClient : IEndpointExecutionWorkClient, IEndpointOperatorControlClient, IEndpointDispatchLifetime
{
    private readonly EndpointJobRootMap _endpointJobRoots;
    private readonly IEndpointWorkArtifactStore _artifactStore;
    private readonly IEndpointWorkTrustService _trustService;
    private readonly IClock _clock;
    private readonly OrchestratorIdentity _orchestratorId;
    private readonly EndpointSpoolAvailability? _availability;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EndpointOperationId, OperationRecord> _operations = new();

    public FileEndpointExecutionWorkClient(
        EndpointJobRootMap endpointJobRoots,
        IEndpointWorkArtifactStore artifactStore,
        IEndpointWorkTrustService trustService,
        IClock clock,
        OrchestratorIdentity orchestratorId,
        EndpointSpoolAvailability? availability = null)
    {
        _endpointJobRoots = endpointJobRoots ?? throw new ArgumentNullException(nameof(endpointJobRoots));
        _artifactStore = artifactStore ?? throw new ArgumentNullException(nameof(artifactStore));
        _trustService = trustService ?? throw new ArgumentNullException(nameof(trustService));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _orchestratorId = orchestratorId ?? throw new ArgumentNullException(nameof(orchestratorId));
        _availability = availability;
    }

    public void ReleaseSettledRun(string runId)
    {
        foreach (var entry in _operations)
            if (entry.Value.RunId == runId)
                _operations.TryRemove(entry);
    }

    public async Task<EndpointDispatchState> InspectAsync(string folder, JobEndpointOperation route, CancellationToken ct)
    {
        var id = EndpointOperationId.Parse(route.OperationId);
        var endpoint = EndpointIdentity.Parse(route.EndpointId);
        var root = _endpointJobRoots.GetRequired(endpoint);
        if (_availability?.CanAccess(root) == false)
            return EndpointDispatchState.Unknown;

        var attempted = ControlEntryExists(DispatchPath(folder, id)) || _operations.ContainsKey(id);
        if (!attempted && !EndpointWorkArtifactExists(root, id))
        {
            // A missing/disconnected share is not proof of an empty spool.
            return Directory.Exists(root) ? EndpointDispatchState.NotPublished : EndpointDispatchState.Unknown;
        }

        return await EndpointCessationEvidence.ReadAsync(_artifactStore, root, id, endpoint, ct) is null
            ? EndpointDispatchState.Unknown : EndpointDispatchState.Stopped;
    }

    public async Task<bool> TryResumeMirrorObservationAsync(string jobFolder, EndpointMirrorBatchRequest request,
        CancellationToken cancellationToken)
    {
        var expected = CreateMirrorBatch(request);
        try
        {
            if (!_operations.ContainsKey(expected.OperationId))
            {
                var root = _endpointJobRoots.GetRequired(expected.EndpointId);
                if (_availability?.CanAccess(root) == false)
                    throw new EndpointWorkStillRunningException($"Endpoint '{expected.EndpointId}' is unavailable.");
                if (!EndpointWorkArtifactExists(root, expected.OperationId))
                    return false;
            }

            var published = await ReadSealedBatchAsync(jobFolder, expected, cancellationToken)
                ?? throw new InvalidDataException("A published mirror operation has no saved signed dispatch.");
            RegisterBatch(published);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new EndpointWorkStillRunningException($"Mirror dispatch evidence is pending: {ex.Message}");
        }
    }

    public async Task DeliverMirrorBatchAsync(string jobFolder, EndpointMirrorBatchRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var sealedWork = await SealBatchAsync(jobFolder, CreateMirrorBatch(request), cancellationToken);
            await PublishAsync(sealedWork, cancellationToken, jobFolder, request.Publication);
            RegisterBatch(sealedWork);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new EndpointWorkStillRunningException($"Mirror delivery evidence is pending: {ex.Message}");
        }
    }

    private EndpointWorkRequest CreateMirrorBatch(EndpointMirrorBatchRequest request)
    {
        var source = request.Side == request.SourceSide;
        return new EndpointWorkRequest
        {
            SchemaVersion = SchemaFor(request.ExpectedSyncRoot),
            ExpectedSyncRoot = request.ExpectedSyncRoot,
            SourceSide = request.ExpectedSyncRoot is null ? null : request.SourceSide,
            DestinationSide = request.ExpectedSyncRoot is null ? null : request.SourceSide.Opposite(),
            OperationId = request.OperationId, RunId = request.RunId, RootPath = request.RootPath,
            OrchestratorId = _orchestratorId, RequestedAt = _clock.UtcNow,
            RecoveryHours = request.Publication?.RecoveryHours ?? AutomaticRecovery.DefaultHours,
            SourceEndpointId = ManagedEndpointRoles.ForSide(request.SourceSide),
            DestinationEndpointId = ManagedEndpointRoles.ForSide(request.SourceSide.Opposite()),
            EndpointId = ManagedEndpointRoles.ForSide(request.Side),
            OperationKind = source ? EndpointOperationKind.MirrorSourceCheck : EndpointOperationKind.MirrorDestinationApply,
            Items = request.Items
        };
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
        var work = CreateSourceBatch(request);
        await PublishAsync(work, cancellationToken);
        return RegisterBatch(work);
    }

    private EndpointWorkRequest CreateSourceBatch(EndpointSourceTransferBatchRequest request)
    {
        request = request.Validate();
        return new EndpointWorkRequest
        {
            SchemaVersion = SchemaFor(request.ExpectedSyncRoot),
            ExpectedSyncRoot = request.ExpectedSyncRoot,
            RootPath = request.SourceRoot,
            SourceSide = request.ExpectedSyncRoot is null ? null : request.Items[0].SourceSide,
            DestinationSide = request.ExpectedSyncRoot is null ? null : request.Items[0].DestinationSide,
            OperationId = request.OperationId,
            OrchestratorId = _orchestratorId,
            EndpointId = request.SourceEndpointId,
            OperationKind = EndpointOperationKind.SourceTransferBatch,
            RecoveryHours = request.DispatchPreconditions.Publication?.RecoveryHours ?? AutomaticRecovery.DefaultHours,
            RunId = request.RunId,
            SourceEndpointId = request.SourceEndpointId,
            DestinationEndpointId = request.DestinationEndpointId,
            RequestedAt = _clock.UtcNow,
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
        var work = CreateDestinationBatch(request);
        await PublishAsync(work, cancellationToken);
        return RegisterBatch(work, request.Items);
    }

    private EndpointWorkRequest CreateDestinationBatch(EndpointDestinationVerifyFinalizeBatchRequest request)
    {
        request = request.Validate();
        return new EndpointWorkRequest
        {
            SchemaVersion = SchemaFor(request.ExpectedSyncRoot),
            ExpectedSyncRoot = request.ExpectedSyncRoot,
            RootPath = request.DestinationRoot,
            SourceSide = request.ExpectedSyncRoot is null ? null : request.Items[0].SourceSide,
            DestinationSide = request.ExpectedSyncRoot is null ? null : request.Items[0].DestinationSide,
            OperationId = request.OperationId,
            OrchestratorId = _orchestratorId,
            EndpointId = request.DestinationEndpointId,
            OperationKind = EndpointOperationKind.DestinationVerifyFinalizeBatch,
            RecoveryHours = request.Publication?.RecoveryHours ?? AutomaticRecovery.DefaultHours,
            RunId = request.RunId,
            SourceEndpointId = request.SourceEndpointId,
            DestinationEndpointId = request.DestinationEndpointId,
            RequestedAt = _clock.UtcNow,
            Items = request.Items.Select(item => new EndpointWorkItem
            {
                ActionId = item.ActionId,
                RelativePath = item.RelativePath.Value,
                SourceSide = item.SourceSide,
                DestinationSide = item.DestinationSide,
                DestinationPath = item.FinalDestinationPath,
                StagedPayloadPath = item.StagedPayloadPath,
                SourceProofPath = item.SourceProofPath,
                SourcePathView = item.SourcePathView,
                ExpectedSizeBytes = item.ExpectedSizeBytes,
                ExpectedLastModifiedUtc = item.ExpectedLastModifiedUtc,
                ExpectedChecksum = item.ExpectedChecksum,
                ExpectedChecksumAlgorithm = item.ExpectedChecksumAlgorithm,
                FinalizationMode = item.FinalizationMode,
                ExpectedDestinationSizeBytes = item.ExpectedDestinationSizeBytes,
                ExpectedDestinationLastModifiedUtc = item.ExpectedDestinationLastModifiedUtc,
                ExpectedDestinationChecksum = item.ExpectedDestinationChecksum,
                MatchDestinationByMetadata = item.MatchDestinationByMetadata
            }).ToArray()
        };

    }

    private static string SchemaFor(ObservedSyncRoot? root) => root is null
        ? EndpointWorkRequest.CurrentSchemaVersion : EndpointWorkRequest.TwoWaySchemaVersion;

    private EndpointOperationSubmission RegisterBatch(
        EndpointWorkRequest work, IReadOnlyList<EndpointDestinationVerifyFinalizeItem>? destinationItems = null)
    {
        _operations[work.OperationId] = new OperationRecord(
            work.OperationId,
            work.SourceEndpointId!,
            work.DestinationEndpointId!,
            work.EndpointId,
            work.RunId!,
            work.OperationId.Value,
            work.OperationKind,
            StagedPayloadPath: null,
            FinalDestinationPath: null,
            ExpectedChecksum: null,
            ExpectedChecksumAlgorithm: "SHA-256",
            ExpectedSizeBytes: work.Items!.Sum(item => item.ExpectedSizeBytes ?? 0),
            work.RequestedAt,
            DestinationItems: destinationItems,
            ConfiguredRootActionId: work.ExpectedSyncRoot is null ? null :
                work.Items!.FirstOrDefault(item => item.RelativePath == ".")?.ActionId);

        return new EndpointOperationSubmission(
            work.OperationId,
            work.EndpointId,
            work.OperationKind,
            EndpointOperationStatus.Queued,
            work.RequestedAt);
    }

    public bool NeedsCopyBatchDelivery(string runId) =>
        !IsKnown(EndpointCopyBatchOperations.SourceFor(runId)) ||
        !IsKnown(EndpointCopyBatchOperations.DestinationFor(runId));

    public async Task<bool> DeliverOperatorControlAsync(
        JobControlIntent intent, EndpointOperationId operation, EndpointIdentity endpoint,
        CancellationToken cancellationToken)
    {
        var root = _endpointJobRoots.GetRequired(endpoint);
        if (_availability?.CanAccess(root) == false)
            return false;
        var ticket = EndpointJobLayout.ControlTicket(operation, intent.Revision);
        var path = EndpointJobLayout.ControlRequestPath(root, operation.Value);
        var expected = _trustService.Sign(new EndpointWorkRequest
        {
            OperationId = ticket,
            OrchestratorId = _orchestratorId,
            EndpointId = endpoint,
            OperationKind = EndpointOperationKind.CancelOperation,
            RootPath = operation.Value,
            RunId = intent.RunId,
            ControlMode = intent.Mode,
            ControlRevision = intent.Revision,
            Pauses = intent.Pauses.Length == 0 ? null : intent.Pauses,
            RequestedAt = intent.RequestedAt
        });

        try
        {
            var current = File.Exists(path) ? await _artifactStore.ReadRequestAsync(path, cancellationToken) : null;
            if (current is not null && _trustService.Sign(current).Authorization == current.Authorization &&
                current.ControlRevision > intent.Revision)
                return false;
            if (current?.Authorization != expected.Authorization)
                await _artifactStore.WriteRequestAsync(expected, path, cancellationToken);

            if (await EndpointCessationEvidence.ReadAsync(_artifactStore, root, ticket, endpoint, cancellationToken) is { } ack)
                return ack.Status == EndpointOperationStatus.Succeeded;

            if (await EndpointCessationEvidence.ReadAsync(_artifactStore, root, operation, endpoint, cancellationToken) is not null)
                return true;

            var workName = EndpointJobLayout.EndpointWorkRequestFileName(operation.Value);
            // Probe incoming first so a request being claimed is still observed in working.
            if (intent.Mode == JobControlMode.Cancel && ControlEntryExists(Path.Combine(EndpointJobLayout.Incoming(root), workName)))
                return false;
            if (ControlEntryExists(Path.Combine(EndpointJobLayout.Working(root), workName)))
                return intent.Mode == JobControlMode.Resume;

            // If publication is still pending, a later claim must honor the durable control before starting.
            return (await _artifactStore.ReadRequestAsync(path, cancellationToken)).Authorization == expected.Authorization;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException || IsInvalidArtifact(ex))
        {
            return false;
        }
    }

    private static bool IsInvalidArtifact(Exception ex) =>
        ex is InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or ArgumentException or
            FormatException or InvalidOperationException or OverflowException or NotSupportedException;

    private static bool ControlEntryExists(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
                throw new InvalidDataException($"Expected an endpoint control file at '{path}', found a directory.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private bool IsKnown(EndpointOperationId operationId) =>
        _operations.ContainsKey(operationId) ||
        _endpointJobRoots.RootsByEndpointId.Values.Any(root =>
            _availability?.CanAccess(root) != false && EndpointWorkArtifactExists(root, operationId));

    // Recover delivery from the saved copy requests so partial publication keeps the same operation identities.
    public async Task DeliverCopyBatchAsync(
        string jobFolder, EndpointSourceTransferBatchRequest source,
        EndpointDestinationVerifyFinalizeBatchRequest destination, CancellationToken cancellationToken)
    {
        var expectedSource = CreateSourceBatch(source);
        var expectedDestination = CreateDestinationBatch(destination);
        _endpointJobRoots.GetRequired(expectedSource.EndpointId);
        _endpointJobRoots.GetRequired(expectedDestination.EndpointId);

        try
        {
            var sealedSource = await SealBatchAsync(jobFolder, expectedSource, cancellationToken);
            var sealedDestination = await SealBatchAsync(jobFolder, expectedDestination, cancellationToken);

            await PublishAsync(sealedSource, cancellationToken, jobFolder, source.DispatchPreconditions.Publication);
            RegisterBatch(sealedSource);
            await PublishAsync(sealedDestination, cancellationToken, jobFolder, destination.Publication);
            RegisterBatch(sealedDestination, destination.Items);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new EndpointWorkStillRunningException($"Endpoint delivery evidence is pending: {ex.Message}");
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or NotSupportedException)
        {
            var sourceSettled = await TrySettleRejectedDispatchAsync(expectedSource, cancellationToken);
            var destinationSettled = await TrySettleRejectedDispatchAsync(expectedDestination, cancellationToken);
            if (!sourceSettled || !destinationSettled)
                throw new EndpointWorkStillRunningException("Settling previously published work before failing an invalid dispatch.");
            throw new EndpointDispatchRejectedException(ex.Message, ex);
        }
    }

    private async Task<bool> TrySettleRejectedDispatchAsync(EndpointWorkRequest expected, CancellationToken cancellationToken)
    {
        var root = _endpointJobRoots.GetRequired(expected.EndpointId);
        if (!EndpointWorkArtifactExists(root, expected.OperationId) && !_operations.ContainsKey(expected.OperationId))
            return Directory.Exists(root);

        RegisterBatch(expected);
        var state = await GetExecutionStatusAsync(expected.OperationId, cancellationToken);
        if (state?.Status is EndpointExecutionStatus.Succeeded or EndpointExecutionStatus.Failed or
            EndpointExecutionStatus.Cancelled or EndpointExecutionStatus.Rejected or EndpointExecutionStatus.DestinationVerificationFailed)
            return true;

        try
        {
            await CancelExecutionAsync(expected.OperationId, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        return false;
    }

    private async Task<EndpointWorkRequest> SealBatchAsync(
        string jobFolder, EndpointWorkRequest expected, CancellationToken cancellationToken)
    {
        if (await ReadSealedBatchAsync(jobFolder, expected, cancellationToken, includePrepared: true) is { } existing)
            return existing;

        var signed = _trustService.Sign(expected.Validate());
        await _artifactStore.WriteRequestAsync(signed, PreparedPath(jobFolder, expected.OperationId), cancellationToken);
        return signed;
    }

    private static string PreparedPath(string jobFolder, EndpointOperationId operationId) =>
        DispatchPath(jobFolder, operationId) + ".prepared";

    private static string DispatchPath(string jobFolder, EndpointOperationId operationId) =>
        Path.Combine(jobFolder, "endpoint-dispatch", EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value));

    private async Task<EndpointWorkRequest?> ReadSealedBatchAsync(
        string jobFolder, EndpointWorkRequest expected, CancellationToken cancellationToken, bool includePrepared = false)
    {
        var attempted = DispatchPath(jobFolder, expected.OperationId);
        var prepared = PreparedPath(jobFolder, expected.OperationId);
        var hasAttempt = ControlEntryExists(attempted);
        var hasPrepared = ControlEntryExists(prepared);
        if (hasAttempt && hasPrepared)
            throw new InvalidDataException("Conflicting local dispatch records.");
        if (!hasAttempt && !(includePrepared && hasPrepared))
            return null;
        var sealedRequest = await _artifactStore.ReadRequestAsync(hasAttempt ? attempted : prepared, cancellationToken);

        // Recovery can already have credited some rows. The remaining rows must be an
        // exact subset of the originally signed batch.
        // A one-way request sealed before folder evidence was added still owns its original work.
        var expectedHeader = expected with { Items = null };
        if (sealedRequest.RootPath is null && expected.SchemaVersion == EndpointWorkRequest.CurrentSchemaVersion)
            expectedHeader = expectedHeader with { RootPath = null };
        if (_trustService.Sign(sealedRequest).Authorization != sealedRequest.Authorization ||
            sealedRequest with { RequestedAt = expected.RequestedAt, Authorization = null, Items = null } !=
            expectedHeader)
            throw new InvalidDataException("The saved endpoint dispatch does not match the approved run.");

        var approvedItems = sealedRequest.Items!.ToDictionary(item => item.ActionId, StringComparer.Ordinal);
        if (expected.Items!.Any(item => !approvedItems.TryGetValue(item.ActionId, out var saved) || item != saved))
            throw new InvalidDataException("A recovered work item differs from its signed endpoint dispatch.");

        return sealedRequest;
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
        catch (Exception ex) when (IsInvalidArtifact(ex))
        {
            return InvalidArtifact(operation, _clock.UtcNow, ex.Message);
        }
    }

    private async Task<EndpointExecutionStatusSnapshot> ReadExecutionStatusAsync(
        OperationRecord operation,
        CancellationToken cancellationToken)
    {
        var operationId = operation.OperationId;
        var root = _endpointJobRoots.GetRequired(operation.TargetEndpointId);
        if (_availability?.CanAccess(root) == false)
            throw new IOException($"Endpoint '{operation.TargetEndpointId}' is unavailable.");
        if (await EndpointCessationEvidence.ReadAsync(_artifactStore, root, operationId,
                operation.TargetEndpointId, cancellationToken) is { } result)
        {
            if (result is { Status: EndpointOperationStatus.Failed, Items: null or { Count: 0 } }
                && operation.DestinationItems is { } destinationItems)
            {
                var verifiedItems = await ReadVerifiedDestinationItemsAsync(root, operation, destinationItems, cancellationToken);
                result = result with { Items = verifiedItems };
            }

            return await IncludeInterruptionAsync(operation, root,
                MapResult(operation, CheckDestinationResults(operation, result)), cancellationToken);
        }

        var progressPath = Path.Combine(
            EndpointJobLayout.Working(root),
            EndpointJobLayout.EndpointWorkProgressFileName(operationId.Value));
        if (await EndpointArtifactReader.ReadIfPresentAsync(
                progressPath, _artifactStore.ReadProgressAsync, cancellationToken) is { } progress)
        {
            if (!MatchesOperation(operation, progress, out var message))
                return InvalidArtifact(operation, progress.UpdatedAt, message);
            return MapProgress(operation, progress);
        }

        return Queued(operation);
    }

    private async Task<EndpointExecutionStatusSnapshot> IncludeInterruptionAsync(OperationRecord operation,
        string root, EndpointExecutionStatusSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (operation.OperationKind is (EndpointOperationKind.SourceTransferBatch or
                EndpointOperationKind.DestinationVerifyFinalizeBatch) &&
            await EndpointWorkInterruption.WasRecoveredAsync(_artifactStore, root, operation.OperationId,
                operation.TargetEndpointId, operation.RunId, cancellationToken))
            return snapshot with { RecoveredInterruptedRequest = true };

        return snapshot;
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

            if (state is not { Status: EndpointWorkItemStatus.Succeeded, AttemptCount: >= 0 and < 3 }
                || !string.Equals(state.StagedPayloadPath, item.StagedPayloadPath, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(state.SourceProofPath, item.SourceProofPath, StringComparison.OrdinalIgnoreCase)
                || !EndpointCompletionEvidence.MatchesIdentity(
                    state, operation.OperationId, operation.TargetEndpointId, operation.RunId, item.ActionId,
                    item.RelativePath.Value, item.SourceSide)
                || !EndpointCompletionEvidence.MatchesDestination(
                    item.FinalDestinationPath, item.ExpectedSizeBytes, item.ExpectedChecksum, item.ExpectedChecksumAlgorithm,
                    state.FinalDestinationPath, state.FinalSizeBytes, state.ExpectedChecksum, state.ActualChecksum, state.ChecksumAlgorithm))
            {
                continue;
            }

            verified.Add(new EndpointWorkResultItem
            {
                ActionId = state.ActionId,
                RelativePath = state.RelativePath,
                Status = EndpointOperationStatus.Succeeded,
                AttemptCount = state.AttemptCount,
                Message = state.CompletionMessage,
                StagedPayloadPath = state.StagedPayloadPath,
                DestinationPath = state.FinalDestinationPath,
                ExpectedChecksum = state.ExpectedChecksum,
                ActualChecksum = state.ActualChecksum,
                ChecksumAlgorithm = state.ChecksumAlgorithm,
                FinalSizeBytes = state.FinalSizeBytes,
                VerifiedCopyRoots = state.VerifiedCopyRoots
            });
        }

        return verified;
    }

    private static EndpointWorkResult CheckDestinationResults(OperationRecord operation, EndpointWorkResult result)
    {
        if (operation.DestinationItems is not { } expectedItems || result.Items is not { } results)
            return result;

        var expectedById = expectedItems.ToDictionary(item => item.ActionId, StringComparer.Ordinal);
        var validated = results.GroupBy(item => item.ActionId, StringComparer.Ordinal)
            .Where(items => expectedById.ContainsKey(items.Key))
            .Select(items =>
            {
                var item = items.First();
                var expected = expectedById[item.ActionId];
                if (items.Count() == 1 && item.RelativePath == expected.RelativePath.Value &&
                    (item.Status != EndpointOperationStatus.Succeeded ||
                    item.AttemptCount is >= 0 and < 3 &&
                    EndpointCompletionEvidence.MatchesDestination(
                        expected.FinalDestinationPath, expected.ExpectedSizeBytes, expected.ExpectedChecksum, expected.ExpectedChecksumAlgorithm,
                        item.DestinationPath, item.FinalSizeBytes, item.ExpectedChecksum, item.ActualChecksum, item.ChecksumAlgorithm)))
                    return item;

                return item with
                {
                    RelativePath = expected.RelativePath.Value,
                    Status = EndpointOperationStatus.Rejected,
                    FailureKind = EndpointFailureKind.InvalidOrUntrustedResponse,
                    Message = "Destination evidence did not match the approved work item."
                };
            }).ToArray();
        return result with { Items = validated };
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

    private async Task PublishAsync(EndpointWorkRequest request, CancellationToken cancellationToken,
        string? jobFolder = null, EndpointPublicationGuard? publication = null)
    {
        // A registered operation was already published or found in the endpoint spool.
        // A temporarily invisible artifact must not cause another publication during follow-up.
        if (_operations.ContainsKey(request.OperationId))
            return;

        var root = _endpointJobRoots.GetRequired(request.EndpointId);
        if (_availability?.CanAccess(root) == false)
            throw new IOException($"Endpoint '{request.EndpointId}' is unavailable.");
        var incoming = EndpointJobLayout.Incoming(root);
        var path = Path.Combine(
            incoming,
            EndpointJobLayout.EndpointWorkRequestFileName(request.OperationId.Value));
        if (EndpointWorkArtifactExists(root, request.OperationId))
            return;

        Directory.CreateDirectory(incoming);
        var signed = request.Authorization is null ? _trustService.Sign(request.Validate()) : request.Validate();
        publication?.RequireOpen();
        if (jobFolder is not null)
        {
            // Both sides are signed before the first send. Only this atomic transition permits
            // delivery. An older seal at the original name remains a possible writer after a crash.
            var attempted = DispatchPath(jobFolder, request.OperationId);
            if (!ControlEntryExists(attempted))
                File.Move(PreparedPath(jobFolder, request.OperationId), attempted);
        }
        await _artifactStore.WriteRequestAsync(signed, path, cancellationToken);
    }

    private static bool EndpointWorkArtifactExists(string root, EndpointOperationId operationId)
    {
        var requestFileName = EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value);
        // Follow the direction of claim and settlement so a concurrent move cannot hide the operation.
        return ControlEntryExists(Path.Combine(EndpointJobLayout.Incoming(root), requestFileName)) ||
               ControlEntryExists(Path.Combine(EndpointJobLayout.Working(root), requestFileName)) ||
               ControlEntryExists(EndpointJobLayout.CompletedEndpointWorkResultPath(root, operationId.Value)) ||
               ControlEntryExists(EndpointJobLayout.FailedEndpointWorkFailurePath(root, operationId.Value));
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
            EndpointOperationStatus.Running or EndpointOperationStatus.Succeeded =>
                operation.OperationKind is EndpointOperationKind.SourceTransfer
                    or EndpointOperationKind.SourceTransferBatch
                ? EndpointExecutionStatus.SourceProving
                : EndpointExecutionStatus.DestinationVerifying,
            // Only a published result can establish cessation, even for cancelled or rejected work.
            _ => EndpointExecutionStatus.ObservationUnavailable
        };

        var items = progress.Items?
            .Where(item => operation.DestinationItems is null || item.Status != EndpointOperationStatus.Succeeded)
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
                : ReadObservedPath(operation, progress.CurrentPath, progress.CurrentActionId),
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
            EndpointExecutionStatus.ObservationUnavailable,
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
            ReadObservedPath(operation, item.RelativePath, item.ActionId),
            status,
            updatedAt,
            failure,
            item.StagedPayloadPath,
            item.DestinationPath,
            item.ExpectedChecksum,
            item.ActualChecksum,
            item.ChecksumAlgorithm,
            item.FinalSizeBytes,
            item.Message,
            item.FailedPayloadPath) { VerifiedCopyRoots = item.VerifiedCopyRoots };
    }

    private static RelativeFilePath ReadObservedPath(OperationRecord operation, string path, string? actionId) =>
        path == "." && actionId is not null && actionId == operation.ConfiguredRootActionId
            ? RelativeFilePath.ConfiguredRoot
            : RelativeFilePath.Parse(path);

    private static bool IsDestinationVerificationFailure(OperationRecord operation, EndpointWorkResult result) =>
        operation.OperationKind == EndpointOperationKind.DestinationVerifyFinalize &&
        !string.IsNullOrWhiteSpace(result.ExpectedChecksum) &&
        !string.IsNullOrWhiteSpace(result.ActualChecksum) &&
        !string.Equals(result.ExpectedChecksum, result.ActualChecksum, StringComparison.OrdinalIgnoreCase);

    private static bool IsDestinationVerificationFailure(OperationRecord operation, EndpointWorkResultItem item) =>
        operation.OperationKind == EndpointOperationKind.DestinationVerifyFinalizeBatch &&
        (item.FailureKind == EndpointFailureKind.PayloadVerificationFailed ||
         !string.IsNullOrWhiteSpace(item.ExpectedChecksum) &&
         !string.IsNullOrWhiteSpace(item.ActualChecksum) &&
         !string.Equals(item.ExpectedChecksum, item.ActualChecksum, StringComparison.OrdinalIgnoreCase));

    // Stores durable operation fields for later lookup or recovery.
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
        IReadOnlyList<EndpointDestinationVerifyFinalizeItem>? DestinationItems = null,
        string? ConfiguredRootActionId = null);
}
