namespace AegisSync.Application;

public sealed record ProcessOutcome(
    EndpointResultStatus Status,
    string? RunId,
    string? ActionId,
    string? Message);

public sealed class EndpointService
{
    private static readonly TimeSpan HashProgressSampleInterval = TimeSpan.FromSeconds(1);

    private readonly IFileSystem _fs;
    private readonly IHashCalculator _hashCalculator;
    private readonly IReadyMarkerReader _markerReader;
    private readonly IEndpointResultWriter _resultWriter;
    private readonly IEndpointClaimEventLog _claimLog;
    private readonly IEndpointOperationRegistry _registry;
    private readonly IClock _clock;
    private readonly IReadyMarkerTrustService _trustService;

    public EndpointService(
        IFileSystem fs,
        IHashCalculator hashCalculator,
        IReadyMarkerReader markerReader,
        IEndpointResultWriter resultWriter,
        IEndpointClaimEventLog claimLog,
        IEndpointOperationRegistry registry,
        IClock clock,
        IReadyMarkerTrustService? trustService = null)
    {
        _fs = fs;
        _hashCalculator = hashCalculator;
        _markerReader = markerReader;
        _resultWriter = resultWriter;
        _claimLog = claimLog;
        _registry = registry;
        _clock = clock;
        _trustService = trustService ?? UnpairedReadyMarkerTrustService.Instance;
    }

    // Processes exactly one ready marker. Returns null when there is nothing to process
    // (SR-STAGE-004: staged payloads without a matching .ready.json are ignored).
    public async Task<ProcessOutcome?> ProcessOneAsync(
        string endpointJobsFolder,
        IPathAllowlist allowlist,
        CancellationToken cancellationToken = default)
    {
        var incoming = EndpointJobLayout.Incoming(endpointJobsFolder);
        if (!_fs.DirectoryExists(incoming)) return null;

        var markerFile = FindFirstMarker(incoming);
        if (markerFile is null) return null;

        ReadyMarker marker;
        try
        {
            marker = await _markerReader.ReadAsync(markerFile, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // M1: cancellation must propagate, not be misrecorded as a malformed marker.
            throw;
        }
        catch (Exception ex)
        {
            // Malformed marker — move out of the way and record a failure.
            return await RecordMalformedAsync(endpointJobsFolder, markerFile, ex, cancellationToken);
        }

        if (!EndpointJobLayout.IsSafeSegment(marker.RunId) ||
            !EndpointJobLayout.IsSafeSegment(marker.ActionId))
        {
            return await RecordMalformedAsync(endpointJobsFolder, markerFile,
                new InvalidDataException("Ready marker contains unsafe runId or actionId."),
                cancellationToken);
        }

        // SR-ENDPOINT-002: trusted-pair authorization happens before any local endpoint operation
        // beyond reading the marker itself.
        var trust = _trustService.Validate(marker);
        if (!trust.IsAuthorized)
        {
            return await RecordAuthorizationRejectionAsync(endpointJobsFolder, markerFile, marker,
                trust.Message ?? "Ready marker authorization failed.", cancellationToken);
        }

        // Claim by moving marker + per-claim log (if any) to working/.
        var working = EndpointJobLayout.Working(endpointJobsFolder);
        _fs.EnsureDirectory(working);
        var claimedPath = Path.Combine(working, Path.GetFileName(markerFile));
        _fs.Move(markerFile, claimedPath, overwrite: true);

        var incomingLogPath = Path.Combine(incoming,
            EndpointJobLayout.ClaimEventLogFileName(marker.RunId, marker.ActionId));
        var workingLogPath = Path.Combine(working,
            EndpointJobLayout.ClaimEventLogFileName(marker.RunId, marker.ActionId));
        if (_claimLog.Exists(incomingLogPath) && !_fs.FileExists(workingLogPath))
            _fs.Move(incomingLogPath, workingLogPath, overwrite: true);

        await _claimLog.AppendAsync(workingLogPath, Event(marker, EndpointEventKind.Claimed,
            "Marker claimed; moved to working/."), cancellationToken);

        using var _ = _registry.Register(new EndpointOperationInfo(
            marker.RunId, marker.ActionId, claimedPath, _clock.UtcNow));

        // SR-ENDPOINT-002: optional restricted-path policy happens BEFORE any destination I/O.
        if (!allowlist.IsAllowed(marker.FinalDestinationPath))
        {
            var policyMessage = allowlist.RestrictedModeEnabled
                ? $"Destination '{marker.FinalDestinationPath}' is outside the restricted path policy."
                : $"Destination '{marker.FinalDestinationPath}' is not a safe absolute path.";
            await _claimLog.AppendAsync(workingLogPath, Event(marker, EndpointEventKind.Failed,
                policyMessage), cancellationToken);
            await RecordRejectionAsync(endpointJobsFolder, marker, workingLogPath,
                policyMessage,
                cancellationToken);
            _fs.Delete(claimedPath);
            return new ProcessOutcome(EndpointResultStatus.Rejected, marker.RunId, marker.ActionId,
                allowlist.RestrictedModeEnabled ? "Destination outside restricted path policy." : "Unsafe destination path.");
        }

        var stagingRoot = MasterStagingService.ResolveStagingRoot(marker.FinalDestinationPath);
        var stagingAllowlist = new PathAllowlist([stagingRoot]);
        if (!stagingAllowlist.IsAllowed(marker.StagedPayloadPath))
        {
            await _claimLog.AppendAsync(workingLogPath, Event(marker, EndpointEventKind.Failed,
                $"Staged payload outside expected staging root '{stagingRoot}'."), cancellationToken);
            await RecordRejectionAsync(endpointJobsFolder, marker, workingLogPath,
                $"Staged payload '{marker.StagedPayloadPath}' is outside expected staging root '{stagingRoot}'.",
                cancellationToken);
            _fs.Delete(claimedPath);
            return new ProcessOutcome(EndpointResultStatus.Rejected, marker.RunId, marker.ActionId,
                "Staged payload outside expected staging root.");
        }

        // Staged payload must exist before we attempt to verify.
        if (!_fs.FileExists(marker.StagedPayloadPath))
        {
            await _claimLog.AppendAsync(workingLogPath, Event(marker, EndpointEventKind.Failed,
                "Staged payload referenced by marker was not found."), cancellationToken);
            await RecordFailureAsync(endpointJobsFolder, marker, "StagedPayloadMissing",
                expectedHash: marker.ExpectedChecksum, actualHash: null,
                actualSize: null, message: "Staged payload referenced by marker was not found.",
                workingLogPath: workingLogPath,
                movePayload: false, cancellationToken);
            _fs.Delete(claimedPath);
            return new ProcessOutcome(EndpointResultStatus.Failed, marker.RunId, marker.ActionId,
                "Staged payload missing.");
        }

        // SR-ENDPOINT-004: revalidate destination preconditions before finalization.
        var precondition = CheckDestinationPrecondition(marker);
        if (precondition is not null)
        {
            await _claimLog.AppendAsync(workingLogPath, Event(marker, EndpointEventKind.Failed,
                precondition), cancellationToken);
            await RecordFailureAsync(endpointJobsFolder, marker, "DestinationPreconditionFailed",
                expectedHash: marker.ExpectedChecksum, actualHash: null,
                actualSize: null, message: precondition,
                workingLogPath: workingLogPath,
                movePayload: false, cancellationToken);
            _fs.Delete(claimedPath);
            return new ProcessOutcome(EndpointResultStatus.Failed, marker.RunId, marker.ActionId, precondition);
        }

        // Hash the staged payload locally (SR-VERIFY-003).
        var actualSize = _fs.TryGetMetadata(marker.StagedPayloadPath)?.SizeBytes;
        if (actualSize != marker.ExpectedSizeBytes)
        {
            await _claimLog.AppendAsync(workingLogPath, Event(marker, EndpointEventKind.VerifyFailed,
                $"Staged payload size {actualSize} did not match expected {marker.ExpectedSizeBytes}."),
                cancellationToken);
            await RecordFailureAsync(endpointJobsFolder, marker, "EndpointSizeMismatch",
                expectedHash: marker.ExpectedChecksum,
                actualHash: null,
                actualSize: actualSize,
                message: $"Staged payload size did not match expected size {marker.ExpectedSizeBytes}.",
                workingLogPath: workingLogPath,
                movePayload: true, cancellationToken);
            _fs.Delete(claimedPath);
            return new ProcessOutcome(EndpointResultStatus.Failed, marker.RunId, marker.ActionId,
                "Size mismatch.");
        }

        await _claimLog.AppendAsync(workingLogPath, Event(marker, EndpointEventKind.HashingStarted,
            "Hashing staged payload."), cancellationToken);
        var hashOutcome = await HashWithProgressAsync(marker, workingLogPath, cancellationToken);
        await _claimLog.AppendAsync(workingLogPath, Event(marker, EndpointEventKind.HashingCompleted,
            $"hash={hashOutcome.Hash}, status={hashOutcome.Status}"), cancellationToken);

        if (hashOutcome.Status != FileStatus.Ok ||
            !string.Equals(hashOutcome.Hash, marker.ExpectedChecksum, StringComparison.OrdinalIgnoreCase))
        {
            await _claimLog.AppendAsync(workingLogPath, Event(marker, EndpointEventKind.VerifyFailed,
                hashOutcome.Status != FileStatus.Ok
                    ? "Staged payload unstable during hash."
                    : "Endpoint-local hash did not match expected."), cancellationToken);
            await RecordFailureAsync(endpointJobsFolder, marker, "EndpointHashMismatch",
                expectedHash: marker.ExpectedChecksum,
                actualHash: hashOutcome.Hash,
                actualSize: actualSize,
                message: hashOutcome.Status != FileStatus.Ok
                    ? "Staged payload unstable during hash."
                    : "Endpoint-local hash did not match expected.",
                workingLogPath: workingLogPath,
                movePayload: true, cancellationToken);
            _fs.Delete(claimedPath);
            return new ProcessOutcome(EndpointResultStatus.Failed, marker.RunId, marker.ActionId,
                "Hash mismatch.");
        }

        await _claimLog.AppendAsync(workingLogPath, Event(marker, EndpointEventKind.VerifySucceeded,
            "Endpoint-local hash matches expected."), cancellationToken);

        // All checks pass — finalize.
        await _claimLog.AppendAsync(workingLogPath, Event(marker, EndpointEventKind.FinalizationStarted,
            $"Finalizing to {marker.FinalDestinationPath}."), cancellationToken);
        _fs.EnsureDirectoryFor(marker.FinalDestinationPath);
        var overwrite = marker.FinalizationMode == FinalizationMode.Overwrite;
        _fs.Move(marker.StagedPayloadPath, marker.FinalDestinationPath, overwrite);
        await _claimLog.AppendAsync(workingLogPath, Event(marker, EndpointEventKind.Finalized,
            "Finalized."), cancellationToken);

        await RecordSuccessAsync(endpointJobsFolder, marker, workingLogPath, hashOutcome.Hash, actualSize, cancellationToken);
        _fs.Delete(claimedPath);

        return new ProcessOutcome(EndpointResultStatus.Succeeded, marker.RunId, marker.ActionId,
            "Finalized.");
    }

    private async Task<HashOutcome> HashWithProgressAsync(
        ReadyMarker marker,
        string workingLogPath,
        CancellationToken cancellationToken)
    {
        var progress = new LatestHashProgress();
        var hashTask = _hashCalculator.ComputeAsync(marker.StagedPayloadPath, cancellationToken, progress);

        while (true)
        {
            var completed = await Task.WhenAny(hashTask, Task.Delay(HashProgressSampleInterval, cancellationToken));
            if (progress.TryGetChanged(out var sample))
                await EmitHashProgressAsync(marker, workingLogPath, sample, cancellationToken);

            if (completed == hashTask)
                return await hashTask;

            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private Task EmitHashProgressAsync(
        ReadyMarker marker,
        string workingLogPath,
        HashProgress sample,
        CancellationToken cancellationToken)
    {
        if (sample.BytesHashed <= 0)
            return Task.CompletedTask;

        var totalBytes = sample.TotalBytes ?? marker.ExpectedSizeBytes;
        return _claimLog.AppendAsync(
            workingLogPath,
            Event(
                marker,
                EndpointEventKind.HashingProgress,
                $"Hash progress: {FormatBytes(sample.BytesHashed)} of {FormatBytes(totalBytes)} checked.",
                new Dictionary<string, string>
                {
                    ["bytesHashed"] = sample.BytesHashed.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["totalBytes"] = totalBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)
                }),
            cancellationToken);
    }

    private EndpointClaimEvent Event(
        ReadyMarker marker,
        EndpointEventKind kind,
        string message,
        IReadOnlyDictionary<string, string>? details = null) =>
        new()
        {
            RunId = marker.RunId,
            ActionId = marker.ActionId,
            Timestamp = _clock.UtcNow,
            Kind = kind,
            Message = message,
            Details = details
        };

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes:N0} {units[unit]}"
            : $"{value:N1} {units[unit]}";
    }

    private sealed class LatestHashProgress : IProgress<HashProgress>
    {
        private readonly object _gate = new();
        private HashProgress? _latest;
        private long _lastReportedBytes;

        public void Report(HashProgress value)
        {
            lock (_gate)
            {
                _latest = value;
            }
        }

        public bool TryGetChanged(out HashProgress sample)
        {
            lock (_gate)
            {
                if (_latest is { } latest && latest.BytesHashed > _lastReportedBytes)
                {
                    _lastReportedBytes = latest.BytesHashed;
                    sample = latest;
                    return true;
                }
            }

            sample = new HashProgress(0, null);
            return false;
        }
    }

    private string? CheckDestinationPrecondition(ReadyMarker marker)
    {
        var destExists = _fs.FileExists(marker.FinalDestinationPath);
        if (marker.FinalizationMode == FinalizationMode.CreateNew && destExists)
            return "Final destination already exists and marker requested CreateNew.";
        if (marker.FinalizationMode == FinalizationMode.Overwrite)
        {
            var meta = _fs.TryGetMetadata(marker.FinalDestinationPath);
            if (meta is null)
                return "Final destination is missing and marker requested Overwrite.";
            if (marker.ExpectedDestinationSizeBytes is { } expectedSize && expectedSize != meta.SizeBytes)
                return "Final destination changed since planning (size differs).";
            if (marker.ExpectedDestinationLastModifiedUtc is { } expectedMtime &&
                expectedMtime != meta.LastModifiedUtc)
                return "Final destination changed since planning (mtime differs).";
        }
        return null;
    }

    private string? FindFirstMarker(string incomingDir)
    {
        // Only *.ready.json — temp files (*.ready.json.tmp) are filtered by the pattern.
        foreach (var path in _fs.EnumerateFiles(incomingDir, "*.ready.json"))
        {
            if (path.EndsWith(".ready.json", StringComparison.Ordinal))
                return path;
        }
        return null;
    }

    private async Task RecordSuccessAsync(string jobsRoot, ReadyMarker marker,
        string workingLogPath, string? actualHash, long? actualSize, CancellationToken ct)
    {
        var result = new EndpointResult
        {
            RunId = marker.RunId,
            ActionId = marker.ActionId,
            Status = EndpointResultStatus.Succeeded,
            CompletedAt = _clock.UtcNow,
            ExpectedChecksum = marker.ExpectedChecksum,
            ActualChecksum = actualHash,
            FinalSizeBytes = actualSize,
            Message = "Finalized."
        };
        var path = EndpointJobLayout.CompletedResultPath(jobsRoot, marker.RunId, marker.ActionId);
        _fs.EnsureDirectoryFor(path);
        await _resultWriter.WriteResultAsync(result, path, ct);

        MoveClaimLogIfPresent(workingLogPath,
            EndpointJobLayout.Completed(jobsRoot, marker.RunId, marker.ActionId),
            marker.RunId, marker.ActionId);
    }

    private async Task RecordRejectionAsync(string jobsRoot, ReadyMarker marker,
        string workingLogPath, string message, CancellationToken ct)
    {
        var failure = new EndpointFailure
        {
            RunId = marker.RunId,
            ActionId = marker.ActionId,
            FailureStage = "EndpointPolicyRejected",
            RecordedAt = _clock.UtcNow,
            Message = message,
            FinalDestinationPath = marker.FinalDestinationPath,
            ExpectedChecksum = marker.ExpectedChecksum,
            ExpectedSizeBytes = marker.ExpectedSizeBytes
        };
        var path = EndpointJobLayout.FailedFailurePath(jobsRoot, marker.RunId, marker.ActionId);
        _fs.EnsureDirectoryFor(path);
        await _resultWriter.WriteFailureAsync(failure, path, ct);

        MoveClaimLogIfPresent(workingLogPath,
            EndpointJobLayout.Failed(jobsRoot, marker.RunId, marker.ActionId),
            marker.RunId, marker.ActionId);
    }

    private async Task<ProcessOutcome> RecordAuthorizationRejectionAsync(
        string jobsRoot,
        string markerPath,
        ReadyMarker marker,
        string message,
        CancellationToken ct)
    {
        var failure = new EndpointFailure
        {
            RunId = marker.RunId,
            ActionId = marker.ActionId,
            FailureStage = "EndpointAuthorizationFailed",
            RecordedAt = _clock.UtcNow,
            Message = message,
            FinalDestinationPath = marker.FinalDestinationPath,
            ExpectedChecksum = marker.ExpectedChecksum,
            ExpectedSizeBytes = marker.ExpectedSizeBytes
        };

        var failureDir = EndpointJobLayout.Failed(jobsRoot, marker.RunId, marker.ActionId);
        _fs.EnsureDirectory(failureDir);
        await _resultWriter.WriteFailureAsync(failure, Path.Combine(failureDir, "failure.json"), ct);

        try
        {
            _fs.Move(markerPath, Path.Combine(failureDir, "marker.rejected.json"), overwrite: true);
        }
        catch
        {
            try { _fs.Delete(markerPath); } catch { /* best-effort */ }
        }

        return new ProcessOutcome(EndpointResultStatus.Rejected, marker.RunId, marker.ActionId, message);
    }

    private async Task RecordFailureAsync(
        string jobsRoot, ReadyMarker marker, string stage,
        string? expectedHash, string? actualHash,
        long? actualSize, string message,
        string workingLogPath,
        bool movePayload, CancellationToken ct)
    {
        var failure = new EndpointFailure
        {
            RunId = marker.RunId,
            ActionId = marker.ActionId,
            FailureStage = stage,
            RecordedAt = _clock.UtcNow,
            ExpectedChecksum = expectedHash,
            ActualChecksum = actualHash,
            ExpectedSizeBytes = marker.ExpectedSizeBytes,
            ActualSizeBytes = actualSize,
            Message = message,
            FinalDestinationPath = marker.FinalDestinationPath
        };
        var failurePath = EndpointJobLayout.FailedFailurePath(jobsRoot, marker.RunId, marker.ActionId);
        _fs.EnsureDirectoryFor(failurePath);
        await _resultWriter.WriteFailureAsync(failure, failurePath, ct);

        if (movePayload && _fs.FileExists(marker.StagedPayloadPath))
        {
            var failedPayloadPath = EndpointJobLayout.FailedPayloadPath(jobsRoot, marker.RunId, marker.ActionId);
            _fs.EnsureDirectoryFor(failedPayloadPath);
            _fs.Move(marker.StagedPayloadPath, failedPayloadPath, overwrite: true);
        }

        MoveClaimLogIfPresent(workingLogPath,
            EndpointJobLayout.Failed(jobsRoot, marker.RunId, marker.ActionId),
            marker.RunId, marker.ActionId);
    }

    private void MoveClaimLogIfPresent(string workingLogPath, string targetDir, string runId, string actionId)
    {
        if (!_claimLog.Exists(workingLogPath)) return;
        _fs.EnsureDirectory(targetDir);
        var targetPath = Path.Combine(targetDir, EndpointJobLayout.ClaimEventLogFileName(runId, actionId));
        try { _fs.Move(workingLogPath, targetPath, overwrite: true); }
        catch { /* best-effort: the failure/abandoned record is the durable forensic source */ }
    }

    private async Task<ProcessOutcome> RecordMalformedAsync(string jobsRoot, string markerPath, Exception ex,
        CancellationToken ct)
    {
        // M3+L7: preserve the original marker so an operator can inspect what was malformed,
        // and derive run/action ids from the canonical filename instead of stripping just .json.
        var fileName = Path.GetFileName(markerPath);
        var (runId, actionId) = ParseRunAndActionId(fileName);

        var failure = new EndpointFailure
        {
            RunId = runId,
            ActionId = actionId,
            FailureStage = "MalformedMarker",
            RecordedAt = _clock.UtcNow,
            Message = ex.Message
        };

        // Land both the failure record AND the original marker bytes under
        // <endpoint-jobs>/failed/_malformed/<derived-id>/.
        var safeActionId = EndpointJobLayout.IsSafeSegment(actionId) ? actionId : "_unknown";
        var failureDir = EndpointJobLayout.Failed(jobsRoot, "_malformed", safeActionId);
        _fs.EnsureDirectory(failureDir);
        await _resultWriter.WriteFailureAsync(failure, Path.Combine(failureDir, "failure.json"), ct);

        var preservedMarker = Path.Combine(failureDir, "marker.malformed.json");
        try { _fs.Move(markerPath, preservedMarker, overwrite: true); }
        catch
        {
            // If the move fails (e.g. permissions), fall back to deletion so the bad marker
            // is not re-attempted on every run. Failure metadata remains.
            try { _fs.Delete(markerPath); } catch { /* best-effort */ }
        }

        return new ProcessOutcome(EndpointResultStatus.Failed, null, actionId, ex.Message);
    }

    // Parses runId and actionId out of a canonical marker filename like
    // "<runId>.<actionId>.ready.json". Falls back to ("_unknown", filename-stem) on mismatch.
    public static (string RunId, string ActionId) ParseRunAndActionId(string markerFileName)
    {
        const string suffix = ".ready.json";
        if (markerFileName.EndsWith(suffix, StringComparison.Ordinal))
        {
            var stem = markerFileName[..^suffix.Length];
            var lastDot = stem.LastIndexOf('.');
            if (lastDot > 0 && lastDot < stem.Length - 1)
            {
                return (stem[..lastDot], stem[(lastDot + 1)..]);
            }
            return ("_unknown", stem);
        }
        return ("_unknown", Path.GetFileNameWithoutExtension(markerFileName));
    }
}
