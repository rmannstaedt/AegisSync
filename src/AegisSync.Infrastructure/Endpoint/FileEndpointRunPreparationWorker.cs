namespace AegisSync.Infrastructure;

public sealed class FileEndpointRunPreparationWorker : IEndpointRunPreparationWorker
{
    private readonly EndpointJobRootMap _endpointJobRoots;
    private readonly JsonEndpointWorkArtifactStore _artifactStore;
    private readonly IEndpointWorkTrustService _trustService;
    private readonly IClock _clock;
    private readonly OrchestratorIdentity _orchestratorId;
    private readonly TimeSpan _pickupTimeout;
    private readonly TimeSpan _pollInterval;

    public FileEndpointRunPreparationWorker(
        EndpointJobRootMap endpointJobRoots,
        JsonEndpointWorkArtifactStore artifactStore,
        IEndpointWorkTrustService trustService,
        IClock clock,
        OrchestratorIdentity orchestratorId,
        TimeSpan? pickupTimeout = null,
        TimeSpan? pollInterval = null)
    {
        _endpointJobRoots = endpointJobRoots ?? throw new ArgumentNullException(nameof(endpointJobRoots));
        _artifactStore = artifactStore ?? throw new ArgumentNullException(nameof(artifactStore));
        _trustService = trustService ?? throw new ArgumentNullException(nameof(trustService));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _orchestratorId = orchestratorId ?? throw new ArgumentNullException(nameof(orchestratorId));
        _pickupTimeout = pickupTimeout ?? TimeSpan.FromMinutes(5);
        _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(250);
    }

    public async Task<EndpointPreparationResult> PrepareAsync(
        EndpointRunPreparationRequest request,
        IProgress<EndpointPreparationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        request = request.Validate();

        var root = _endpointJobRoots.GetRequired(request.EndpointId);
        var manifests = new List<EndpointManifestResult>(request.Roots.Count);
        for (var index = 0; index < request.Roots.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var preparationRoot = request.Roots[index];
            var operationId = RootOperationId(request.OperationId, index);
            var startedAt = _clock.UtcNow;
            progress?.Report(new EndpointPreparationProgress(
                operationId,
                request.EndpointId,
                request.Side,
                EndpointOperationStatus.Queued,
                0,
                0,
                0,
                startedAt,
                startedAt));

            var work = new EndpointWorkRequest
            {
                OperationId = operationId,
                OrchestratorId = _orchestratorId,
                EndpointId = request.EndpointId,
                OperationKind = EndpointOperationKind.EnumerateAndHash,
                Side = request.Side,
                FolderPairId = preparationRoot.FolderPairId,
                RootPath = preparationRoot.RootPath,
                AllowMissingAsEmpty = preparationRoot.AllowMissingAsEmpty,
                RequestedAt = startedAt
            };

            await PublishAsync(root, work, cancellationToken);
            var result = await WaitForResultAsync(
                root,
                work,
                startedAt,
                progress,
                cancellationToken);

            if (result.Status != EndpointOperationStatus.Succeeded)
            {
                var failure = new EndpointFailureClassification(
                    result.FailureKind ?? EndpointFailureKind.EndpointReturnedError,
                    result.Message ?? $"Endpoint '{request.EndpointId.Value}' preparation failed.");
                return new EndpointPreparationResult(
                    request.OperationId,
                    request.EndpointId,
                    request.Side,
                    result.Status,
                    manifests,
                    failure);
            }

            if (string.IsNullOrWhiteSpace(result.ManifestPath) ||
                result.FileCount is null ||
                result.ErrorCount is null ||
                result.TotalBytes is null)
            {
                return new EndpointPreparationResult(
                    request.OperationId,
                    request.EndpointId,
                    request.Side,
                    EndpointOperationStatus.Failed,
                    manifests,
                    new EndpointFailureClassification(
                        EndpointFailureKind.InvalidOrUntrustedResponse,
                        $"Endpoint '{request.EndpointId.Value}' completed preparation without manifest evidence."));
            }

            manifests.Add(new EndpointManifestResult(
                result.OperationId,
                request.EndpointId,
                request.Side,
                preparationRoot.FolderPairId,
                preparationRoot.RootPath,
                result.ManifestPath,
                result.FileCount.Value,
                result.ErrorCount.Value,
                result.TotalBytes.Value,
                result.CompletedAt));
        }

        return new EndpointPreparationResult(
            request.OperationId,
            request.EndpointId,
            request.Side,
            EndpointOperationStatus.Succeeded,
            manifests);
    }

    private async Task PublishAsync(
        string endpointJobsRoot,
        EndpointWorkRequest request,
        CancellationToken cancellationToken)
    {
        var incoming = EndpointJobLayout.Incoming(endpointJobsRoot);
        Directory.CreateDirectory(incoming);
        var path = Path.Combine(
            incoming,
            EndpointJobLayout.EndpointWorkRequestFileName(request.OperationId.Value));

        if (EndpointWorkArtifactExists(endpointJobsRoot, request.OperationId))
            return;

        await _artifactStore.WriteRequestAsync(
            _trustService.Sign(request.Validate()),
            path,
            cancellationToken);
    }

    private async Task<EndpointWorkResult> WaitForResultAsync(
        string endpointJobsRoot,
        EndpointWorkRequest request,
        DateTimeOffset startedAt,
        IProgress<EndpointPreparationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var operationId = request.OperationId;
        var completedPath = EndpointJobLayout.CompletedEndpointWorkResultPath(endpointJobsRoot, operationId.Value);
        var failedPath = EndpointJobLayout.FailedEndpointWorkFailurePath(endpointJobsRoot, operationId.Value);
        var progressPath = Path.Combine(
            EndpointJobLayout.Working(endpointJobsRoot),
            EndpointJobLayout.EndpointWorkProgressFileName(operationId.Value));
        var workingPath = Path.Combine(
            EndpointJobLayout.Working(endpointJobsRoot),
            EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value));
        var incomingPath = Path.Combine(
            EndpointJobLayout.Incoming(endpointJobsRoot),
            EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value));
        var pickupDeadline = DateTimeOffset.UtcNow + _pickupTimeout;
        long lastProgressSequence = -1;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (File.Exists(completedPath))
                return await _artifactStore.ReadResultAsync(completedPath, cancellationToken);
            if (File.Exists(failedPath))
                return await _artifactStore.ReadResultAsync(failedPath, cancellationToken);

            if (File.Exists(progressPath))
            {
                var current = await _artifactStore.ReadProgressAsync(progressPath, cancellationToken);
                if (current.SequenceNumber != lastProgressSequence)
                {
                    lastProgressSequence = current.SequenceNumber;
                    progress?.Report(new EndpointPreparationProgress(
                        operationId,
                        request.EndpointId,
                        request.Side!.Value,
                        current.Status,
                        current.FilesDiscovered,
                        current.FilesProcessed,
                        current.BytesProcessed,
                        startedAt,
                        current.UpdatedAt));
                }
            }
            else if (File.Exists(workingPath))
            {
                progress?.Report(new EndpointPreparationProgress(
                    operationId,
                    request.EndpointId,
                    request.Side!.Value,
                    EndpointOperationStatus.Running,
                    0,
                    0,
                    0,
                    startedAt,
                    _clock.UtcNow));
            }
            else if (!File.Exists(incomingPath))
            {
                return new EndpointWorkResult
                {
                    OperationId = operationId,
                    EndpointId = request.EndpointId,
                    Status = EndpointOperationStatus.Failed,
                    CompletedAt = _clock.UtcNow,
                    FailureKind = EndpointFailureKind.InvalidOrUntrustedResponse,
                    Message = "Endpoint work request disappeared without a terminal result."
                };
            }
            else if (DateTimeOffset.UtcNow >= pickupDeadline)
            {
                return new EndpointWorkResult
                {
                    OperationId = operationId,
                    EndpointId = request.EndpointId,
                    Status = EndpointOperationStatus.Failed,
                    CompletedAt = _clock.UtcNow,
                    FailureKind = EndpointFailureKind.EndpointUnavailable,
                    Message = $"Endpoint '{request.EndpointId.Value}' did not pick up preparation work within {_pickupTimeout}."
                };
            }

            await Task.Delay(_pollInterval, cancellationToken);
        }
    }

    private static EndpointOperationId RootOperationId(EndpointOperationId baseOperationId, int index) =>
        EndpointOperationId.Parse($"{baseOperationId.Value}-{index + 1:D4}");

    private static bool EndpointWorkArtifactExists(string root, EndpointOperationId operationId)
    {
        var requestFileName = EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value);
        return File.Exists(EndpointJobLayout.CompletedEndpointWorkResultPath(root, operationId.Value)) ||
               File.Exists(EndpointJobLayout.FailedEndpointWorkFailurePath(root, operationId.Value)) ||
               File.Exists(Path.Combine(EndpointJobLayout.Working(root), requestFileName)) ||
               File.Exists(Path.Combine(EndpointJobLayout.Incoming(root), requestFileName));
    }
}
