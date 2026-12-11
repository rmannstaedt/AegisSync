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
            var operationId = RootOperationId(request.OperationId, index);
            var startedAt = _clock.UtcNow;
            progressAggregator.Update(new EndpointPreparationProgress(
                operationId,
                request.EndpointId,
                request.Side,
                EndpointOperationStatus.Queued,
                0,
                0,
                0,
                startedAt,
                startedAt));
            progress?.Report(progressAggregator.Build());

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
                ComputeHash = request.Hash,
                HashRelativePaths = preparationRoot.HashRelativePaths,
                RequestedAt = startedAt
            };

            await PublishAsync(root, work, cancellationToken);
            workItems.Add(new RootPreparationWork(preparationRoot, work, startedAt));
        }

        var completedRoots = await Task.WhenAll(workItems.Select(work =>
            WaitForRootResultAsync(
                root,
                work,
                progressAggregator,
                progress,
                cancellationToken)));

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

    private async Task<RootPreparationResult> WaitForRootResultAsync(
        string endpointJobsRoot,
        RootPreparationWork work,
        RootProgressAggregator progressAggregator,
        IProgress<EndpointPreparationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var rootProgress = new ActionProgress<EndpointPreparationProgress>(value =>
        {
            progressAggregator.Update(value);
            progress?.Report(progressAggregator.Build());
        });
        var result = await WaitForResultAsync(
            endpointJobsRoot,
            work.Request,
            work.StartedAt,
            rootProgress,
            cancellationToken);

        if (result.Status == EndpointOperationStatus.Succeeded &&
            result.FileCount is not null &&
            result.TotalBytes is not null)
        {
            progressAggregator.Update(new EndpointPreparationProgress(
                work.Request.OperationId,
                work.Request.EndpointId,
                work.Request.Side!.Value,
                EndpointOperationStatus.Succeeded,
                result.FileCount.Value,
                result.FileCount.Value,
                result.TotalBytes.Value,
                work.StartedAt,
                result.CompletedAt,
                BytesDiscovered: result.TotalBytes.Value));
            progress?.Report(progressAggregator.Build());
        }

        return new RootPreparationResult(work.Root, result);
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
        var activityPath = Path.Combine(
            EndpointJobLayout.Working(endpointJobsRoot),
            EndpointJobLayout.EndpointWorkActivityFileName(operationId.Value));
        var workingPath = Path.Combine(
            EndpointJobLayout.Working(endpointJobsRoot),
            EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value));
        var incomingPath = Path.Combine(
            EndpointJobLayout.Incoming(endpointJobsRoot),
            EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value));
        var pickupDeadline = DateTimeOffset.UtcNow + _pickupTimeout;
        long lastProgressSequence = -1;
        long lastActivitySequence = 0;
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

            var activity = await ReadNewActivityAsync(activityPath, lastActivitySequence, cancellationToken);
            if (activity.Count > 0)
            {
                lastActivitySequence = activity.Max(row => row.SequenceNumber);
                progress?.Report(lastProgress with
                {
                    Activities = activity,
                    UpdatedAt = activity.Max(row => row.Timestamp)
                });
            }

            if (File.Exists(completedPath))
            {
                var result = await _artifactStore.ReadResultAsync(completedPath, cancellationToken);
                return MatchesRequest(request, result, out var message)
                    ? result
                    : InvalidResult(request, message);
            }
            if (File.Exists(failedPath))
            {
                var result = await _artifactStore.ReadResultAsync(failedPath, cancellationToken);
                return MatchesRequest(request, result, out var message)
                    ? result
                    : InvalidResult(request, message);
            }

            if (File.Exists(progressPath))
            {
                var current = await _artifactStore.ReadProgressAsync(progressPath, cancellationToken);
                if (!MatchesRequest(request, current, out var message))
                    return InvalidResult(request, message);

                if (current.SequenceNumber != lastProgressSequence)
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
                        CurrentPath: current.CurrentPath);
                    progress?.Report(lastProgress);
                }
            }
            else if (File.Exists(workingPath))
            {
                lastProgress = new EndpointPreparationProgress(
                    operationId,
                    request.EndpointId,
                    request.Side!.Value,
                    EndpointOperationStatus.Running,
                    0,
                    0,
                    0,
                    startedAt,
                    _clock.UtcNow);
                progress?.Report(lastProgress);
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

    private async Task<IReadOnlyList<EndpointWorkActivity>> ReadNewActivityAsync(
        string activityPath,
        long lastActivitySequence,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _artifactStore.ReadActivityAsync(activityPath, lastActivitySequence, cancellationToken);
        }
        catch (FileNotFoundException)
        {
            return [];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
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

    private sealed class ActionProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    private sealed record RootPreparationWork(
        EndpointPreparationRoot Root,
        EndpointWorkRequest Request,
        DateTimeOffset StartedAt);

    private sealed record RootPreparationResult(
        EndpointPreparationRoot Root,
        EndpointWorkResult Result);

    private sealed class RootProgressAggregator(
        EndpointOperationId operationId,
        EndpointIdentity endpointId,
        EndpointSide side,
        int rootCount)
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, EndpointPreparationProgress> _roots = new(StringComparer.Ordinal);
        private readonly List<EndpointWorkActivity> _pendingActivities = [];

        public void Update(EndpointPreparationProgress progress)
        {
            lock (_gate)
            {
                _roots[progress.OperationId.Value] = progress;
                if (progress.Activities is { Count: > 0 })
                    _pendingActivities.AddRange(progress.Activities);
            }
        }

        public EndpointPreparationProgress Build()
        {
            lock (_gate)
            {
                var roots = _roots.Values.ToArray();
                var status = roots.Length == rootCount &&
                             roots.All(root => root.Status == EndpointOperationStatus.Succeeded)
                    ? EndpointOperationStatus.Succeeded
                    : roots.Any(root => root.Status == EndpointOperationStatus.Failed)
                        ? EndpointOperationStatus.Failed
                        : roots.Any(root => root.Status == EndpointOperationStatus.Running)
                            ? EndpointOperationStatus.Running
                            : EndpointOperationStatus.Queued;
                var startedAt = roots.Length == 0
                    ? DateTimeOffset.UtcNow
                    : roots.Min(root => root.StartedAt);
                var updatedAt = roots.Length == 0
                    ? startedAt
                    : roots.Max(root => root.UpdatedAt);
                var bytesDiscovered = roots.Any(root => root.BytesDiscovered is not null)
                    ? roots.Sum(root => root.BytesDiscovered ?? 0)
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
                    Activities: activities);
            }
        }
    }
}
