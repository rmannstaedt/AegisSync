namespace AegisSync.Application;

// Coordinates endpoint-local manifest and hash work for deep verification without modifying payloads.
public sealed class EndpointDeepVerificationService
{
    private readonly IEndpointRunPreparationWorker _endpointWorker;
    private readonly IEndpointManifestImporter _manifestImporter;
    private readonly IManifestReader _manifestReader;
    private readonly IClock _clock;

    public EndpointDeepVerificationService(
        IEndpointRunPreparationWorker endpointWorker,
        IEndpointManifestImporter manifestImporter,
        IManifestReader manifestReader,
        IClock clock)
    {
        _endpointWorker = endpointWorker;
        _manifestImporter = manifestImporter;
        _manifestReader = manifestReader;
        _clock = clock;
    }

    public async Task<DeepVerificationReport> VerifyAsync(
        SyncProfile profile,
        WizardWorkspaceOptions workspace,
        string? runId = null,
        CancellationToken cancellationToken = default,
        IProgress<DeepVerificationProgress>? progress = null)
    {
        var pairs = profile.FolderPairs
            .Where(pair => pair.IsEnabled)
            .ToArray();
        if (pairs.Any(pair => !ManagedEndpointRoles.MatchesConfiguredPair(pair)))
            throw new WizardEngineValidationException(
                "unsupported-endpoint-assignment", "Deep verification requires FIREBIRD on the left and AEGIS on the right.");

        var effectiveRunId = string.IsNullOrWhiteSpace(runId)
            ? Guid.NewGuid().ToString("N")
            : runId;

        var scratch = workspace.ResolveScratchFolder();
        var endpointRequests = BuildEndpointRequests(effectiveRunId, "metadata", pairs, scratch, hashPathsByPairId: null);
        var endpointResults = await Task.WhenAll(endpointRequests.Select(request =>
            RunEndpointHashAsync(request with { WizardTaskId = runId }, progress, cancellationToken)));
        var manifests = new Dictionary<ManifestKey, ManifestDocument>(
            await ImportAndReadManifestsAsync(endpointResults, cancellationToken));
        var hashPathsByPairId = SelectEqualSizeCounterpartPaths(pairs, manifests);
        if (hashPathsByPairId.Count > 0)
        {
            var hashRequests = BuildEndpointRequests(effectiveRunId, "hash", pairs, scratch, hashPathsByPairId);
            var hashResults = await Task.WhenAll(hashRequests.Select(request =>
                RunEndpointHashAsync(request with { WizardTaskId = runId }, progress, cancellationToken)));
            foreach (var manifest in await ImportAndReadManifestsAsync(hashResults, cancellationToken))
                manifests[manifest.Key] = manifest.Value;
        }

        var pairReports = pairs
            .Select(pair => VerifyPair(pair, RequireManifest(manifests, pair.Id, EndpointSide.Left),
                RequireManifest(manifests, pair.Id, EndpointSide.Right)))
            .ToArray();

        return new DeepVerificationReport
        {
            RunId = effectiveRunId,
            GeneratedAt = _clock.UtcNow,
            ProfileId = string.IsNullOrWhiteSpace(profile.Id) ? null : profile.Id,
            ProfileName = string.IsNullOrWhiteSpace(profile.Name) ? null : profile.Name,
            Summary = DeepVerificationReportBuilder.BuildSummary(pairReports),
            Pairs = pairReports
        };
    }

    private async Task<EndpointPreparationResult> RunEndpointHashAsync(
        EndpointRunPreparationRequest request,
        IProgress<DeepVerificationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var pairsByOperation = request.Roots
            .Select((root, index) => (Operation: PreparationRootOperation.For(request.OperationId, index), root.FolderPairId))
            .ToDictionary(item => item.Operation, item => item.FolderPairId);
        var endpointProgress = new ActionProgress<EndpointPreparationProgress>(value =>
        {
            var pairLabel = $"{value.EndpointId.Value} endpoint";
            progress?.Report(new DeepVerificationProgress(
                pairLabel,
                ToDeepVerificationSide(value.Side),
                (int)Math.Min(value.FilesHashed, int.MaxValue),
                value.Failure is null ? 0 : 1,
                value.BytesHashed,
                value.CurrentPath,
                value.BytesDiscovered,
                (int?)Math.Min(value.FilesDiscovered, int.MaxValue),
                value.Activities?
                    .Select(activity => new DeepVerificationActivity(
                        activity.RelativePath,
                        activity.State,
                        $"[{pairLabel} {value.Side.ToString().ToLowerInvariant()}] {activity.Message}",
                        activity.Timestamp,
                        ToDeepVerificationSide(value.Side),
                        pairsByOperation.GetValueOrDefault(activity.OperationId)))
                    .ToArray()));
        });

        var result = await _endpointWorker.PrepareAsync(
            request,
            endpointProgress,
            cancellationToken);
        if (result.Status == EndpointOperationStatus.Succeeded)
            return result;

        var failure = result.Failure ?? new EndpointFailureClassification(
            EndpointFailureKind.EndpointReturnedError,
            $"Endpoint '{request.EndpointId.Value}' did not complete deep verification hashing.");
        throw new RunPreparationException(failure);
    }

    private async Task<IReadOnlyDictionary<ManifestKey, ManifestDocument>> ImportAndReadManifestsAsync(
        IReadOnlyList<EndpointPreparationResult> endpointResults,
        CancellationToken cancellationToken)
    {
        var manifests = new Dictionary<ManifestKey, ManifestDocument>();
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

                manifests[new ManifestKey(imported.FolderPairId, imported.Side)] =
                    await _manifestReader.ReadAsync(imported.ImportedManifestPath, cancellationToken);
            }
        }

        return manifests;
    }

    private static ManifestDocument RequireManifest(
        IReadOnlyDictionary<ManifestKey, ManifestDocument> manifests,
        string folderPairId,
        EndpointSide side)
    {
        if (manifests.TryGetValue(new ManifestKey(folderPairId, side), out var manifest))
            return manifest;

        throw new RunPreparationException(
            new EndpointFailureClassification(
                EndpointFailureKind.InvalidOrUntrustedResponse,
                $"Endpoint deep verification did not produce a {side.ToString().ToLowerInvariant()} manifest for folder pair '{folderPairId}'."));
    }

    private IReadOnlyList<EndpointRunPreparationRequest> BuildEndpointRequests(
        string runId,
        string phase,
        IReadOnlyList<FolderPair> pairs,
        string scratch,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? hashPathsByPairId)
    {
        var selectedPairs = hashPathsByPairId is null
            ? pairs
            : pairs.Where(pair => hashPathsByPairId.TryGetValue(pair.Id, out var paths) && paths.Count > 0).ToArray();
        if (selectedPairs.Count == 0)
            return [];

        return
        [
            BuildEndpointRequest(runId, phase, ManagedEndpointRoles.LeftId, EndpointSide.Left,
                selectedPairs, scratch, hashPathsByPairId),
            BuildEndpointRequest(runId, phase, ManagedEndpointRoles.RightId, EndpointSide.Right,
                selectedPairs, scratch, hashPathsByPairId)
        ];
    }

    private EndpointRunPreparationRequest BuildEndpointRequest(
        string runId,
        string phase,
        string endpointId,
        EndpointSide side,
        IEnumerable<FolderPair> pairs,
        string scratch,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? hashPathsByPairId)
    {
        var operationId = EndpointOperationId.Parse(
            $"deep-{Safe(runId)}-{Safe(phase)}-{Safe(endpointId)}-{side.ToString().ToLowerInvariant()}");
        var identity = EndpointIdentity.Parse(endpointId);
        var roots = pairs
            .Select(pair => new EndpointPreparationRoot(
                pair.Id,
                side == EndpointSide.Left ? pair.LeftPath : pair.RightPath,
                BuildEndpointManifestPath(scratch, runId, endpointId, side, pair.Id),
                AllowMissingAsEmpty: side == EndpointSide.Right,
                HashRelativePaths: hashPathsByPairId is not null ? hashPathsByPairId[pair.Id] : null))
            .ToArray();

        return new EndpointRunPreparationRequest(
            operationId,
            identity,
            side,
            roots,
            Hash: false);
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

    private static DeepVerificationPairReport VerifyPair(FolderPair pair, ManifestDocument left, ManifestDocument right) =>
        DeepVerificationReportBuilder.BuildPair(
            pair,
            left.Entries.ToDictionary(entry => entry.RelativePath),
            right.Entries.ToDictionary(entry => entry.RelativePath),
            left.Errors.Select(error => DeepVerificationReportBuilder.ErrorEntry(error.RelativePath, DeepVerificationSide.Left, error.Error))
                .Concat(right.Errors.Select(error =>
                    DeepVerificationReportBuilder.ErrorEntry(error.RelativePath, DeepVerificationSide.Right, error.Error))));

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> SelectEqualSizeCounterpartPaths(
        IReadOnlyList<FolderPair> pairs,
        IReadOnlyDictionary<ManifestKey, ManifestDocument> manifests)
    {
        var selected = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var pair in pairs)
        {
            var left = RequireManifest(manifests, pair.Id, EndpointSide.Left);
            var right = RequireManifest(manifests, pair.Id, EndpointSide.Right);
            var leftFiles = left.Entries.ToDictionary(entry => entry.RelativePath);
            var rightFiles = right.Entries.ToDictionary(entry => entry.RelativePath);
            var paths = leftFiles
                .Where(item =>
                    rightFiles.TryGetValue(item.Key, out var rightFile) &&
                    item.Value.SizeBytes == rightFile.SizeBytes)
                .Select(item => item.Key.Value)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (paths.Length > 0)
                selected[pair.Id] = paths;
        }

        return selected;
    }

    private static DeepVerificationSide ToDeepVerificationSide(EndpointSide side) =>
        side == EndpointSide.Left ? DeepVerificationSide.Left : DeepVerificationSide.Right;

    private static string Safe(string value)
    {
        var safe = string.IsNullOrWhiteSpace(value) ? "item" : value.Trim();
        foreach (var ch in Path.GetInvalidFileNameChars())
            safe = safe.Replace(ch, '_');
        safe = safe.Replace(Path.DirectorySeparatorChar, '_').Replace(Path.AltDirectorySeparatorChar, '_');
        return safe.Length <= 48 ? safe : safe[..48];
    }

    // Identifies manifest so records and observations can be matched.
    private sealed record ManifestKey(string FolderPairId, EndpointSide Side);

    // Invokes the workflow's progress callback inline so observations stay ordered with the work.
    private sealed class ActionProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
