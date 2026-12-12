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
            Summary = BuildSummary(pairReports),
            Pairs = pairReports
        };
    }

    private async Task<EndpointPreparationResult> RunEndpointHashAsync(
        EndpointRunPreparationRequest request,
        IProgress<DeepVerificationProgress>? progress,
        CancellationToken cancellationToken)
    {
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
                        ToDeepVerificationSide(value.Side)))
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
            BuildEndpointRequest(runId, phase, ManagedEndpointRoles.SourceId, EndpointSide.Left,
                selectedPairs, scratch, hashPathsByPairId),
            BuildEndpointRequest(runId, phase, ManagedEndpointRoles.DestinationId, EndpointSide.Right,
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

    private static DeepVerificationPairReport VerifyPair(
        FolderPair pair,
        ManifestDocument left,
        ManifestDocument right)
    {
        var entries = new List<DeepVerificationEntry>(left.Errors.Count + right.Errors.Count);
        entries.AddRange(left.Errors.Select(error => ErrorEntry(error.RelativePath, DeepVerificationSide.Left, error.Error)));
        entries.AddRange(right.Errors.Select(error => ErrorEntry(error.RelativePath, DeepVerificationSide.Right, error.Error)));
        var errorPaths = entries
            .Where(entry => entry.Status == DeepVerificationStatus.Error)
            .Select(entry => RelativeFilePath.Parse(entry.RelativePath))
            .ToHashSet(StringComparerAdapter.Instance);

        var leftFiles = left.Entries.ToDictionary(entry => entry.RelativePath, StringComparerAdapter.Instance);
        var rightFiles = right.Entries.ToDictionary(entry => entry.RelativePath, StringComparerAdapter.Instance);
        var paths = leftFiles.Keys
            .Concat(rightFiles.Keys)
            .Distinct(StringComparerAdapter.Instance)
            .Where(path => !errorPaths.Contains(path))
            .OrderBy(path => path.Value, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var path in paths)
        {
            var hasLeft = leftFiles.TryGetValue(path, out var l);
            var hasRight = rightFiles.TryGetValue(path, out var r);
            entries.Add((hasLeft, hasRight) switch
            {
                (true, true) => ComparePair(path, l!, r!),
                (true, false) => OnlyIn(path, l!, DeepVerificationStatus.OnlyInLeft),
                (false, true) => OnlyIn(path, r!, DeepVerificationStatus.OnlyInRight),
                _ => throw new InvalidOperationException("Deep verification path set contained no side.")
            });
        }

        entries = entries.OrderBy(entry => entry.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Status)
            .ThenBy(entry => entry.Side)
            .ToList();

        return new DeepVerificationPairReport
        {
            PairId = pair.Id,
            DisplayName = pair.DisplayName,
            LeftRoot = pair.LeftPath,
            RightRoot = pair.RightPath,
            Summary = BuildSummary(entries),
            Entries = entries
        };
    }

    private static DeepVerificationEntry ComparePair(
        RelativeFilePath path,
        ManifestFileEntry left,
        ManifestFileEntry right)
    {
        if (left.Status == FileStatus.Unstable || right.Status == FileStatus.Unstable)
        {
            return Entry(path, DeepVerificationStatus.Unstable, left, right,
                "At least one side changed while it was being hashed.");
        }

        var sameSize = left.SizeBytes == right.SizeBytes;
        if (!sameSize)
            return Entry(path, DeepVerificationStatus.Mismatched, left, right, "File sizes differ.");

        var sameChecksum = !string.IsNullOrEmpty(left.Checksum)
            && !string.IsNullOrEmpty(right.Checksum)
            && string.Equals(left.Checksum, right.Checksum, StringComparison.OrdinalIgnoreCase);

        if (sameChecksum)
            return Entry(path, DeepVerificationStatus.Matched, left, right, "Checksums match.");

        return Entry(path, DeepVerificationStatus.Mismatched, left, right, "Checksums differ.");
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> SelectEqualSizeCounterpartPaths(
        IReadOnlyList<FolderPair> pairs,
        IReadOnlyDictionary<ManifestKey, ManifestDocument> manifests)
    {
        var selected = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var pair in pairs)
        {
            var left = RequireManifest(manifests, pair.Id, EndpointSide.Left);
            var right = RequireManifest(manifests, pair.Id, EndpointSide.Right);
            var leftFiles = left.Entries.ToDictionary(entry => entry.RelativePath, StringComparerAdapter.Instance);
            var rightFiles = right.Entries.ToDictionary(entry => entry.RelativePath, StringComparerAdapter.Instance);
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

    private static DeepVerificationEntry OnlyIn(
        RelativeFilePath path,
        ManifestFileEntry file,
        DeepVerificationStatus status)
    {
        var side = status == DeepVerificationStatus.OnlyInLeft
            ? DeepVerificationSide.Left
            : DeepVerificationSide.Right;

        return new DeepVerificationEntry
        {
            RelativePath = path.Value,
            Status = status,
            Side = side,
            LeftSizeBytes = side == DeepVerificationSide.Left ? file.SizeBytes : null,
            RightSizeBytes = side == DeepVerificationSide.Right ? file.SizeBytes : null,
            LeftLastModifiedUtc = side == DeepVerificationSide.Left ? file.LastModifiedUtc : null,
            RightLastModifiedUtc = side == DeepVerificationSide.Right ? file.LastModifiedUtc : null,
            LeftChecksum = side == DeepVerificationSide.Left ? file.Checksum : null,
            RightChecksum = side == DeepVerificationSide.Right ? file.Checksum : null,
            ChecksumAlgorithm = file.ChecksumAlgorithm,
            Message = side == DeepVerificationSide.Left
                ? "File exists only on the left side."
                : "File exists only on the right side."
        };
    }

    private static DeepVerificationEntry Entry(
        RelativeFilePath path,
        DeepVerificationStatus status,
        ManifestFileEntry left,
        ManifestFileEntry right,
        string message) => new()
        {
            RelativePath = path.Value,
            Status = status,
            Side = DeepVerificationSide.Both,
            LeftSizeBytes = left.SizeBytes,
            RightSizeBytes = right.SizeBytes,
            LeftLastModifiedUtc = left.LastModifiedUtc,
            RightLastModifiedUtc = right.LastModifiedUtc,
            LeftChecksum = left.Checksum,
            RightChecksum = right.Checksum,
            ChecksumAlgorithm = left.ChecksumAlgorithm == right.ChecksumAlgorithm
                ? left.ChecksumAlgorithm
                : $"{left.ChecksumAlgorithm}/{right.ChecksumAlgorithm}",
            Message = message
        };

    private static DeepVerificationEntry ErrorEntry(
        RelativeFilePath path,
        DeepVerificationSide side,
        string? message) => new()
        {
            RelativePath = path.Value,
            Status = DeepVerificationStatus.Error,
            Side = side,
            Message = string.IsNullOrWhiteSpace(message) ? "Unable to read or hash file." : message
        };

    private static DeepVerificationSummary BuildSummary(IReadOnlyCollection<DeepVerificationPairReport> pairs)
    {
        var summaries = pairs.Select(p => p.Summary).ToArray();
        return new DeepVerificationSummary
        {
            PairCount = pairs.Count,
            Matched = summaries.Sum(s => s.Matched),
            Mismatched = summaries.Sum(s => s.Mismatched),
            OnlyInLeft = summaries.Sum(s => s.OnlyInLeft),
            OnlyInRight = summaries.Sum(s => s.OnlyInRight),
            Unstable = summaries.Sum(s => s.Unstable),
            Errors = summaries.Sum(s => s.Errors)
        };
    }

    private static DeepVerificationSummary BuildSummary(IReadOnlyCollection<DeepVerificationEntry> entries) => new()
    {
        PairCount = 1,
        Matched = entries.Count(e => e.Status == DeepVerificationStatus.Matched),
        Mismatched = entries.Count(e => e.Status == DeepVerificationStatus.Mismatched),
        OnlyInLeft = entries.Count(e => e.Status == DeepVerificationStatus.OnlyInLeft),
        OnlyInRight = entries.Count(e => e.Status == DeepVerificationStatus.OnlyInRight),
        Unstable = entries.Count(e => e.Status == DeepVerificationStatus.Unstable),
        Errors = entries.Count(e => e.Status == DeepVerificationStatus.Error)
    };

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

    // Compares path keys using the case-insensitive semantics expected by verification.
    private sealed class StringComparerAdapter : IEqualityComparer<RelativeFilePath>
    {
        public static StringComparerAdapter Instance { get; } = new();

        public bool Equals(RelativeFilePath? x, RelativeFilePath? y) => x?.Equals(y) ?? y is null;
        public int GetHashCode(RelativeFilePath obj) => obj.GetHashCode();
    }
}
