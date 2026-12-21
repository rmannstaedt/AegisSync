namespace AegisSync.Infrastructure;

// Dispatches per-root preparation work and aggregates its endpoint progress.
public sealed class FileEndpointRunPreparationWorker : IEndpointRunPreparationWorker
{
    private readonly EndpointJobRootMap _endpointJobRoots;
    private readonly JsonEndpointWorkArtifactStore _artifactStore;
    private readonly IEndpointWorkTrustService _trustService;
    private readonly IClock _clock;
    private readonly OrchestratorIdentity _orchestratorId;
    private readonly TimeSpan? _pickupTimeout;
    private readonly IRunTimingProvider? _timing;
    private readonly TimeSpan _pollInterval;
    private readonly PreparationControlLedger? _preparationControl;
    private readonly EndpointPathNamespaces _endpointPaths;
    private readonly EndpointSpoolAvailability? _availability;

    public FileEndpointRunPreparationWorker(
        EndpointJobRootMap endpointJobRoots,
        JsonEndpointWorkArtifactStore artifactStore,
        IEndpointWorkTrustService trustService,
        IClock clock,
        OrchestratorIdentity orchestratorId,
        TimeSpan? pickupTimeout = null,
        TimeSpan? pollInterval = null,
        PreparationControlLedger? preparationControl = null,
        EndpointPathNamespaces? endpointPaths = null,
        EndpointSpoolAvailability? availability = null,
        IRunTimingProvider? timing = null)
    {
        _endpointJobRoots = endpointJobRoots ?? throw new ArgumentNullException(nameof(endpointJobRoots));
        _artifactStore = artifactStore ?? throw new ArgumentNullException(nameof(artifactStore));
        _trustService = trustService ?? throw new ArgumentNullException(nameof(trustService));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _orchestratorId = orchestratorId ?? throw new ArgumentNullException(nameof(orchestratorId));
        _pickupTimeout = pickupTimeout;
        _timing = timing;
        _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(250);
        _preparationControl = preparationControl;
        _availability = availability;
        _endpointPaths = endpointPaths ?? EndpointPathNamespaces.Shared;
    }

    public async Task<EndpointPreparationResult> PrepareAsync(
        EndpointRunPreparationRequest request,
        IProgress<EndpointPreparationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        request = request.Validate();
        var waits = request.Publication?.Waits ?? _timing?.GetRunTiming().Waits ?? WaitLimits.Defaults;

        var root = _endpointJobRoots.GetRequired(request.EndpointId);
        _availability?.RequireAccess(root);
        var workItems = new List<RootPreparationWork>(request.Roots.Count);
        var progressAggregator = new RootProgressAggregator(
            request.OperationId,
            request.EndpointId,
            request.Side,
            request.Roots.Count);
        for (var index = 0; index < request.Roots.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var preparationRoot = request.Roots[index];
            var operationId = PreparationRootOperation.For(request.OperationId, index);
            var startedAt = _clock.UtcNow;
            progressAggregator.Report(new EndpointPreparationProgress(
                operationId,
                request.EndpointId,
                request.Side,
                EndpointOperationStatus.Queued,
                0,
                0,
                0,
                startedAt,
                startedAt), progress);

            var work = new EndpointWorkRequest
            {
                SchemaVersion = preparationRoot.TrackSyncRoot
                    ? EndpointWorkRequest.TwoWaySchemaVersion : EndpointWorkRequest.CurrentSchemaVersion,
                OperationId = operationId,
                OrchestratorId = _orchestratorId,
                EndpointId = request.EndpointId,
                OperationKind = EndpointOperationKind.EnumerateAndHash,
                RunId = request.ExecutionRunId ?? request.WizardTaskId,
                Side = request.Side,
                FolderPairId = preparationRoot.FolderPairId,
                RootPath = _endpointPaths.Resolve(request.EndpointId, preparationRoot.RootPath),
                AllowMissingAsEmpty = preparationRoot.AllowMissingAsEmpty,
                ComputeHash = request.Hash,
                HashRelativePaths = preparationRoot.HashRelativePaths,
                IncludeDirectories = preparationRoot.IncludeDirectories,
                TrackSyncRoot = preparationRoot.TrackSyncRoot,
                ObserveRootOnly = preparationRoot.ObserveRootOnly,
                HashSelectedPathsOnly = preparationRoot.HashSelectedPathsOnly,
                RequestedAt = startedAt,
                Waits = waits,
                RecoveryHours = request.Publication?.RecoveryHours ?? AutomaticRecovery.DefaultHours
            };

            if (request.WizardTaskId is { } taskId)
                _preparationControl?.Register(taskId, work.EndpointId, work.OperationId, cancellationToken);
            await PublishAsync(root, work, request.Publication, cancellationToken);
            workItems.Add(new RootPreparationWork(preparationRoot, work, startedAt));
        }

        var completedRoots = await Task.WhenAll(workItems.Select(work =>
            WaitForRootResultAsync(
                root,
                work,
                progressAggregator,
                request.ExecutionRunId is not null,
                progress,
                cancellationToken)));

        _availability?.RequireAccess(root);
        var manifests = new List<EndpointManifestResult>(completedRoots.Length);
        foreach (var completedRoot in completedRoots)
        {
            var preparationRoot = completedRoot.Root;
            var result = completedRoot.Result;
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

            var manifestPath = EndpointJobLayout.CompletedEndpointWorkManifestPath(root, result.OperationId.Value);
            if (!string.Equals(Path.GetFileName(result.ManifestPath), Path.GetFileName(manifestPath),
                    StringComparison.OrdinalIgnoreCase) ||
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
                _endpointPaths.Resolve(request.EndpointId, preparationRoot.RootPath),
                manifestPath,
                result.FileCount.Value,
                result.ErrorCount.Value,
                result.TotalBytes.Value,
                result.CompletedAt,
                preparationRoot.RootPath));
        }

        return new EndpointPreparationResult(
            request.OperationId,
            request.EndpointId,
            request.Side,
            EndpointOperationStatus.Succeeded,
            manifests);
    }

    private async Task<RootPreparationResult> WaitForRootResultAsync(
        string endpointJobsRoot,
        RootPreparationWork work,
        RootProgressAggregator progressAggregator,
        bool execution,
        IProgress<EndpointPreparationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var rootProgress = progress is null ? null : new ActionProgress<EndpointPreparationProgress>(value =>
            progressAggregator.Report(value, progress));
        var result = await WaitForResultAsync(
            endpointJobsRoot,
            work.Request,
            work.StartedAt,
            execution,
            rootProgress,
            cancellationToken);

        // A terminal result can arrive before the last progress sample. Retire this
        // root's wait even when no manifest was produced, retaining its last counters.
        var hasCounts = result.Status == EndpointOperationStatus.Succeeded &&
            result.FileCount is not null && result.TotalBytes is not null;
        if (EndpointOperationStatusRules.IsTerminal(result.Status))
        {
            progressAggregator.Report(new EndpointPreparationProgress(
                work.Request.OperationId,
                work.Request.EndpointId,
                work.Request.Side!.Value,
                result.Status,
                result.FileCount ?? 0,
                result.FileCount ?? 0,
                result.TotalBytes ?? 0,
                work.StartedAt,
                result.CompletedAt,
                BytesDiscovered: result.TotalBytes), progress,
                preserveCounters: !hasCounts || work.Request.ComputeHash || work.Request.HashRelativePaths is { Count: > 0 });
        }

        return new RootPreparationResult(work.Root, result);
    }

    private async Task PublishAsync(
        string endpointJobsRoot,
        EndpointWorkRequest request,
        EndpointPublicationGuard? publication,
        CancellationToken cancellationToken)
    {
        _availability?.RequireAccess(endpointJobsRoot);
        var incoming = EndpointJobLayout.Incoming(endpointJobsRoot);
        Directory.CreateDirectory(incoming);
        var path = Path.Combine(
            incoming,
            EndpointJobLayout.EndpointWorkRequestFileName(request.OperationId.Value));

        if (EndpointWorkArtifactExists(endpointJobsRoot, request.OperationId))
            return;

        publication?.RequireOpen();
        await _artifactStore.WriteRequestAsync(
            _trustService.Sign(request.Validate()),
            path,
            cancellationToken);
    }

    // Read the original signed time when the observation is resumed by a different
    // worker. A poll cannot grant a new pickup window to an already published request.
    private async Task<bool> PickupExpiredAsync(EndpointWorkRequest request, string incoming,
        string root, bool execution, CancellationToken ct)
    {
        if (execution)
        {
            // The Orchestrator signs for both endpoints. Endpoint-side Validate
            // deliberately accepts only the identity local to that endpoint.
            var sent = await _artifactStore.ReadRequestAsync(incoming, ct);
            if (sent.OperationId != request.OperationId || sent.EndpointId != request.EndpointId ||
                sent.RunId != request.RunId || sent.OrchestratorId != request.OrchestratorId ||
                sent.Authorization is null || _trustService.Sign(sent.Validate()).Authorization != sent.Authorization)
                throw new InvalidDataException("Mismatched preparation request in the endpoint queue.");
            var limit = _pickupTimeout ?? TimeSpan.FromMinutes(sent.Waits.PreparationPickupMinutes);
            if (_clock.UtcNow - sent.RequestedAt < limit)
                return false;
        }
        if (request.RunId is null)
            return true;

        // A live sibling is evidence of a busy queue. A stale claim or an unrelated
        // launch cannot establish that the endpoint is still consuming this work.
        var journal = await _artifactStore.ReadRunAsync(EndpointJobLayout.ActiveRun(root), ct);
        var launch = request.OrchestratorId.Value + "/" + GroupedRunId.Launch(request.RunId);
        return journal is not { Version: 1, Claims: not null } || journal.EndpointId != request.EndpointId.Value ||
            !journal.Claims.Any(claim => claim.Launch == launch && !string.IsNullOrEmpty(claim.Signature) &&
                claim.LastActive <= _clock.UtcNow && _clock.UtcNow - claim.LastActive < TimeSpan.FromMinutes(2));
    }

    private async Task<EndpointWorkResult> WaitForResultAsync(
        string endpointJobsRoot,
        EndpointWorkRequest request,
        DateTimeOffset startedAt,
        bool execution,
        IProgress<EndpointPreparationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var operationId = request.OperationId;
        var completedPath = EndpointJobLayout.CompletedEndpointWorkResultPath(endpointJobsRoot, operationId.Value);
        var failedPath = EndpointJobLayout.FailedEndpointWorkFailurePath(endpointJobsRoot, operationId.Value);
        var progressPath = Path.Combine(
            EndpointJobLayout.Working(endpointJobsRoot),
            EndpointJobLayout.EndpointWorkProgressFileName(operationId.Value));
        var activityPath = Path.Combine(
            EndpointJobLayout.Working(endpointJobsRoot),
            EndpointJobLayout.EndpointWorkActivityFileName(operationId.Value));
        var workingPath = Path.Combine(
            EndpointJobLayout.Working(endpointJobsRoot),
            EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value));
        var incomingPath = Path.Combine(
            EndpointJobLayout.Incoming(endpointJobsRoot),
            EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value));
        var pickupTimeout = _pickupTimeout ?? TimeSpan.FromMinutes(request.Waits.PreparationPickupMinutes);
        var pickupDeadline = DateTimeOffset.UtcNow + pickupTimeout;
        var wasPickedUp = false;
        long lastProgressSequence = -1;
        long activityPosition = 0;
        var lastProgress = new EndpointPreparationProgress(
            operationId,
            request.EndpointId,
            request.Side!.Value,
            EndpointOperationStatus.Queued,
            0,
            0,
            0,
            startedAt,
            startedAt);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            _availability?.RequireAccess(endpointJobsRoot);
            try
            {
                var terminal = await ReadTerminalAsync();
                await PublishActivityPageAsync();
                if (terminal is not null)
                    return terminal;

                var current = await EndpointArtifactReader.ReadIfPresentAsync(
                    progressPath, _artifactStore.ReadProgressAsync, cancellationToken);
                if (current is not null)
                {
                    if (!MatchesRequest(request, current, out var message))
                        return InvalidResult(request, message);

                    wasPickedUp = true;
                    if (current.SequenceNumber > lastProgressSequence)
                    {
                        lastProgressSequence = current.SequenceNumber;
                        lastProgress = new EndpointPreparationProgress(
                            operationId,
                            request.EndpointId,
                            request.Side!.Value,
                            current.Status,
                            current.FilesDiscovered,
                            current.FilesProcessed,
                            current.BytesProcessed,
                            startedAt,
                            current.UpdatedAt,
                            BytesDiscovered: current.TotalBytesExpected,
                            CurrentPath: current.CurrentPath, FileWait: current.FileWait);
                        progress?.Report(lastProgress);
                    }
                }
                else if (File.Exists(workingPath))
                {
                    if (!wasPickedUp)
                    {
                        lastProgress = lastProgress with { Status = EndpointOperationStatus.Running, UpdatedAt = _clock.UtcNow };
                        progress?.Report(lastProgress);
                    }
                    wasPickedUp = true;
                }
                else if (!File.Exists(incomingPath))
                {
                    // The marker can move between probes, and a disconnected share can hide every path.
                    if (await ReadTerminalAsync() is { } published)
                    {
                        await PublishActivityPageAsync();
                        return published;
                    }
                }
                else if (!wasPickedUp && (execution || DateTimeOffset.UtcNow >= pickupDeadline) &&
                         await PickupExpiredAsync(request, incomingPath, endpointJobsRoot, execution, cancellationToken) &&
                         File.Exists(incomingPath) && !File.Exists(workingPath))
                {
                    if (!execution && request.RunId is { } taskId)
                        _preparationControl?.RequestTargetCancellation(taskId, request.EndpointId, operationId);

                    return new EndpointWorkResult
                    {
                        OperationId = operationId,
                        EndpointId = request.EndpointId,
                        Status = EndpointOperationStatus.Failed,
                        CompletedAt = _clock.UtcNow,
                        FailureKind = EndpointFailureKind.EndpointUnavailable,
                        Message = $"Endpoint '{request.EndpointId.Value}' did not pick up preparation work within {pickupTimeout}."
                    };
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Access failures leave the outcome unknown. The endpoint can still finish.
                cancellationToken.ThrowIfCancellationRequested();
            }

            // A managed run owns a durable operation ID. Yield the scheduler slot instead of
            // keeping an observation worker blocked until a disconnected endpoint returns.
            if (execution)
                throw new EndpointWorkStillRunningException($"Waiting for endpoint observation {operationId.Value}.");
            await Task.Delay(_pollInterval, cancellationToken);
        }

        async Task PublishActivityPageAsync()
        {
            if (progress is null)
                return;

            var (activity, nextPosition) = await ReadNewActivityAsync(
                activityPath, activityPosition, request, cancellationToken);
            activityPosition = nextPosition;
            if (activity.Count > 0)
            {
                try
                {
                    progress.Report(lastProgress with
                    {
                        Activities = activity,
                        UpdatedAt = activity.Max(row => row.Timestamp)
                    });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A failed activity snapshot must not delay an already available result.
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
        }

        async Task<EndpointWorkResult?> ReadTerminalAsync()
        {
            if (execution)
            {
                try
                {
                    return await EndpointCessationEvidence.ReadAsync(_artifactStore, endpointJobsRoot,
                        operationId, request.EndpointId, cancellationToken);
                }
                catch (InvalidDataException ex)
                {
                    throw new EndpointWorkStillRunningException($"Cannot confirm root observation {operationId.Value}. {ex.Message}", ex);
                }
            }
            var result = await EndpointArtifactReader.ReadIfPresentAsync(
                completedPath, _artifactStore.ReadResultAsync, cancellationToken)
                ?? await EndpointArtifactReader.ReadIfPresentAsync(
                    failedPath, _artifactStore.ReadResultAsync, cancellationToken);
            return result is null || MatchesRequest(request, result, out var message)
                ? result
                : InvalidResult(request, message);
        }
    }

    private async Task<(IReadOnlyList<EndpointWorkActivity> Rows, long NextPosition)> ReadNewActivityAsync(
        string activityPath,
        long position,
        EndpointWorkRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var page = await _artifactStore.ReadActivityPageAsync(activityPath, position, 128, cancellationToken);
            var matching = page.Rows.Where(row =>
                string.Equals(row.OperationId.Value, request.OperationId.Value, StringComparison.Ordinal) &&
                string.Equals(row.EndpointId.Value, request.EndpointId.Value, StringComparison.OrdinalIgnoreCase)).ToArray();
            return (matching, page.NextPosition);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ([], position);
        }
    }

    private EndpointWorkResult InvalidResult(EndpointWorkRequest request, string message) =>
        new()
        {
            OperationId = request.OperationId,
            EndpointId = request.EndpointId,
            Status = EndpointOperationStatus.Failed,
            CompletedAt = _clock.UtcNow,
            FailureKind = EndpointFailureKind.InvalidOrUntrustedResponse,
            Message = message
        };

    private static bool MatchesRequest(
        EndpointWorkRequest request,
        EndpointWorkProgress progress,
        out string message)
    {
        if (!string.Equals(progress.OperationId.Value, request.OperationId.Value, StringComparison.Ordinal))
        {
            message =
                $"Endpoint progress operation id '{progress.OperationId.Value}' does not match expected operation '{request.OperationId.Value}'.";
            return false;
        }

        if (!string.Equals(progress.EndpointId.Value, request.EndpointId.Value, StringComparison.OrdinalIgnoreCase))
        {
            message =
                $"Endpoint progress endpoint id '{progress.EndpointId.Value}' does not match expected endpoint '{request.EndpointId.Value}'.";
            return false;
        }

        message = "";
        return true;
    }

    private static bool MatchesRequest(
        EndpointWorkRequest request,
        EndpointWorkResult result,
        out string message)
    {
        if (!string.Equals(result.OperationId.Value, request.OperationId.Value, StringComparison.Ordinal))
        {
            message =
                $"Endpoint result operation id '{result.OperationId.Value}' does not match expected operation '{request.OperationId.Value}'.";
            return false;
        }

        if (!string.Equals(result.EndpointId.Value, request.EndpointId.Value, StringComparison.OrdinalIgnoreCase))
        {
            message =
                $"Endpoint result endpoint id '{result.EndpointId.Value}' does not match expected endpoint '{request.EndpointId.Value}'.";
            return false;
        }

        message = "";
        return true;
    }

    private static bool EndpointWorkArtifactExists(string root, EndpointOperationId operationId)
    {
        var requestFileName = EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value);
        return File.Exists(EndpointJobLayout.CompletedEndpointWorkResultPath(root, operationId.Value)) ||
               File.Exists(EndpointJobLayout.FailedEndpointWorkFailurePath(root, operationId.Value)) ||
               File.Exists(Path.Combine(EndpointJobLayout.Working(root), requestFileName)) ||
               File.Exists(Path.Combine(EndpointJobLayout.Incoming(root), requestFileName));
    }

    // Invokes the workflow's progress callback inline so observations stay ordered with the work.
    private sealed class ActionProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    // Keeps root preparation work information together while file endpoint run preparation worker processes it.
    private sealed record RootPreparationWork(
        EndpointPreparationRoot Root,
        EndpointWorkRequest Request,
        DateTimeOffset StartedAt);

    // Records the result of root preparation for downstream decisions.
    private sealed record RootPreparationResult(
        EndpointPreparationRoot Root,
        EndpointWorkResult Result);

    // Keeps root progress aggregator information together while file endpoint run preparation worker processes it.
    private sealed class RootProgressAggregator(
        EndpointOperationId operationId,
        EndpointIdentity endpointId,
        EndpointSide side,
        int rootCount)
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, EndpointPreparationProgress> _roots = new(StringComparer.Ordinal);
        private readonly List<EndpointWorkActivity> _pendingActivities = [];

        public void Report(EndpointPreparationProgress progress, IProgress<EndpointPreparationProgress>? observer,
            bool preserveCounters = false)
        {
            lock (_gate)
            {
                if (_roots.TryGetValue(progress.OperationId.Value, out var previous))
                {
                    if (previous.Status == EndpointOperationStatus.Succeeded)
                        return;
                    if (preserveCounters)
                        progress = previous with { Status = progress.Status, UpdatedAt = progress.UpdatedAt, CurrentPath = null, Activities = null, FileWait = null };
                }
                _roots[progress.OperationId.Value] = progress;
                if (progress.Activities is { Count: > 0 })
                    _pendingActivities.AddRange(progress.Activities);
                observer?.Report(Build());
            }
        }

        private EndpointPreparationProgress Build()
        {
            var roots = _roots.Values.ToArray();
            var settled = roots.Length == rootCount && roots.All(root => EndpointOperationStatusRules.IsTerminal(root.Status));
            var status = settled
                ? roots.FirstOrDefault(root => root.Status != EndpointOperationStatus.Succeeded)?.Status ?? EndpointOperationStatus.Succeeded
                : roots.Any(root => root.Status != EndpointOperationStatus.Queued)
                    ? EndpointOperationStatus.Running
                    : EndpointOperationStatus.Queued;
            var startedAt = roots.Length == 0
                ? DateTimeOffset.UtcNow
                : roots.Min(root => root.StartedAt);
            var updatedAt = roots.Length == 0
                ? startedAt
                : roots.Max(root => root.UpdatedAt);
            var bytesDiscovered = roots.Length == rootCount && roots.All(root => root.BytesDiscovered is not null)
                ? roots.Sum(root => root.BytesDiscovered!.Value)
                : (long?)null;
            var currentPath = roots
                .Where(root => !string.IsNullOrWhiteSpace(root.CurrentPath))
                .OrderByDescending(root => root.UpdatedAt)
                .Select(root => root.CurrentPath)
                .FirstOrDefault();
            var activities = _pendingActivities
                .OrderBy(activity => activity.Timestamp)
                .ThenBy(activity => activity.SequenceNumber)
                .ToArray();
            _pendingActivities.Clear();

            return new EndpointPreparationProgress(
                operationId,
                endpointId,
                side,
                status,
                roots.Sum(root => root.FilesDiscovered),
                roots.Sum(root => root.FilesHashed),
                roots.Sum(root => root.BytesHashed),
                startedAt,
                updatedAt,
                BytesDiscovered: bytesDiscovered,
                CurrentPath: currentPath,
                Activities: activities,
                FileWait: EndpointFileWaits.Combine(roots.Select(root => root.FileWait)));
        }
    }
}
