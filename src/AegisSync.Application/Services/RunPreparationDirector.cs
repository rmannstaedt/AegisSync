namespace AegisSync.Application;

public sealed class RunPreparationDirector
{
    private const string DefaultLeftEndpointId = "firebird";
    private const string DefaultRightEndpointId = "aegis";

    private readonly IEndpointRunPreparationWorker _endpointWorker;
    private readonly IEndpointManifestImporter _manifestImporter;
    private readonly WizardEngineService _wizardEngine;
    private readonly PreflightService _preflight;
    private readonly IFileSystem _fileSystem;
    private readonly IClock _clock;

    public RunPreparationDirector(
        IEndpointRunPreparationWorker endpointWorker,
        IEndpointManifestImporter manifestImporter,
        WizardEngineService wizardEngine,
        PreflightService preflight,
        IFileSystem fileSystem,
        IClock clock)
    {
        _endpointWorker = endpointWorker;
        _manifestImporter = manifestImporter;
        _wizardEngine = wizardEngine;
        _preflight = preflight;
        _fileSystem = fileSystem;
        _clock = clock;
    }

    public async Task<RunPreparationResultDto> PrepareAsync(
        RunPreparationRequestDto request,
        WizardWorkspaceOptions workspace,
        CancellationToken cancellationToken = default,
        IProgress<RunPreparationSnapshotDto>? progress = null)
    {
        var runId = CreateRunId();
        var pairs = request.FolderPairs
            .Where(pair => pair.IsEnabled)
            .Select(ToFolderPair)
            .ToArray();
        if (pairs.Length == 0)
            throw new WizardEngineValidationException(
                "folder-pairs-required",
                "At least one enabled folder pair is required.");

        var profile = new SyncProfile
        {
            Id = request.JobDefinitionName ?? "prepared-run",
            Name = request.JobName ?? "Prepared run",
            FolderPairs = pairs
        };
        var preflight = ToPreflightDto(_preflight.Run(
            profile,
            workspace.JobsRoot,
            endpointJobRoots: workspace.EndpointJobRoots));
        if (preflight.Issues.Any(issue => string.Equals(issue.Severity, "Error", StringComparison.OrdinalIgnoreCase)))
        {
            var blocked = new RunPreparationSnapshotDto(
                runId,
                "PreflightBlocked",
                pairs.Length,
                PlansPrepared: 0,
                FilesHashed: 0,
                BytesHashed: 0,
                Endpoints: []);
            progress?.Report(blocked);
            return new RunPreparationResultDto([], preflight, blocked);
        }

        var scratch = workspace.ResolveScratchFolder();
        _fileSystem.EnsureDirectory(scratch);

        var endpointRequests = BuildEndpointRequests(runId, pairs, scratch);
        var snapshot = new SnapshotTracker(runId, pairs.Length, _clock.UtcNow, endpointRequests);
        progress?.Report(snapshot.Build("Running"));

        EndpointPreparationResult[] endpointResults;
        try
        {
            endpointResults = await Task.WhenAll(endpointRequests.Select(endpointRequest =>
                RunEndpointPreparationAsync(endpointRequest, snapshot, progress, cancellationToken)));
        }
        catch (RunPreparationException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new RunPreparationException(
                new EndpointFailureClassification(
                    EndpointFailureKind.EndpointReturnedError,
                    $"Endpoint preparation failed: {ex.Message}"),
                ex);
        }

        var imports = await ImportEndpointManifestsAsync(endpointResults, cancellationToken);
        var plans = await BuildPlansAsync(pairs, imports, workspace, cancellationToken);
        foreach (var plan in plans)
        {
            snapshot.IncrementPlansPrepared();
            progress?.Report(snapshot.Build("Planning"));
        }

        var completed = snapshot.Build("Succeeded");
        progress?.Report(completed);
        return new RunPreparationResultDto(plans, preflight, completed);
    }

    private async Task<EndpointPreparationResult> RunEndpointPreparationAsync(
        EndpointRunPreparationRequest request,
        SnapshotTracker snapshot,
        IProgress<RunPreparationSnapshotDto>? progress,
        CancellationToken cancellationToken)
    {
        var endpointProgress = new ActionProgress<EndpointPreparationProgress>(value =>
        {
            snapshot.Update(value);
            progress?.Report(snapshot.Build("Running"));
        });

        EndpointPreparationResult result;
        try
        {
            result = await _endpointWorker.PrepareAsync(
                request,
                endpointProgress,
                cancellationToken);
        }
        catch (RunPreparationException ex)
        {
            snapshot.Fail(request.EndpointId, request.Side, ex.Failure);
            progress?.Report(snapshot.Build("Failed", ex.Message));
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var failure = new EndpointFailureClassification(
                EndpointFailureKind.EndpointReturnedError,
                $"Endpoint '{request.EndpointId.Value}' returned an error: {ex.Message}");
            snapshot.Fail(request.EndpointId, request.Side, failure);
            progress?.Report(snapshot.Build("Failed", failure.Message));
            throw new RunPreparationException(failure, ex);
        }

        if (result.Status != EndpointOperationStatus.Succeeded)
        {
            var failure = result.Failure ?? new EndpointFailureClassification(
                EndpointFailureKind.EndpointReturnedError,
                $"Endpoint '{request.EndpointId.Value}' did not complete preparation.");
            snapshot.Fail(request.EndpointId, request.Side, failure);
            progress?.Report(snapshot.Build("Failed", failure.Message));
            throw new RunPreparationException(failure);
        }

        snapshot.Succeed(result);
        progress?.Report(snapshot.Build("Running"));
        return result;
    }

    private async Task<IReadOnlyDictionary<ManifestKey, EndpointManifestImportResult>> ImportEndpointManifestsAsync(
        IReadOnlyList<EndpointPreparationResult> endpointResults,
        CancellationToken cancellationToken)
    {
        var imports = new Dictionary<ManifestKey, EndpointManifestImportResult>();
        foreach (var endpointResult in endpointResults)
        {
            foreach (var manifest in endpointResult.Manifests)
            {
                EndpointManifestImportResult imported;
                try
                {
                    imported = await _manifestImporter.ImportManifestAsync(manifest, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new RunPreparationException(
                        new EndpointFailureClassification(
                            EndpointFailureKind.InvalidOrUntrustedResponse,
                            $"Endpoint manifest for '{manifest.FolderPairId}' was invalid or untrusted: {ex.Message}"),
                        ex);
                }

                imports[new ManifestKey(imported.FolderPairId, imported.Side)] = imported;
            }
        }

        return imports;
    }

    private async Task<IReadOnlyList<PlanResultDto>> BuildPlansAsync(
        IReadOnlyList<FolderPair> pairs,
        IReadOnlyDictionary<ManifestKey, EndpointManifestImportResult> imports,
        WizardWorkspaceOptions workspace,
        CancellationToken cancellationToken)
    {
        var plans = new List<PlanResultDto>(pairs.Count);
        foreach (var pair in pairs)
        {
            var left = RequireImport(imports, pair.Id, EndpointSide.Left);
            var right = RequireImport(imports, pair.Id, EndpointSide.Right);
            var plan = await _wizardEngine.PlanAsync(
                new PlanRequestDto(
                    left.ImportedManifestPath,
                    right.ImportedManifestPath,
                    pair.SyncMode.ToString(),
                    pair.CompareMode.ToString()),
                workspace,
                cancellationToken);
            plans.Add(plan);
        }

        return plans;
    }

    private static EndpointManifestImportResult RequireImport(
        IReadOnlyDictionary<ManifestKey, EndpointManifestImportResult> imports,
        string folderPairId,
        EndpointSide side)
    {
        if (imports.TryGetValue(new ManifestKey(folderPairId, side), out var import))
            return import;

        throw new RunPreparationException(
            new EndpointFailureClassification(
                EndpointFailureKind.InvalidOrUntrustedResponse,
                $"Endpoint preparation did not produce a {side.ToString().ToLowerInvariant()} manifest for folder pair '{folderPairId}'."));
    }

    private IReadOnlyList<EndpointRunPreparationRequest> BuildEndpointRequests(
        string runId,
        IReadOnlyList<FolderPair> pairs,
        string scratch)
    {
        var leftGroups = pairs.GroupBy(
            pair => string.IsNullOrWhiteSpace(pair.LeftEndpointId) ? DefaultLeftEndpointId : pair.LeftEndpointId!,
            StringComparer.Ordinal);
        var rightGroups = pairs.GroupBy(
            pair => string.IsNullOrWhiteSpace(pair.RightEndpointId) ? DefaultRightEndpointId : pair.RightEndpointId!,
            StringComparer.Ordinal);

        return leftGroups
            .Select(group => BuildEndpointRequest(runId, group.Key, EndpointSide.Left, group, scratch))
            .Concat(rightGroups.Select(group => BuildEndpointRequest(runId, group.Key, EndpointSide.Right, group, scratch)))
            .ToArray();
    }

    private EndpointRunPreparationRequest BuildEndpointRequest(
        string runId,
        string endpointId,
        EndpointSide side,
        IEnumerable<FolderPair> pairs,
        string scratch)
    {
        var operationId = EndpointOperationId.Parse(
            $"prep-{runId}-{endpointId}-{side.ToString().ToLowerInvariant()}");
        var identity = EndpointIdentity.Parse(endpointId);
        var roots = pairs
            .Select(pair => new EndpointPreparationRoot(
                pair.Id,
                side == EndpointSide.Left ? pair.LeftPath : pair.RightPath,
                BuildEndpointManifestPath(scratch, runId, endpointId, side, pair.Id),
                AllowMissingAsEmpty: side == EndpointSide.Right))
            .ToArray();

        return new EndpointRunPreparationRequest(
            operationId,
            identity,
            side,
            roots,
            Hash: true);
    }

    private string BuildEndpointManifestPath(
        string scratch,
        string runId,
        string endpointId,
        EndpointSide side,
        string folderPairId) =>
        Path.Combine(
            scratch,
            $"{_clock.UtcNow:yyyyMMddTHHmmssfff}-{Safe(runId)}-{Safe(endpointId)}-" +
            $"{side.ToString().ToLowerInvariant()}-{Safe(folderPairId)}-{Guid.NewGuid():N}.endpoint.manifest.jsonl");

    private static FolderPair ToFolderPair(RunPreparationFolderPairDto dto)
    {
        if (!StrictEnumParser.TryParse<SyncMode>(dto.SyncMode, out var syncMode))
            throw new WizardEngineValidationException("unknown-sync-mode", $"Unknown sync mode '{dto.SyncMode}'.", dto.SyncMode);
        if (!StrictEnumParser.TryParse<CompareMode>(dto.CompareMode, out var compareMode))
            throw new WizardEngineValidationException("unknown-compare-mode", $"Unknown compare mode '{dto.CompareMode}'.", dto.CompareMode);

        return new FolderPair
        {
            Id = string.IsNullOrWhiteSpace(dto.Id) ? Guid.NewGuid().ToString("N") : dto.Id,
            DisplayName = dto.DisplayName,
            IsEnabled = dto.IsEnabled,
            LeftPath = dto.LeftPath,
            RightPath = dto.RightPath,
            LeftEndpointId = dto.LeftEndpointId,
            RightEndpointId = dto.RightEndpointId,
            SyncMode = syncMode,
            CompareMode = compareMode,
            VerificationMode = VerificationMode.ModifiedAndNewFilesOnly,
            DeletePolicy = DeletePolicy.ReportOnly,
            ConflictPolicy = ConflictPolicy.LeaveUnresolved
        };
    }

    private static PreflightResultDto ToPreflightDto(IReadOnlyList<PreflightCheckResult> results) =>
        new(results.Select(result => new PreflightIssueDto(
            result.Severity.ToString(),
            result.Code,
            result.Message,
            result.Subject)).ToArray());

    private static string CreateRunId() => Guid.NewGuid().ToString("N");

    private static string Safe(string value)
    {
        var safe = string.IsNullOrWhiteSpace(value) ? "item" : value.Trim();
        foreach (var ch in Path.GetInvalidFileNameChars())
            safe = safe.Replace(ch, '_');
        safe = safe.Replace(Path.DirectorySeparatorChar, '_').Replace(Path.AltDirectorySeparatorChar, '_');
        return safe.Length <= 48 ? safe : safe[..48];
    }

    private sealed record ManifestKey(string FolderPairId, EndpointSide Side);

    private sealed class ActionProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class SnapshotTracker
    {
        private readonly object _gate = new();
        private readonly string _runId;
        private readonly int _totalPairs;
        private readonly Dictionary<string, EndpointTracker> _endpoints;
        private int _plansPrepared;

        public SnapshotTracker(
            string runId,
            int totalPairs,
            DateTimeOffset now,
            IReadOnlyList<EndpointRunPreparationRequest> requests)
        {
            _runId = runId;
            _totalPairs = totalPairs;
            _endpoints = requests.ToDictionary(
                EndpointKey,
                request => new EndpointTracker(
                    request.EndpointId.Value,
                    request.Side,
                    EndpointOperationStatus.Queued,
                    request.Roots.Count,
                    ManifestCount: 0,
                    FilesDiscovered: 0,
                    FilesHashed: 0,
                    BytesHashed: 0,
                    BytesDiscovered: null,
                    UpdatedAt: now,
                    Failure: null),
                StringComparer.Ordinal);
        }

        public void Update(EndpointPreparationProgress progress)
        {
            lock (_gate)
            {
                _endpoints[EndpointKey(progress.EndpointId, progress.Side)] = new EndpointTracker(
                    progress.EndpointId.Value,
                    progress.Side,
                    progress.Status,
                    GetRootCount(progress.EndpointId, progress.Side),
                    GetManifestCount(progress.EndpointId, progress.Side),
                    progress.FilesDiscovered,
                    progress.FilesHashed,
                    progress.BytesHashed,
                    progress.BytesDiscovered,
                    progress.UpdatedAt,
                    progress.Failure);
            }
        }

        public void Succeed(EndpointPreparationResult result)
        {
            lock (_gate)
            {
                var key = EndpointKey(result.EndpointId, result.Side);
                var existing = _endpoints[key];
                _endpoints[key] = existing with
                {
                    Status = EndpointOperationStatus.Succeeded,
                    ManifestCount = result.Manifests.Count,
                    FilesDiscovered = result.Manifests.Sum(manifest => manifest.FileCount),
                    FilesHashed = result.Manifests.Sum(manifest => manifest.FileCount),
                    BytesHashed = result.Manifests.Sum(manifest => manifest.TotalBytes),
                    BytesDiscovered = result.Manifests.Sum(manifest => manifest.TotalBytes),
                    UpdatedAt = result.Manifests.Count == 0
                        ? existing.UpdatedAt
                        : result.Manifests.Max(manifest => manifest.CompletedAt),
                    Failure = null
                };
            }
        }

        public void Fail(
            EndpointIdentity endpointId,
            EndpointSide side,
            EndpointFailureClassification failure)
        {
            lock (_gate)
            {
                var key = EndpointKey(endpointId, side);
                var existing = _endpoints[key];
                _endpoints[key] = existing with
                {
                    Status = EndpointOperationStatus.Failed,
                    Failure = failure
                };
            }
        }

        public void IncrementPlansPrepared()
        {
            lock (_gate)
            {
                _plansPrepared++;
            }
        }

        public RunPreparationSnapshotDto Build(string status, string? errorMessage = null)
        {
            lock (_gate)
            {
                var endpoints = _endpoints.Values
                    .OrderBy(endpoint => endpoint.Side)
                    .ThenBy(endpoint => endpoint.EndpointId, StringComparer.Ordinal)
                    .Select(endpoint => new RunPreparationEndpointSnapshotDto(
                        endpoint.EndpointId,
                        endpoint.Side.ToString(),
                        endpoint.Status.ToString(),
                        endpoint.RootCount,
                        endpoint.ManifestCount,
                        endpoint.FilesDiscovered,
                        endpoint.FilesHashed,
                        endpoint.BytesHashed,
                        endpoint.Failure?.Kind.ToString(),
                        endpoint.Failure?.Message,
                        endpoint.BytesDiscovered))
                    .ToArray();

                return new RunPreparationSnapshotDto(
                    _runId,
                    status,
                    _totalPairs,
                    _plansPrepared,
                    endpoints.Sum(endpoint => endpoint.FilesHashed),
                    endpoints.Sum(endpoint => endpoint.BytesHashed),
                    endpoints,
                    errorMessage);
            }
        }

        private int GetRootCount(EndpointIdentity endpointId, EndpointSide side) =>
            _endpoints.TryGetValue(EndpointKey(endpointId, side), out var existing)
                ? existing.RootCount
                : 0;

        private int GetManifestCount(EndpointIdentity endpointId, EndpointSide side) =>
            _endpoints.TryGetValue(EndpointKey(endpointId, side), out var existing)
                ? existing.ManifestCount
                : 0;

        private static string EndpointKey(EndpointRunPreparationRequest request) =>
            EndpointKey(request.EndpointId, request.Side);

        private static string EndpointKey(EndpointIdentity endpointId, EndpointSide side) =>
            $"{endpointId.Value}\u001F{side}";
    }

    private sealed record EndpointTracker(
        string EndpointId,
        EndpointSide Side,
        EndpointOperationStatus Status,
        int RootCount,
        int ManifestCount,
        long FilesDiscovered,
        long FilesHashed,
        long BytesHashed,
        long? BytesDiscovered,
        DateTimeOffset UpdatedAt,
        EndpointFailureClassification? Failure);
}
