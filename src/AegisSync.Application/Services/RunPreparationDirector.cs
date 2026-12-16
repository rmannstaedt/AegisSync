using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AegisSync.Application;

// Pipelines endpoint metadata and selective hashing into per-pair review plans.
public sealed class RunPreparationDirector
{

    private readonly IEndpointRunPreparationWorker _endpointWorker;
    private readonly IEndpointManifestImporter _manifestImporter;
    private readonly IManifestReader _manifestReader;
    private readonly WizardEngineService _wizardEngine;
    private readonly PreflightService _preflight;
    private readonly IFileSystem _fileSystem;
    private readonly IClock _clock;
    private readonly ILogger<RunPreparationDirector> _logger;
    private readonly IReviewInventoryStore? _reviewInventories;

    public RunPreparationDirector(
        IEndpointRunPreparationWorker endpointWorker,
        IEndpointManifestImporter manifestImporter,
        IManifestReader manifestReader,
        WizardEngineService wizardEngine,
        PreflightService preflight,
        IFileSystem fileSystem,
        IClock clock,
        ILogger<RunPreparationDirector>? logger = null,
        IReviewInventoryStore? reviewInventories = null)
    {
        _endpointWorker = endpointWorker;
        _manifestImporter = manifestImporter;
        _manifestReader = manifestReader;
        _wizardEngine = wizardEngine;
        _preflight = preflight;
        _fileSystem = fileSystem;
        _clock = clock;
        _logger = logger ?? NullLogger<RunPreparationDirector>.Instance;
        _reviewInventories = reviewInventories;
    }

    public async Task<PlanResultDto> SaveDirectionChoicesAsync(PlanApprovalRequestDto request,
        WizardWorkspaceOptions workspace, CancellationToken ct, string wizardTaskId)
    {
        var plan = await _wizardEngine.ReadReviewedPlanAsync(request, ct);
        if (plan.SyncMode == SyncMode.TwoWay)
            return await _wizardEngine.ReviseTwoWayReviewAsync(plan, request, workspace, ct);

        if (!plan.SyncMode.IsOneWay() || request.Actions.Count != 0 ||
            plan.ReviewedDeletePolicy != DeletePolicy.Delete ||
            _reviewInventories is null ||
            await _reviewInventories.ReadAsync(request.PlanPath, request.PlanRevision!, ct) is not { } evidence)
            throw new WizardEngineValidationException("review-inventory-unavailable",
                "The saved comparison is unavailable. Select Refresh in Review before changing directions.");

        var pair = evidence.Pair;
        var left = await _manifestReader.ReadAsync(evidence.LeftManifest, ct);
        var right = await _manifestReader.ReadAsync(evidence.RightManifest, ct);
        var leftInventory = new TwoWayInventory(left, CompareMode.Fast);
        var rightInventory = new TwoWayInventory(right, CompareMode.Fast);
        TwoWayInventory.CheckCompatible(leftInventory, rightInventory);
        var runId = CreateRunId();
        var completed = await Task.WhenAll(
            CompleteProofsAsync(EndpointSide.Left, left, leftInventory, rightInventory),
            CompleteProofsAsync(EndpointSide.Right, right, rightInventory, leftInventory));

        return await _wizardEngine.PlanTwoWayFromInventoriesAsync(pair, plan.JobDefinitionId, completed[0], completed[1], earlier: null,
            workspace, ct, new(plan.SyncMode, DeletePolicy.Delete), request.TwoWayChoices, evidence.SelectionStartedAt);

        async Task<ManifestDocument> CompleteProofsAsync(
            EndpointSide side, ManifestDocument original, TwoWayInventory current, TwoWayInventory other)
        {
            var paths = ReviewInventoryProofs.MissingChecksums(current, other, pair.CompareMode);
            if (paths.Length == 0)
                return original;
            var endpoint = ManagedEndpointRoles.ForSide(side);
            var work = BuildEndpointRequest(runId, "review-proof", endpoint.Value, side,
                [new(pair, side, paths, TrackReviewInventory: true, HashSelectedPathsOnly: true)],
                workspace.ResolveScratchFolder(), hash: false)
                with { WizardTaskId = wizardTaskId };
            var result = await _endpointWorker.PrepareAsync(work, cancellationToken: ct);
            if (result.Status != EndpointOperationStatus.Succeeded)
                throw new WizardEngineValidationException("review-proof-unavailable",
                    result.Failure?.Message ?? $"Could not verify the selected files on the {side} endpoint.");
            if (result.OperationId != work.OperationId || result.EndpointId != endpoint || result.Side != side ||
                result.Manifests.Count != 1)
                throw new InvalidDataException("Review proof belonged to a different endpoint operation or folder pair.");
            var manifest = result.Manifests[0];
            if (manifest.OperationId != PreparationRootOperation.For(work.OperationId, 0) ||
                manifest.FolderPairId != pair.Id || manifest.EndpointId != endpoint || manifest.Side != side)
                throw new InvalidDataException("Review proof belonged to a different endpoint operation or folder pair.");
            var proved = await _manifestImporter.ReadVerifiedAsync(manifest, ct);
            return ReviewInventoryProofs.Merge(original, proved, paths);
        }
    }

    // A pair can advance once its own evidence is ready, independently of other endpoint roots.
    public async Task<RunPreparationResultDto> PrepareAsync(
        RunPreparationRequestDto request,
        WizardWorkspaceOptions workspace,
        CancellationToken cancellationToken = default,
        IProgress<RunPreparationSnapshotDto>? progress = null,
        string? wizardTaskId = null)
    {
        var overall = Stopwatch.StartNew();
        var runId = CreateRunId();
        var preparations = request.FolderPairs
            .Where(pair => pair.IsEnabled)
            .Select(dto => ToPairPreparation(dto, request.PreviousTwoWayReviews, request.JobDefinitionId is not null))
            .Select(preparation => preparation with
            {
                RetainReviewInventory = _reviewInventories is not null && !string.IsNullOrWhiteSpace(request.JobDefinitionId) &&
                    preparation.Pair.SyncMode.IsOneWay() && ManagedEndpointRoles.MatchesConfiguredPair(preparation.Pair)
            })
            .ToArray();
        var pairs = preparations.Select(preparation => preparation.Pair).ToArray();
        if (pairs.Length == 0)
            throw new WizardEngineValidationException(
                "folder-pairs-required",
                "At least one enabled folder pair is required.");

        _logger.LogInformation(
            "Run preparation {RunId} started for job '{JobName}' with {PairCount} enabled folder pair(s).",
            runId,
            request.JobName,
            pairs.Length);

        var profile = new SyncProfile
        {
            Id = request.JobDefinitionName ?? "prepared-run",
            Name = request.JobName ?? "Prepared run",
            FolderPairs = pairs
        };
        var preflightElapsed = Stopwatch.StartNew();
        var preflight = ToPreflightDto(_preflight.Run(
            profile,
            workspace.JobsRoot,
            endpointJobRoots: workspace.EndpointJobRoots));
        _logger.LogInformation(
            "Run preparation {RunId} preflight completed in {ElapsedMs} ms with {IssueCount} issue(s).",
            runId,
            preflightElapsed.ElapsedMilliseconds,
            preflight.Issues.Count);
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
            return new RunPreparationResultDto([], preflight, blocked, []);
        }

        var scratch = workspace.ResolveScratchFolder();
        _fileSystem.EnsureDirectory(scratch);

        var endpointRequests = BuildMetadataEndpointRequests(runId, "metadata", preparations, scratch);
        _logger.LogInformation(
            "Run preparation {RunId} built {RequestCount} metadata endpoint request(s) in {ElapsedMs} ms.",
            runId,
            endpointRequests.Count,
            overall.ElapsedMilliseconds);
        // Later selective hash passes may replace either manifest. Keep the original selection time.
        var selectionStartedAt = _clock.UtcNow;
        var snapshot = new SnapshotTracker(runId, pairs.Length, selectionStartedAt, endpointRequests);
        progress?.Report(snapshot.Build("Running"));

        var imports = new Dictionary<ManifestKey, EndpointManifestImportResult>();
        var plansByPairId = new Dictionary<string, PlanResultDto>(StringComparer.Ordinal);
        var pairStates = preparations.ToDictionary(
            preparation => preparation.Pair.Id,
            preparation => new PairPreparationState(preparation),
            StringComparer.Ordinal);
        using var pipelineCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pipelineToken = pipelineCancellation.Token;
        var active = new List<Task<PipelineOperationResult>>();
        var activePlans = new List<Task<PlanOperationResult>>();

        void Submit(EndpointRunPreparationRequest endpointRequest)
        {
            LogEndpointRequestSubmitted(runId, endpointRequest, overall.ElapsedMilliseconds);
            var task = RunPipelineOperationAsync(
                endpointRequest with { WizardTaskId = wizardTaskId }, snapshot, progress, pipelineToken);
            active.Add(task);
        }

        void SubmitPlan(PairPreparationState state)
        {
            if (state.PlanSubmitted || state.PlanBuilt || state.HasFailed)
                return;

            state.PlanSubmitted = true;
            var pairImports = ImportsForPair(state.Pair, imports);
            _logger.LogInformation(
                "Run preparation {RunId} plan build queued for folder pair {FolderPairId} ({CompareMode}) at {ElapsedMs} ms.",
                runId,
                state.Pair.Id,
                state.Pair.CompareMode,
                overall.ElapsedMilliseconds);
            activePlans.Add(BuildPlanOperationAsync(
                runId,
                state.Preparation,
                pairImports,
                workspace,
                overall,
                pipelineToken));
        }

        async Task<PlanOperationResult> BuildPlanOperationAsync(
            string operationRunId,
            PairPreparation preparation,
            IReadOnlyDictionary<ManifestKey, EndpointManifestImportResult> pairImports,
            WizardWorkspaceOptions operationWorkspace,
            Stopwatch operationOverall,
            CancellationToken operationCancellationToken)
        {
            var pair = preparation.Pair;
            var planElapsed = Stopwatch.StartNew();
            _logger.LogInformation(
                "Run preparation {RunId} plan build started for folder pair {FolderPairId} ({CompareMode}) at {ElapsedMs} ms.",
                operationRunId,
                pair.Id,
                pair.CompareMode,
                operationOverall.ElapsedMilliseconds);
            try
            {
                var plan = await BuildPlanAsync(
                    preparation, pairImports, operationWorkspace, request.JobDefinitionId, selectionStartedAt,
                    operationCancellationToken);
                _logger.LogInformation(
                    "Run preparation {RunId} plan build completed for folder pair {FolderPairId} in {PlanElapsedMs} ms at {ElapsedMs} ms.",
                    operationRunId,
                    pair.Id,
                    planElapsed.ElapsedMilliseconds,
                    operationOverall.ElapsedMilliseconds);
                return new PlanOperationResult(pair.Id, plan, Failure: null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(
                    ex,
                    "Run preparation {RunId} plan build failed for folder pair {FolderPairId} at {ElapsedMs} ms.",
                    operationRunId,
                    pair.Id,
                    operationOverall.ElapsedMilliseconds);
                var failure = new EndpointFailureClassification(
                    EndpointFailureKind.InvalidOrUntrustedResponse,
                    $"Folder pair '{pair.Id}' could not be planned: {ex.Message}");
                return new PlanOperationResult(pair.Id, Plan: null, failure);
            }
        }

        async Task HandlePairReadinessAsync(PairPreparationState state)
        {
            if (!state.MetadataReady || state.PlanBuilt || state.HasFailed)
                return;

            if (state.Pair.CompareMode == CompareMode.Fast && state.Pair.SyncMode != SyncMode.TwoWay &&
                state.Pair.DeletePolicy != DeletePolicy.Delete)
            {
                SubmitPlan(state);
                return;
            }

            if (!state.HashSubmitted)
            {
                state.HashSubmitted = true;
                var selectionElapsed = Stopwatch.StartNew();
                _logger.LogInformation(
                    "Run preparation {RunId} checksum hash selection started for folder pair {FolderPairId} at {ElapsedMs} ms.",
                    runId,
                    state.Pair.Id,
                    overall.ElapsedMilliseconds);
                IReadOnlyList<EndpointRunPreparationRequest> hashRequests;
                try
                {
                    hashRequests = await BuildSelectiveHashRequestsAsync(runId, [state.Pair], scratch, imports, pipelineToken,
                        state.Preparation.RetainReviewInventory);
                }
                catch (Exception ex) when (ex is not OperationCanceledException && state.Pair.SyncMode == SyncMode.TwoWay)
                {
                    state.MarkFailed(new(EndpointFailureKind.InvalidOrUntrustedResponse, ex.Message));
                    return;
                }
                state.PendingHashOperations = hashRequests.Count;
                _logger.LogInformation(
                    "Run preparation {RunId} checksum hash selection completed for folder pair {FolderPairId} in {SelectionElapsedMs} ms with {RequestCount} request(s) at {ElapsedMs} ms.",
                    runId,
                    state.Pair.Id,
                    selectionElapsed.ElapsedMilliseconds,
                    hashRequests.Count,
                    overall.ElapsedMilliseconds);
                foreach (var hashRequest in hashRequests)
                    Submit(hashRequest);
            }

            if (state.PendingHashOperations == 0)
                SubmitPlan(state);
        }

        foreach (var endpointRequest in endpointRequests)
            Submit(endpointRequest);

        try
        {
            while (active.Count > 0 || activePlans.Count > 0)
            {
                var completedTask = await Task.WhenAny(active.Cast<Task>().Concat(activePlans));
                if (completedTask is Task<PlanOperationResult> completedPlanTask)
                {
                    activePlans.Remove(completedPlanTask);
                    var planOperation = await completedPlanTask;
                    var planState = pairStates[planOperation.FolderPairId];
                    if (planState.HasFailed)
                        continue;

                    if (planOperation.Failure is not null)
                    {
                        planState.MarkFailed(planOperation.Failure);
                        continue;
                    }

                    plansByPairId[planOperation.FolderPairId] = planOperation.Plan!;
                    planState.PlanBuilt = true;
                    snapshot.IncrementPlansPrepared();
                    progress?.Report(snapshot.Build("Planning"));
                    continue;
                }

                var completedEndpointTask = (Task<PipelineOperationResult>)completedTask;
                active.Remove(completedEndpointTask);
                var operation = await completedEndpointTask;
                var state = PairStateForRequest(pairStates, operation.Request);
                if (state.HasFailed)
                    continue;

                if (operation.Failure is not null)
                {
                    state.MarkFailed(operation.Failure);
                    continue;
                }

                var endpointResult = operation.Result!;
                var isContentHashRequest = IsContentHashRequest(operation.Request);
                Dictionary<ManifestKey, EndpointManifestImportResult> imported;
                try
                {
                    var importElapsed = Stopwatch.StartNew();
                    _logger.LogInformation(
                        "Run preparation {RunId} manifest import started for operation {OperationId} at {ElapsedMs} ms.",
                        runId,
                        operation.Request.OperationId.Value,
                        overall.ElapsedMilliseconds);
                    imported = await ImportEndpointManifestsAsync([endpointResult], pipelineToken);
                    _logger.LogInformation(
                        "Run preparation {RunId} manifest import completed for operation {OperationId} in {ImportElapsedMs} ms with {ManifestCount} manifest(s) at {ElapsedMs} ms.",
                        runId,
                        operation.Request.OperationId.Value,
                        importElapsed.ElapsedMilliseconds,
                        imported.Count,
                        overall.ElapsedMilliseconds);
                }
                catch (RunPreparationException ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Run preparation {RunId} manifest import failed for operation {OperationId} at {ElapsedMs} ms.",
                        runId,
                        operation.Request.OperationId.Value,
                        overall.ElapsedMilliseconds);
                    state.MarkFailed(ex.Failure);
                    continue;
                }

                foreach (var (key, value) in imported)
                {
                    state = pairStates[value.FolderPairId];
                    if (state.HasFailed)
                        continue;

                    if (isContentHashRequest)
                    {
                        if (state.Pair.SyncMode == SyncMode.TwoWay || state.Preparation.RetainReviewInventory)
                        {
                            try
                            {
                                TwoWayInventory.RequireSameMetadata(
                                    await _manifestReader.ReadAsync(imports[key].ImportedManifestPath, pipelineToken),
                                    await _manifestReader.ReadAsync(value.ImportedManifestPath, pipelineToken));
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                state.MarkFailed(new(EndpointFailureKind.InvalidOrUntrustedResponse, ex.Message));
                                continue;
                            }
                        }
                        state.PendingHashOperations--;
                    }
                    else
                    {
                        state.MarkMetadataReady(value.Side);
                    }

                    imports[key] = value;
                    await HandlePairReadinessAsync(state);
                }
            }
        }
        catch (RunPreparationException)
        {
            await pipelineCancellation.CancelAsync();
            await ObserveOutstandingAsync(active);
            await ObserveOutstandingPlansAsync(activePlans);
            throw;
        }
        catch (OperationCanceledException)
        {
            await pipelineCancellation.CancelAsync();
            await ObserveOutstandingAsync(active);
            await ObserveOutstandingPlansAsync(activePlans);
            throw;
        }
        catch (Exception ex)
        {
            await pipelineCancellation.CancelAsync();
            await ObserveOutstandingAsync(active);
            await ObserveOutstandingPlansAsync(activePlans);
            throw new RunPreparationException(
                new EndpointFailureClassification(
                    EndpointFailureKind.EndpointReturnedError,
                    $"Endpoint preparation pipeline failed: {ex.Message}"),
                ex);
        }

        var pairResults = BuildPairResults(pairs, pairStates, plansByPairId);
        var plans = pairResults
            .Where(result => result.Plan is not null)
            .Select(result => result.Plan!)
            .ToArray();
        var finalStatus = pairResults.Any(result => string.Equals(
            result.Status,
            "SkippedFailed",
            StringComparison.Ordinal))
            ? "SucceededWithSkippedPairs"
            : "Succeeded";

        var completed = snapshot.Build(finalStatus);
        progress?.Report(completed);
        _logger.LogInformation(
            "Run preparation {RunId} completed with status {Status} in {ElapsedMs} ms. Planned {PlanCount} of {PairCount} folder pair(s).",
            runId,
            finalStatus,
            overall.ElapsedMilliseconds,
            plans.Length,
            pairs.Length);
        return new RunPreparationResultDto(plans, preflight, completed, pairResults);
    }

    private void LogEndpointRequestSubmitted(
        string runId,
        EndpointRunPreparationRequest request,
        long elapsedMilliseconds)
    {
        var rootSummary = string.Join(
            ", ",
            request.Roots.Select(root =>
                $"{root.FolderPairId}:{request.Side}:{(root.HashRelativePaths is null ? "metadata" : $"hash {root.HashRelativePaths.Count} path(s)")}"));
        _logger.LogInformation(
            "Run preparation {RunId} endpoint request submitted at {ElapsedMs} ms: operation {OperationId}, endpoint {EndpointId}, side {Side}, hash={Hash}, roots=[{Roots}].",
            runId,
            elapsedMilliseconds,
            request.OperationId.Value,
            request.EndpointId.Value,
            request.Side,
            IsContentHashRequest(request),
            rootSummary);
    }

    private async Task<EndpointPreparationResult> RunEndpointPreparationAsync(
        EndpointRunPreparationRequest request,
        SnapshotTracker snapshot,
        IProgress<RunPreparationSnapshotDto>? progress,
        CancellationToken cancellationToken,
        bool reportOperationFailureAsGlobal = true)
    {
        snapshot.Register(request, _clock.UtcNow);
        var isContentHashRequest = IsContentHashRequest(request);
        var elapsed = Stopwatch.StartNew();
        _logger.LogInformation(
            "Run preparation endpoint operation {OperationId} started on endpoint {EndpointId} side {Side}; hash={Hash}; root count={RootCount}.",
            request.OperationId.Value,
            request.EndpointId.Value,
            request.Side,
            isContentHashRequest,
            request.Roots.Count);
        var endpointProgress = new ActionProgress<EndpointPreparationProgress>(value =>
        {
            snapshot.Update(value, isContentHashRequest);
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
            _logger.LogWarning(
                ex,
                "Run preparation endpoint operation {OperationId} failed after {ElapsedMs} ms.",
                request.OperationId.Value,
                elapsed.ElapsedMilliseconds);
            snapshot.Fail(request.OperationId, request.EndpointId, request.Side, ex.Failure);
            progress?.Report(snapshot.Build(reportOperationFailureAsGlobal ? "Failed" : "Running", ex.Message));
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Run preparation endpoint operation {OperationId} errored after {ElapsedMs} ms.",
                request.OperationId.Value,
                elapsed.ElapsedMilliseconds);
            var failure = new EndpointFailureClassification(
                EndpointFailureKind.EndpointReturnedError,
                $"Endpoint '{request.EndpointId.Value}' returned an error: {ex.Message}");
            snapshot.Fail(request.OperationId, request.EndpointId, request.Side, failure);
            progress?.Report(snapshot.Build(reportOperationFailureAsGlobal ? "Failed" : "Running", failure.Message));
            throw new RunPreparationException(failure, ex);
        }

        if (result.Status != EndpointOperationStatus.Succeeded)
        {
            _logger.LogWarning(
                "Run preparation endpoint operation {OperationId} returned status {Status} after {ElapsedMs} ms.",
                request.OperationId.Value,
                result.Status,
                elapsed.ElapsedMilliseconds);
            var failure = result.Failure ?? new EndpointFailureClassification(
                EndpointFailureKind.EndpointReturnedError,
                $"Endpoint '{request.EndpointId.Value}' did not complete preparation.");
            snapshot.Fail(request.OperationId, request.EndpointId, request.Side, failure);
            progress?.Report(snapshot.Build(reportOperationFailureAsGlobal ? "Failed" : "Running", failure.Message));
            throw new RunPreparationException(failure);
        }

        snapshot.Succeed(result, isContentHashRequest);
        progress?.Report(snapshot.Build("Running"));
        _logger.LogInformation(
            "Run preparation endpoint operation {OperationId} completed in {ElapsedMs} ms with {ManifestCount} manifest(s), {FileCount} file(s), {ByteCount} byte(s).",
            request.OperationId.Value,
            elapsed.ElapsedMilliseconds,
            result.Manifests.Count,
            result.Manifests.Sum(manifest => manifest.FileCount),
            result.Manifests.Sum(manifest => manifest.TotalBytes));
        return result;
    }

    private async Task<PipelineOperationResult> RunPipelineOperationAsync(
        EndpointRunPreparationRequest request,
        SnapshotTracker snapshot,
        IProgress<RunPreparationSnapshotDto>? progress,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await RunEndpointPreparationAsync(
                request,
                snapshot,
                progress,
                cancellationToken,
                reportOperationFailureAsGlobal: false);
            return new PipelineOperationResult(request, result, Failure: null);
        }
        catch (RunPreparationException ex)
        {
            return new PipelineOperationResult(request, Result: null, ex.Failure);
        }
    }

    private async Task<Dictionary<ManifestKey, EndpointManifestImportResult>> ImportEndpointManifestsAsync(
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

    private async Task<PlanResultDto> BuildPlanAsync(
        PairPreparation preparation,
        IReadOnlyDictionary<ManifestKey, EndpointManifestImportResult> imports,
        WizardWorkspaceOptions workspace,
        string? jobDefinitionId,
        DateTimeOffset selectionStartedAt,
        CancellationToken cancellationToken)
    {
        var pair = preparation.Pair;
        var left = RequireImport(imports, pair.Id, EndpointSide.Left);
        var right = RequireImport(imports, pair.Id, EndpointSide.Right);
        if (pair.SyncMode == SyncMode.TwoWay)
            return await _wizardEngine.PlanTwoWayAsync(pair, jobDefinitionId, left.ImportedManifestPath,
                right.ImportedManifestPath, preparation.PreviousReview, workspace, cancellationToken,
                preparation.Defaults, preparation.Directions, selectionStartedAt);
        var plan = await _wizardEngine.PlanAsync(
            new PlanRequestDto(
                left.ImportedManifestPath,
                right.ImportedManifestPath,
                pair.SyncMode.ToString(),
                pair.CompareMode.ToString(),
                pair.DeletePolicy.ToString()),
            workspace,
            cancellationToken,
            jobDefinitionId: jobDefinitionId,
            requireTrackedSource: preparation.RetainReviewInventory);
        if (preparation.RetainReviewInventory)
            await _reviewInventories!.SaveAsync(plan.PlanPath, plan.PlanRevision!,
                new(pair, left.ImportedManifestPath, right.ImportedManifestPath, selectionStartedAt), cancellationToken);
        return plan;
    }

    private static IReadOnlyDictionary<ManifestKey, EndpointManifestImportResult> ImportsForPair(
        FolderPair pair,
        IReadOnlyDictionary<ManifestKey, EndpointManifestImportResult> imports)
    {
        var leftKey = new ManifestKey(pair.Id, EndpointSide.Left);
        var rightKey = new ManifestKey(pair.Id, EndpointSide.Right);
        return new Dictionary<ManifestKey, EndpointManifestImportResult>
        {
            [leftKey] = imports[leftKey],
            [rightKey] = imports[rightKey]
        };
    }

    private static async Task ObserveOutstandingAsync(IEnumerable<Task<PipelineOperationResult>> active)
    {
        foreach (var task in active.ToArray())
        {
            try
            {
                await task;
            }
            catch
            {
                // The original failure/cancellation is reported by the caller.
            }
        }
    }

    private static async Task ObserveOutstandingPlansAsync(IEnumerable<Task<PlanOperationResult>> active)
    {
        foreach (var task in active.ToArray())
        {
            try
            {
                await task;
            }
            catch
            {
                // The original failure/cancellation is reported by the caller.
            }
        }
    }

    private static PairPreparationState PairStateForRequest(
        IReadOnlyDictionary<string, PairPreparationState> pairStates,
        EndpointRunPreparationRequest request)
    {
        var root = AssertSingleRoot(request);
        return pairStates[root.FolderPairId];
    }

    private static EndpointPreparationRoot AssertSingleRoot(EndpointRunPreparationRequest request)
    {
        if (request.Roots.Count == 1)
            return request.Roots[0];

        throw new RunPreparationException(
            new EndpointFailureClassification(
                EndpointFailureKind.InvalidOrUntrustedResponse,
                $"Endpoint preparation operation '{request.OperationId.Value}' was expected to target exactly one folder-pair root."));
    }

    private static IReadOnlyList<RunPreparationPairResultDto> BuildPairResults(
        IReadOnlyList<FolderPair> pairs,
        IReadOnlyDictionary<string, PairPreparationState> pairStates,
        IReadOnlyDictionary<string, PlanResultDto> plansByPairId)
    {
        return pairs.Select(pair =>
        {
            var state = pairStates[pair.Id];
            if (plansByPairId.TryGetValue(pair.Id, out var plan))
                return PairPlanned(pair, plan);

            var failure = state.Failure ?? new EndpointFailureClassification(
                EndpointFailureKind.EndpointReturnedError,
                $"Folder pair '{pair.Id}' did not produce a review plan.");
            return PairSkippedFailed(pair, failure);
        }).ToArray();
    }

    private static RunPreparationPairResultDto PairPlanned(FolderPair pair, PlanResultDto plan) =>
        new(
            pair.Id,
            pair.DisplayName,
            pair.LeftPath,
            pair.RightPath,
            "Planned",
            plan);

    private static RunPreparationPairResultDto PairSkippedFailed(
        FolderPair pair,
        EndpointFailureClassification failure) =>
        new(
            pair.Id,
            pair.DisplayName,
            pair.LeftPath,
            pair.RightPath,
            "SkippedFailed",
            Plan: null,
            failure.Kind.ToString(),
            failure.Message);

    private async Task<IReadOnlyList<EndpointRunPreparationRequest>> BuildSelectiveHashRequestsAsync(
        string runId,
        IReadOnlyList<FolderPair> pairs,
        string scratch,
        IReadOnlyDictionary<ManifestKey, EndpointManifestImportResult> imports,
        CancellationToken cancellationToken,
        bool retainReviewInventory)
    {
        var roots = new List<EndpointHashRootSelection>();
        var requests = new List<EndpointRunPreparationRequest>();
        foreach (var pair in pairs.Where(pair => pair.SyncMode == SyncMode.TwoWay))
        {
            if (pair.CompareMode == CompareMode.Checksum)
            {
                requests.AddRange(BuildEndpointRequests(runId, "inventory-hash", [pair], scratch, hash: true));
                continue;
            }

            var leftDoc = await _manifestReader.ReadAsync(RequireImport(imports, pair.Id, EndpointSide.Left).ImportedManifestPath, cancellationToken);
            var rightDoc = await _manifestReader.ReadAsync(RequireImport(imports, pair.Id, EndpointSide.Right).ImportedManifestPath, cancellationToken);
            var left = new TwoWayInventory(leftDoc, CompareMode.Fast);
            var right = new TwoWayInventory(rightDoc, CompareMode.Fast);
            TwoWayInventory.CheckCompatible(left, right);
            AddFastProofPaths(pair, EndpointSide.Left, left, right);
            AddFastProofPaths(pair, EndpointSide.Right, right, left);
        }
        foreach (var pair in pairs.Where(pair => pair.SyncMode != SyncMode.TwoWay &&
                     (pair.CompareMode == CompareMode.Checksum || pair.DeletePolicy == DeletePolicy.Delete)))
        {
            var leftImport = RequireImport(imports, pair.Id, EndpointSide.Left);
            var rightImport = RequireImport(imports, pair.Id, EndpointSide.Right);
            var left = await _manifestReader.ReadAsync(leftImport.ImportedManifestPath, cancellationToken);
            var right = await _manifestReader.ReadAsync(rightImport.ImportedManifestPath, cancellationToken);
            var selection = SelectHashPaths(left.Entries, right.Entries,
                pair.CompareMode == CompareMode.Checksum,
                pair.DeletePolicy == DeletePolicy.Delete ? pair.SyncMode.DestinationSide() : null);
            if (selection.Left.Count > 0)
            {
                roots.Add(new EndpointHashRootSelection(
                    pair,
                    EndpointSide.Left,
                    selection.Left, retainReviewInventory));
            }

            if (selection.Right.Count > 0)
            {
                roots.Add(new EndpointHashRootSelection(
                    pair,
                    EndpointSide.Right,
                    selection.Right, retainReviewInventory));
            }
        }

        requests.AddRange(BuildEndpointRequests(runId, "selective-hash", roots, scratch, hash: false));
        return requests;

        void AddFastProofPaths(FolderPair pair, EndpointSide side, TwoWayInventory current, TwoWayInventory other)
        {
            // Fast classifies from metadata. Hash differing versions for explicit overwrites or removals in Review.
            var paths = current.Files.Where(item =>
                    !TwoWayInventory.Matches(item.Value, other.Files.GetValueOrDefault(item.Key), CompareMode.Fast))
                .Select(item => item.Key.Value).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            if (paths.Length > 0)
                roots.Add(new(pair, side, paths));
        }
    }

    private static HashPathSelection SelectHashPaths(
        IReadOnlyList<ManifestFileEntry> left,
        IReadOnlyList<ManifestFileEntry> right,
        bool hashCounterparts,
        EndpointSide? mirrorDestination)
    {
        var leftPaths = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var rightPaths = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var leftByPath = left.ToDictionary(entry => entry.RelativePath, entry => entry);
        var rightByPath = right.ToDictionary(entry => entry.RelativePath, entry => entry);

        foreach (var (path, l) in leftByPath)
        {
            if (!rightByPath.TryGetValue(path, out var r))
                continue;

            if (hashCounterparts && l.SizeBytes == r.SizeBytes)
            {
                leftPaths.Add(path.Value);
                rightPaths.Add(path.Value);
            }
        }

        if (mirrorDestination == EndpointSide.Left)
            leftPaths.UnionWith(leftByPath.Keys.Where(path => !rightByPath.ContainsKey(path)).Select(path => path.Value));
        if (mirrorDestination == EndpointSide.Right)
            rightPaths.UnionWith(rightByPath.Keys.Where(path => !leftByPath.ContainsKey(path)).Select(path => path.Value));

        return new HashPathSelection(leftPaths.ToArray(), rightPaths.ToArray());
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
        string phase,
        IReadOnlyList<FolderPair> pairs,
        string scratch,
        bool hash)
    {
        var roots = pairs
            .SelectMany(pair => new[]
            {
                new EndpointHashRootSelection(pair, EndpointSide.Left, null),
                new EndpointHashRootSelection(pair, EndpointSide.Right, null)
            })
            .ToArray();

        return BuildEndpointRequests(runId, phase, roots, scratch, hash);
    }

    private IReadOnlyList<EndpointRunPreparationRequest> BuildMetadataEndpointRequests(
        string runId,
        string phase,
        IReadOnlyList<PairPreparation> preparations,
        string scratch)
    {
        return preparations
            .SelectMany(preparation => new[]
            {
                new EndpointHashRootSelection(preparation.Pair, EndpointSide.Left, null, preparation.RetainReviewInventory),
                new EndpointHashRootSelection(preparation.Pair, EndpointSide.Right, null, preparation.RetainReviewInventory)
            })
            .Select(root => BuildEndpointRequest(
                runId,
                phase,
                EndpointIdForRoot(root),
                root.Side,
                [root],
                scratch,
                hash: false))
            .ToArray();
    }

    private IReadOnlyList<EndpointRunPreparationRequest> BuildEndpointRequests(
        string runId,
        string phase,
        IReadOnlyList<EndpointHashRootSelection> roots,
        string scratch,
        bool hash)
    {
        var leftGroups = roots
            .Where(root => root.Side == EndpointSide.Left)
            .GroupBy(
            root => EndpointIdForRoot(root),
            StringComparer.Ordinal);
        var rightGroups = roots
            .Where(root => root.Side == EndpointSide.Right)
            .GroupBy(
            root => EndpointIdForRoot(root),
            StringComparer.Ordinal);

        return leftGroups
            .Select(group => BuildEndpointRequest(runId, phase, group.Key, EndpointSide.Left, group, scratch, hash))
            .Concat(rightGroups.Select(group => BuildEndpointRequest(runId, phase, group.Key, EndpointSide.Right, group, scratch, hash)))
            .ToArray();
    }

    private EndpointRunPreparationRequest BuildEndpointRequest(
        string runId,
        string phase,
        string endpointId,
        EndpointSide side,
        IEnumerable<EndpointHashRootSelection> rootsToPrepare,
        string scratch,
        bool hash)
    {
        var selectedRoots = rootsToPrepare.ToArray();
        var sideToken = side.ToString().ToLowerInvariant();
        var rootToken = selectedRoots.Length == 1
            ? OperationToken(selectedRoots[0].Pair.Id)
            : $"roots-{selectedRoots.Length}-{StableTokenHash(string.Join("|", selectedRoots.Select(root => root.Pair.Id)))}";
        var operationId = EndpointOperationId.Parse(
            $"prep-{runId}-{phase}-{endpointId}-{sideToken}-{rootToken}");
        var identity = EndpointIdentity.Parse(endpointId);
        var roots = selectedRoots
            .Select(root => new EndpointPreparationRoot(
                root.Pair.Id,
                side == EndpointSide.Left ? root.Pair.LeftPath : root.Pair.RightPath,
                BuildEndpointManifestPath(scratch, runId, endpointId, side, root.Pair.Id),
                AllowMissingAsEmpty: root.TrackReviewInventory || root.Pair.SyncMode == SyncMode.TwoWay ||
                    side == root.Pair.SyncMode.DestinationSide(),
                HashRelativePaths: root.HashRelativePaths,
                IncludeDirectories: root.TrackReviewInventory || root.Pair.SyncMode == SyncMode.TwoWay ||
                    root.Pair.DeletePolicy == DeletePolicy.Delete,
                TrackSyncRoot: root.TrackReviewInventory || root.Pair.SyncMode == SyncMode.TwoWay,
                HashSelectedPathsOnly: root.HashSelectedPathsOnly))
            .ToArray();

        return new EndpointRunPreparationRequest(
            operationId,
            identity,
            side,
            roots,
            Hash: hash);
    }

    private static string EndpointIdForRoot(EndpointHashRootSelection root) =>
        ManagedEndpointRoles.ForSide(root.Side).Value;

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

    private static PairPreparation ToPairPreparation(
        RunPreparationFolderPairDto dto, IReadOnlyDictionary<string, PlanApprovalRequestDto>? previousReviews, bool savedJob)
    {
        if (!StrictEnumParser.TryParse<SyncMode>(dto.SyncMode, out var syncMode))
            throw new WizardEngineValidationException("unknown-sync-mode", $"Unknown sync mode '{dto.SyncMode}'.", dto.SyncMode);
        if (!syncMode.IsOneWay() && syncMode != SyncMode.TwoWay)
            throw new WizardEngineValidationException("sync-mode-not-implemented",
                "Choose a synchronization direction for the saved pair, or use Deep verification to compare its files.");
        if (!StrictEnumParser.TryParse<CompareMode>(dto.CompareMode, out var compareMode))
            throw new WizardEngineValidationException("unknown-compare-mode", $"Unknown compare mode '{dto.CompareMode}'.", dto.CompareMode);
        if (!StrictEnumParser.TryParse<DeletePolicy>(dto.DeletePolicy, out var deletePolicy))
            throw new WizardEngineValidationException("unknown-delete-policy", $"Unknown removal policy '{dto.DeletePolicy}'.", dto.DeletePolicy);
        if (savedJob || syncMode == SyncMode.TwoWay)
            deletePolicy = DeletePolicies.ForSavedPair(syncMode);
        if (deletePolicy == DeletePolicy.Delete && !syncMode.IsOneWay())
            throw new WizardEngineValidationException("mirror-requires-one-way", "Mirroring requires one-way sync.");

        var useDirectionalReview = dto.DirectionChoices is not null && syncMode != SyncMode.TwoWay;
        if (useDirectionalReview && !syncMode.IsOneWay())
            throw new WizardEngineValidationException("directional-review-unavailable", "This pair does not support direction changes.");
        var defaults = useDirectionalReview ? new DirectionalReviewDefaults(syncMode, deletePolicy) : null;
        var pair = new FolderPair
        {
            Id = string.IsNullOrWhiteSpace(dto.Id) ? Guid.NewGuid().ToString("N") : dto.Id,
            DisplayName = dto.DisplayName,
            IsEnabled = dto.IsEnabled,
            LeftPath = dto.LeftPath,
            RightPath = dto.RightPath,
            LeftEndpointId = dto.LeftEndpointId,
            RightEndpointId = dto.RightEndpointId,
            SyncMode = useDirectionalReview ? SyncMode.TwoWay : syncMode,
            CompareMode = compareMode,
            VerificationMode = VerificationMode.ModifiedAndNewFilesOnly,
            DeletePolicy = useDirectionalReview ? DeletePolicy.Ignore : deletePolicy,
            ConflictPolicy = ConflictPolicy.LeaveUnresolved
        };
        return new(pair, defaults, dto.DirectionChoices, previousReviews?.GetValueOrDefault(pair.Id));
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

    private static string OperationToken(string value)
    {
        var source = string.IsNullOrWhiteSpace(value) ? "item" : value.Trim();
        var chars = source
            .Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_')
            .ToArray();
        var token = new string(chars).Trim('_');
        if (string.IsNullOrWhiteSpace(token) || token is "." or "..")
            token = "item";

        if (token.Length > 40)
            token = token[..40];

        return $"{token}-{StableTokenHash(source)}";
    }

    private static string StableTokenHash(string value)
    {
        unchecked
        {
            var hash = 2166136261u;
            foreach (var ch in value)
            {
                hash ^= ch;
                hash *= 16777619u;
            }

            return hash.ToString("x8");
        }
    }

    private static bool IsContentHashRequest(EndpointRunPreparationRequest request) =>
        request.Hash || request.Roots.Any(root => root.HashRelativePaths is { Count: > 0 });

    // Identifies manifest so records and observations can be matched.
    private sealed record ManifestKey(string FolderPairId, EndpointSide Side);

    // Keeps endpoint hash root selection information together while run preparation director processes it.
    private sealed record EndpointHashRootSelection(
        FolderPair Pair,
        EndpointSide Side,
        IReadOnlyList<string>? HashRelativePaths,
        bool TrackReviewInventory = false,
        bool HashSelectedPathsOnly = false);

    // Keeps hash path selection information together while run preparation director processes it.
    private sealed record HashPathSelection(
        IReadOnlyList<string> Left,
        IReadOnlyList<string> Right);

    // Records the result of pipeline operation for downstream decisions.
    private sealed record PipelineOperationResult(
        EndpointRunPreparationRequest Request,
        EndpointPreparationResult? Result,
        EndpointFailureClassification? Failure);

    // Records the result of plan operation for downstream decisions.
    private sealed record PlanOperationResult(
        string FolderPairId,
        PlanResultDto? Plan,
        EndpointFailureClassification? Failure);

    // Invokes the workflow's progress callback inline so observations stay ordered with the work.
    private sealed class ActionProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    // Binds effective scan settings to the saved defaults and draft supplied at preparation.
    private sealed record PairPreparation(FolderPair Pair, DirectionalReviewDefaults? Defaults,
        IReadOnlyList<TwoWayChoiceDto>? Directions, PlanApprovalRequestDto? PreviousReview, bool RetainReviewInventory = false);

    // Tracks pair preparation between workflow transitions.
    private sealed class PairPreparationState(PairPreparation preparation)
    {
        public PairPreparation Preparation { get; } = preparation;
        public FolderPair Pair => Preparation.Pair;
        public bool LeftMetadataReady { get; private set; }
        public bool RightMetadataReady { get; private set; }
        public bool MetadataReady => LeftMetadataReady && RightMetadataReady;
        public bool HashSubmitted { get; set; }
        public int PendingHashOperations { get; set; }
        public bool PlanSubmitted { get; set; }
        public bool PlanBuilt { get; set; }
        public EndpointFailureClassification? Failure { get; private set; }
        public bool HasFailed => Failure is not null;

        public void MarkMetadataReady(EndpointSide side)
        {
            if (side == EndpointSide.Left)
                LeftMetadataReady = true;
            else
                RightMetadataReady = true;
        }

        public void MarkFailed(EndpointFailureClassification failure)
        {
            Failure ??= failure;
        }
    }

    // Keeps snapshot tracker information together while run preparation director processes it.
    private sealed class SnapshotTracker
    {
        private readonly object _gate = new();
        private readonly string _runId;
        private readonly int _totalPairs;
        private readonly Dictionary<string, EndpointTracker> _operations;
        private int _plansPrepared;

        public SnapshotTracker(
            string runId,
            int totalPairs,
            DateTimeOffset now,
            IReadOnlyList<EndpointRunPreparationRequest> requests)
        {
            _runId = runId;
            _totalPairs = totalPairs;
            _operations = new Dictionary<string, EndpointTracker>(StringComparer.Ordinal);
            foreach (var request in requests)
                Register(request, now);
        }

        public void Register(EndpointRunPreparationRequest request, DateTimeOffset now)
        {
            lock (_gate)
            {
                var key = OperationKey(request.OperationId);
                if (_operations.ContainsKey(key))
                    return;

                _operations[key] = NewTracker(
                    request.OperationId.Value,
                    request.EndpointId,
                    request.Side,
                    request.Roots.Count,
                    now);
            }
        }

        public void Update(EndpointPreparationProgress progress, bool isContentHashRequest)
        {
            lock (_gate)
            {
                var key = OperationKey(progress.OperationId);
                var existing = _operations.TryGetValue(key, out var current)
                    ? current
                    : NewTracker(
                        progress.OperationId.Value,
                        progress.EndpointId,
                        progress.Side,
                        rootCount: 0,
                        progress.UpdatedAt);
                var metadataBytesScanned = progress.BytesHashed;
                var metadataBytesExpected = progress.BytesDiscovered;
                var contentBytesExpected = progress.BytesDiscovered;

                _operations[key] = new EndpointTracker(
                    progress.OperationId.Value,
                    progress.EndpointId.Value,
                    progress.Side,
                    progress.Status,
                    existing.RootCount,
                    existing.ManifestCount,
                    isContentHashRequest ? existing.FilesDiscovered : progress.FilesDiscovered,
                    isContentHashRequest ? progress.FilesHashed : existing.ContentFilesHashed,
                    isContentHashRequest ? progress.BytesHashed : existing.ContentBytesHashed,
                    isContentHashRequest ? existing.BytesDiscovered : progress.BytesDiscovered,
                    isContentHashRequest ? existing.MetadataFilesScanned : progress.FilesDiscovered,
                    isContentHashRequest ? existing.MetadataBytesScanned : metadataBytesScanned,
                    isContentHashRequest
                        ? existing.MetadataFilesExpected
                        : existing.MetadataFilesExpected,
                    isContentHashRequest
                        ? existing.MetadataBytesExpected
                        : MaxKnown(existing.MetadataBytesExpected, metadataBytesExpected),
                    isContentHashRequest ? progress.FilesHashed : existing.ContentFilesHashed,
                    isContentHashRequest ? progress.BytesHashed : existing.ContentBytesHashed,
                    isContentHashRequest
                        ? MaxKnown(existing.ContentBytesExpected, contentBytesExpected)
                        : existing.ContentBytesExpected,
                    progress.UpdatedAt,
                    progress.Failure);
            }
        }

        public void Succeed(EndpointPreparationResult result, bool isContentHashRequest)
        {
            lock (_gate)
            {
                var key = OperationKey(result.OperationId);
                var existing = _operations.TryGetValue(key, out var current)
                    ? current
                    : NewTracker(
                        result.OperationId.Value,
                        result.EndpointId,
                        result.Side,
                        result.Manifests.Count,
                        result.Manifests.Count == 0
                            ? DateTimeOffset.UtcNow
                            : result.Manifests.Max(manifest => manifest.CompletedAt));
                var files = result.Manifests.Sum(manifest => manifest.FileCount);
                var bytes = result.Manifests.Sum(manifest => manifest.TotalBytes);
                _operations[key] = existing with
                {
                    Status = EndpointOperationStatus.Succeeded,
                    ManifestCount = result.Manifests.Count,
                    FilesDiscovered = isContentHashRequest ? existing.FilesDiscovered : files,
                    FilesHashed = isContentHashRequest ? files : existing.ContentFilesHashed,
                    BytesHashed = isContentHashRequest ? bytes : existing.ContentBytesHashed,
                    BytesDiscovered = isContentHashRequest ? existing.BytesDiscovered : bytes,
                    MetadataFilesScanned = isContentHashRequest ? existing.MetadataFilesScanned : files,
                    MetadataBytesScanned = isContentHashRequest ? existing.MetadataBytesScanned : bytes,
                    MetadataFilesExpected = isContentHashRequest ? existing.MetadataFilesExpected : files,
                    MetadataBytesExpected = isContentHashRequest ? existing.MetadataBytesExpected : bytes,
                    ContentFilesHashed = isContentHashRequest ? files : existing.ContentFilesHashed,
                    ContentBytesHashed = isContentHashRequest ? bytes : existing.ContentBytesHashed,
                    ContentBytesExpected = isContentHashRequest ? bytes : existing.ContentBytesExpected,
                    UpdatedAt = result.Manifests.Count == 0
                        ? existing.UpdatedAt
                        : result.Manifests.Max(manifest => manifest.CompletedAt),
                    Failure = null
                };
            }
        }

        public void Fail(
            EndpointOperationId operationId,
            EndpointIdentity endpointId,
            EndpointSide side,
            EndpointFailureClassification failure)
        {
            lock (_gate)
            {
                var key = OperationKey(operationId);
                var existing = _operations.TryGetValue(key, out var current)
                    ? current
                    : NewTracker(
                        operationId.Value,
                        endpointId,
                        side,
                        rootCount: 0,
                        DateTimeOffset.UtcNow);
                _operations[key] = existing with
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
                var endpoints = _operations.Values
                    .GroupBy(endpoint => EndpointKey(endpoint.EndpointId, endpoint.Side), StringComparer.Ordinal)
                    .Select(AggregateEndpoint)
                    .OrderBy(endpoint => endpoint.Side)
                    .ThenBy(endpoint => endpoint.EndpointId, StringComparer.Ordinal)
                    .ToArray();

                return new RunPreparationSnapshotDto(
                    _runId,
                    status,
                    _totalPairs,
                    _plansPrepared,
                    endpoints.Sum(endpoint => endpoint.ContentFilesHashed),
                    endpoints.Sum(endpoint => endpoint.ContentBytesHashed),
                    endpoints,
                    errorMessage,
                    endpoints.Sum(endpoint => endpoint.MetadataFilesScanned),
                    endpoints.Sum(endpoint => endpoint.MetadataBytesScanned),
                    SumKnown(endpoints.Select(endpoint => endpoint.MetadataFilesExpected)),
                    SumKnown(endpoints.Select(endpoint => endpoint.MetadataBytesExpected)),
                    endpoints.Sum(endpoint => endpoint.ContentFilesHashed),
                    endpoints.Sum(endpoint => endpoint.ContentBytesHashed),
                    SumKnown(endpoints.Select(endpoint => endpoint.ContentBytesExpected)));
            }
        }

        private static long? MaxKnown(long? existing, long? value) =>
            existing is null ? value : value is null ? existing : Math.Max(existing.Value, value.Value);

        private static long? SumKnown(IEnumerable<long?> values)
        {
            long sum = 0;
            var hasValue = false;
            foreach (var value in values)
            {
                if (value is null)
                    continue;

                sum += value.Value;
                hasValue = true;
            }

            return hasValue ? sum : null;
        }

        private static EndpointTracker NewTracker(
            string operationId,
            EndpointIdentity endpointId,
            EndpointSide side,
            int rootCount,
            DateTimeOffset updatedAt) =>
            new(
                operationId,
                endpointId.Value,
                side,
                EndpointOperationStatus.Queued,
                rootCount,
                ManifestCount: 0,
                FilesDiscovered: 0,
                FilesHashed: 0,
                BytesHashed: 0,
                BytesDiscovered: null,
                MetadataFilesScanned: 0,
                MetadataBytesScanned: 0,
                MetadataFilesExpected: null,
                MetadataBytesExpected: null,
                ContentFilesHashed: 0,
                ContentBytesHashed: 0,
                ContentBytesExpected: null,
                UpdatedAt: updatedAt,
                Failure: null);

        private static RunPreparationEndpointSnapshotDto AggregateEndpoint(IEnumerable<EndpointTracker> trackers)
        {
            var operations = trackers.ToArray();
            var first = operations[0];
            var metadataBytesExpected = SumKnown(operations.Select(operation => operation.MetadataBytesExpected));
            var metadataBytesScanned = operations.Sum(operation => operation.MetadataBytesScanned);
            var bytesDiscovered = metadataBytesExpected ?? (metadataBytesScanned > 0 ? metadataBytesScanned : (long?)null);
            var failure = operations.FirstOrDefault(operation => operation.Failure is not null)?.Failure;
            var contentBytesExpected = SumKnown(operations.Select(operation => operation.ContentBytesExpected));

            return new RunPreparationEndpointSnapshotDto(
                first.EndpointId,
                first.Side.ToString(),
                AggregateStatus(operations).ToString(),
                operations.Sum(operation => operation.RootCount),
                operations.Sum(operation => operation.ManifestCount),
                operations.Sum(operation => operation.FilesDiscovered),
                operations.Sum(operation => operation.FilesHashed),
                operations.Sum(operation => operation.BytesHashed),
                failure?.Kind.ToString(),
                failure?.Message,
                bytesDiscovered,
                operations.Sum(operation => operation.MetadataFilesScanned),
                metadataBytesScanned,
                SumKnown(operations.Select(operation => operation.MetadataFilesExpected)),
                metadataBytesExpected,
                operations.Sum(operation => operation.ContentFilesHashed),
                operations.Sum(operation => operation.ContentBytesHashed),
                contentBytesExpected);
        }

        private static EndpointOperationStatus AggregateStatus(IReadOnlyList<EndpointTracker> operations)
        {
            if (operations.Any(operation => operation.Status == EndpointOperationStatus.Failed))
                return EndpointOperationStatus.Failed;
            if (operations.Any(operation => operation.Status == EndpointOperationStatus.Rejected))
                return EndpointOperationStatus.Rejected;
            if (operations.Any(operation => operation.Status == EndpointOperationStatus.Cancelled))
                return EndpointOperationStatus.Cancelled;
            if (operations.Any(operation => operation.Status == EndpointOperationStatus.Running))
                return EndpointOperationStatus.Running;
            if (operations.Any(operation => operation.Status == EndpointOperationStatus.Queued))
                return EndpointOperationStatus.Queued;

            return EndpointOperationStatus.Succeeded;
        }

        private static string OperationKey(EndpointOperationId operationId) =>
            operationId.Value;

        private static string EndpointKey(string endpointId, EndpointSide side) =>
            $"{endpointId}\u001F{side}";
    }

    // Keeps endpoint tracker information together while run preparation director processes it.
    private sealed record EndpointTracker(
        string OperationId,
        string EndpointId,
        EndpointSide Side,
        EndpointOperationStatus Status,
        int RootCount,
        int ManifestCount,
        long FilesDiscovered,
        long FilesHashed,
        long BytesHashed,
        long? BytesDiscovered,
        long MetadataFilesScanned,
        long MetadataBytesScanned,
        long? MetadataFilesExpected,
        long? MetadataBytesExpected,
        long ContentFilesHashed,
        long ContentBytesHashed,
        long? ContentBytesExpected,
        DateTimeOffset UpdatedAt,
        EndpointFailureClassification? Failure);
}
