namespace AegisSync.Application;

// Runs endpoint-local metadata and content preparation after the spool coordinator authorizes the claim.
internal sealed class EndpointPreparationWork(
    IFileSystem fs, ScanService scanService, IEndpointWorkArtifactStore artifacts, IClock clock, TimeProvider time)
{
    internal static EndpointVolumeWorkLaneKind LaneFor(EndpointWorkRequest request) =>
        request.OperationKind == EndpointOperationKind.EnumerateAndHash &&
        (request.ComputeHash || request.HashRelativePaths is { Count: > 0 })
            ? EndpointVolumeWorkLaneKind.ContentHash
            : EndpointVolumeWorkLaneKind.MetadataEnumeration;

    public async Task<PreparationResult?> ExecuteAsync(string jobsRoot, EndpointWorkRequest request, CancellationToken ct,
        Func<TimeSpan, Task> yieldLane, Action requireRecoveryWindow)
    {
        var mirror = request.TrackSyncRoot
            ? fs as IMirrorFileSystem ?? throw new NotSupportedException("Verified root tracking is unavailable.")
            : null;
        var observedRoot = mirror?.ObserveSyncRoot(request.RootPath!);
        using var rootLease = observedRoot?.Present == true ? mirror!.PinMirrorDirectory(request.RootPath!) : null;
        var rootExists = observedRoot?.Present ?? fs.DirectoryExists(request.RootPath!);
        if (!rootExists && !request.AllowMissingAsEmpty)
            return null;

        if (request.OperationKind == EndpointOperationKind.FileStats)
        {
            var estimate = rootExists
                ? await scanService.EstimateWorkAsync(request.RootPath!, ct)
                : new ScanSummary(0, 0, 0);
            return new PreparationResult(estimate, null,
                rootExists ? "File stats complete." : "Root path was missing and treated as empty.");
        }

        var manifestPath = EndpointJobLayout.CompletedEndpointWorkManifestPath(jobsRoot, request.OperationId.Value);
        var scan = new ScanRequest(
            RootPath: request.RootPath!, OutputPath: manifestPath, FolderPairId: request.FolderPairId!,
            RunId: request.OperationId.Value, ComputeHash: request.ComputeHash, HashRelativePaths: request.HashRelativePaths,
            IncludeDirectories: request.IncludeDirectories,
            ObservedRoot: observedRoot, RootObservationOnly: request.ObserveRootOnly)
        {
            Waits = request.Waits,
            YieldLane = yieldLane,
            BeforeLockRetry = requireRecoveryWindow,
            LockJournal = artifacts.OpenScanLocks(
                Path.Combine(EndpointJobLayout.Working(jobsRoot), request.OperationId.Value + ".scan-locks.json"),
                request.Authorization?.Signature)
        };
        ScanSummary summary;
        if (!rootExists || request.ObserveRootOnly)
        {
            var unresolved = await scan.LockJournal.ReadAsync(ct);
            if (unresolved.Length > 0)
                throw new IOException("Cannot treat a scan with unresolved locks as empty. " +
                    string.Join(" ", unresolved.Select(row => row.Detail)));
            summary = await scanService.WriteEmptyManifestAsync(scan, ct);
        }
        else
        {
            var progress = new ScanToEndpointWorkProgressAdapter(jobsRoot, request, artifacts, clock, time, ct);
            // Review preparation supplies its estimates from imported metadata on the Orchestrator.
            if (request.HashSelectedPathsOnly)
                summary = await scanService.ScanSelectedProofsAsync(scan, ct, progress);
            else if (request.OperationId.Value.StartsWith(PreparationRootOperation.ReviewPreparationPrefix, StringComparison.Ordinal))
                summary = await scanService.ScanForPreparationAsync(scan, ct, progress);
            else
                summary = await scanService.ScanAsync(scan, ct, progress);
            progress.Complete();
        }
        if (mirror is not null && mirror.ObserveSyncRoot(request.RootPath!) != observedRoot)
            throw new IOException("The configured root or its storage changed during the scan.");
        return new PreparationResult(summary, manifestPath, "Endpoint manifest prepared.");
    }

    // Carries scan evidence back to the single owner of terminal request artifacts.
    internal sealed record PreparationResult(ScanSummary Summary, string? ManifestPath, string Message);

    // Projects scan callbacks to throttled progress and bounded activity batches for the Orchestrator.
    private sealed class ScanToEndpointWorkProgressAdapter : IProgress<ScanProgress>
    {
        private const int ActivityBatchSize = 128;
        private static readonly TimeSpan PublishInterval = TimeSpan.FromMilliseconds(500);
        private readonly object _gate = new();
        private readonly EndpointWorkRequest _request;
        private readonly IEndpointWorkArtifactStore _artifacts;
        private readonly IClock _clock;
        private readonly TimeProvider _time;
        private readonly CancellationToken _cancellationToken;
        private readonly string _progressPath;
        private readonly string _activityPath;
        private readonly HashSet<string>? _hashRelativePaths;
        private readonly List<EndpointWorkActivity> _pendingActivity = new(ActivityBatchSize);
        private long _sequence = 1;
        private long _activitySequence;
        private string? _currentPath;
        private int _lastCheckedFileCount;
        private long? _lastPublish;
        private ScanProgress? _latest;

        public ScanToEndpointWorkProgressAdapter(
            string endpointJobsFolder,
            EndpointWorkRequest request,
            IEndpointWorkArtifactStore artifacts,
            IClock clock,
            TimeProvider time,
            CancellationToken cancellationToken)
        {
            _request = request;
            _artifacts = artifacts;
            _clock = clock;
            _time = time;
            _cancellationToken = cancellationToken;
            var working = EndpointJobLayout.Working(endpointJobsFolder);
            _progressPath = Path.Combine(working, EndpointJobLayout.EndpointWorkProgressFileName(request.OperationId.Value));
            _activityPath = Path.Combine(working, EndpointJobLayout.EndpointWorkActivityFileName(request.OperationId.Value));
            _hashRelativePaths = request.HashRelativePaths is null
                ? null
                : new HashSet<string>(request.HashRelativePaths, StringComparer.OrdinalIgnoreCase);
        }

        public void Report(ScanProgress value)
        {
            lock (_gate)
            {
                _latest = value;
                if (value.FileWait is { } stage && stage == value.Stage)
                {
                    AddActivity(value.CurrentPath!, "Waiting for access", stage);
                    Publish();
                    return;
                }
                if (value.CurrentPath is { Length: > 0 } path &&
                    (_request.ComputeHash || _hashRelativePaths?.Contains(path) == true))
                {
                    if (!string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase))
                    {
                        _currentPath = path;
                        AddActivity(path, "Hashing", "Endpoint-local deep verification hashing.");
                    }

                    if (value.CurrentItemBytesProcessed == 0 && value.CurrentItemTotalBytes is null &&
                        value.FilesProcessed > _lastCheckedFileCount)
                    {
                        _lastCheckedFileCount = value.FilesProcessed;
                        AddActivity(path, "Checked", "Endpoint-local deep verification checked.");
                    }
                }

                if (_lastPublish is null || _time.GetElapsedTime(_lastPublish.Value) >= PublishInterval)
                    Publish();
            }
        }

        public void Complete()
        {
            lock (_gate)
                Publish();
        }

        private void Publish()
        {
            _lastPublish = _time.GetTimestamp();
            FlushActivity();
            if (_latest is not { } value)
                return;

            try
            {
                _artifacts.WriteProgressAsync(new EndpointWorkProgress
                {
                    OperationId = _request.OperationId,
                    EndpointId = _request.EndpointId,
                    Status = EndpointOperationStatus.Running,
                    SequenceNumber = ++_sequence,
                    FilesDiscovered = value.TotalFilesExpected ?? value.FilesProcessed,
                    FilesProcessed = value.FilesProcessed,
                    BytesProcessed = value.BytesProcessed,
                    TotalBytesExpected = value.TotalBytesExpected,
                    CurrentPath = value.CurrentPath,
                    Message = value.Stage,
                    FileWait = value.FileWait,
                    UpdatedAt = _clock.UtcNow
                }, _progressPath, _cancellationToken).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Terminal results and manifests remain authoritative.
            }
        }

        private void AddActivity(string path, string state, string message)
        {
            _pendingActivity.Add(new EndpointWorkActivity
            {
                OperationId = _request.OperationId,
                EndpointId = _request.EndpointId,
                SequenceNumber = ++_activitySequence,
                RelativePath = path,
                State = state,
                Message = message,
                Timestamp = _clock.UtcNow
            });
            if (_pendingActivity.Count == ActivityBatchSize)
                FlushActivity();
        }

        private void FlushActivity()
        {
            if (_pendingActivity.Count == 0)
                return;

            try
            {
                _artifacts.AppendActivityAsync(_pendingActivity, _activityPath, _cancellationToken).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Activity is best-effort. Keep hashing when the journal cannot be written.
            }
            finally
            {
                _pendingActivity.Clear();
            }
        }
    }
}
