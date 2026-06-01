namespace AegisSync.Application;

// Phase 7: endpoint-host startup recovery. Walks incoming/ + working/ once and applies the
// decision table in docs/AegisSync-ResumeRecoveryDesign.md §5:
//
//   - incoming/<id>.ready.json (no payload requirement)        → leave queued
//   - incoming/<id>.aegissync-part (no marker)                  → abandon: PayloadWithoutReadyMarker
//   - working/<id>.ready.json + payload + log + IsActive=true  → leave; live operation owns it
//   - working/<id>.ready.json + (anything)                      → abandon: EndpointRestartedWithClaimedMarker
//     (extended decisions for missing-payload / missing-log are folded into the same code path
//      via more specific reasons)
//   - any malformed marker found in either folder              → abandon: MalformedMarker
//
// Move semantics (§6 of the design): the ready marker, payload (if present), and per-claim
// log are moved into abandoned/<runId>/<actionId>/. abandoned.json is written last so its
// presence implies the move has happened. Never deletes.
public sealed class EndpointRecoveryService
{
    private readonly IFileSystem _fs;
    private readonly IReadyMarkerReader _markerReader;
    private readonly IEndpointClaimEventLog _claimLog;
    private readonly IEndpointResultWriter _resultWriter;
    private readonly IHashCalculator _hashCalculator;
    private readonly IAbandonedRecordWriter _abandonedWriter;
    private readonly IEndpointOperationRegistry _registry;
    private readonly IClock _clock;
    private readonly IReadyMarkerTrustService _trustService;

    public EndpointRecoveryService(
        IFileSystem fs,
        IReadyMarkerReader markerReader,
        IEndpointClaimEventLog claimLog,
        IEndpointResultWriter resultWriter,
        IHashCalculator hashCalculator,
        IAbandonedRecordWriter abandonedWriter,
        IEndpointOperationRegistry registry,
        IClock clock,
        IReadyMarkerTrustService? trustService = null)
    {
        _fs = fs;
        _markerReader = markerReader;
        _claimLog = claimLog;
        _resultWriter = resultWriter;
        _hashCalculator = hashCalculator;
        _abandonedWriter = abandonedWriter;
        _registry = registry;
        _clock = clock;
        _trustService = trustService ?? UnpairedReadyMarkerTrustService.Instance;
    }

    public Task<EndpointRecoveryReport> RecoverAsync(
        string endpointJobsFolder,
        CancellationToken cancellationToken = default) =>
        RecoverAsync(endpointJobsFolder, UnrestrictedEndpointPathPolicy.Instance, cancellationToken);

    public async Task<EndpointRecoveryReport> RecoverAsync(
        string endpointJobsFolder,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken = default)
    {
        var incoming = EndpointJobLayout.Incoming(endpointJobsFolder);
        var working = EndpointJobLayout.Working(endpointJobsFolder);

        var entries = new List<RecoveredItem>();

        if (_fs.DirectoryExists(working))
            await ProcessWorkingAsync(endpointJobsFolder, working, pathPolicy, entries, cancellationToken);

        if (_fs.DirectoryExists(incoming))
            await ProcessIncomingAsync(endpointJobsFolder, incoming, pathPolicy, entries, cancellationToken);

        return new EndpointRecoveryReport(entries);
    }

    private async Task ProcessWorkingAsync(
        string jobsRoot, string working, IPathAllowlist pathPolicy, List<RecoveredItem> entries, CancellationToken ct)
    {
        // Markers first: each marker drives one decision.
        foreach (var markerPath in _fs.EnumerateFiles(working, "*.ready.json").ToList())
        {
            ct.ThrowIfCancellationRequested();
            var fileName = Path.GetFileName(markerPath);
            var ids = EndpointJobLayout.TryParseClaimIds(fileName);
            ReadyMarker? marker = null;
            try
            {
                marker = await _markerReader.ReadAsync(markerPath, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                marker = null;
            }

            var (runId, actionId) = marker is not null
                ? (marker.RunId, marker.ActionId)
                : ids ?? ("_unknown", Path.GetFileNameWithoutExtension(fileName));

            if (marker is null ||
                !EndpointJobLayout.IsSafeSegment(runId) ||
                !EndpointJobLayout.IsSafeSegment(actionId))
            {
                await AbandonMalformedAsync(jobsRoot, runId, actionId, markerPath, ct);
                entries.Add(new RecoveredItem(runId, actionId, AbandonReason.MalformedMarker));
                continue;
            }

            if (_registry.IsActive(runId, actionId))
                continue; // live operation owns it; leave alone

            var workingLogPath = Path.Combine(working,
                EndpointJobLayout.ClaimEventLogFileName(runId, actionId));

            var rejection = ValidateMarkerForEndpointIo(marker, pathPolicy);
            if (rejection is not null)
            {
                await RejectRecoveredMarkerAsync(jobsRoot, marker, markerPath, workingLogPath, rejection, ct);
                continue;
            }

            var payloadPath = marker.StagedPayloadPath;
            var payloadExists = !string.IsNullOrEmpty(payloadPath) && _fs.FileExists(payloadPath);
            if (!payloadExists &&
                await TryRecoverAlreadyFinalizedAsync(jobsRoot, marker, markerPath, workingLogPath, ct))
            {
                continue;
            }

            var reason = payloadExists
                ? AbandonReason.EndpointRestartedWithClaimedMarker
                : AbandonReason.MarkerReferencesMissingPayload;

            await AbandonClaimedAsync(jobsRoot, marker, markerPath, payloadExists, reason, ct);
            entries.Add(new RecoveredItem(runId, actionId, reason));
        }
    }

    private async Task ProcessIncomingAsync(
        string jobsRoot, string incoming, IPathAllowlist pathPolicy, List<RecoveredItem> entries, CancellationToken ct)
    {
        // Queued ready markers own their referenced payloads. Only payloads not referenced
        // by a valid incoming marker are stale enough to abandon.
        var referencedPayloads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var markerPath in _fs.EnumerateFiles(incoming, "*.ready.json").ToList())
        {
            ct.ThrowIfCancellationRequested();
            var fileName = Path.GetFileName(markerPath);
            var ids = EndpointJobLayout.TryParseClaimIds(fileName);
            ReadyMarker? marker = null;
            try
            {
                marker = await _markerReader.ReadAsync(markerPath, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                marker = null;
            }

            var (runId, actionId) = marker is not null
                ? (marker.RunId, marker.ActionId)
                : ids ?? ("_unknown", Path.GetFileNameWithoutExtension(fileName));

            if (marker is null ||
                !EndpointJobLayout.IsSafeSegment(runId) ||
                !EndpointJobLayout.IsSafeSegment(actionId))
            {
                await AbandonMalformedAsync(jobsRoot, runId, actionId, markerPath, ct);
                entries.Add(new RecoveredItem(runId, actionId, AbandonReason.MalformedMarker));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(marker.StagedPayloadPath))
                referencedPayloads.Add(NormalizePathForComparison(marker.StagedPayloadPath));

            var rejection = ValidateMarkerForEndpointIo(marker, pathPolicy);
            if (rejection is not null)
            {
                var incomingLogPath = Path.Combine(incoming,
                    EndpointJobLayout.ClaimEventLogFileName(marker.RunId, marker.ActionId));
                await RejectRecoveredMarkerAsync(jobsRoot, marker, markerPath, incomingLogPath, rejection, ct);
            }
        }

        // Orphan payloads: .aegissync-part files in incoming/ with no matching marker.
        foreach (var partPath in _fs.EnumerateFiles(incoming, "*.aegissync-part").ToList())
        {
            ct.ThrowIfCancellationRequested();
            if (referencedPayloads.Contains(NormalizePathForComparison(partPath)))
                continue;

            var name = Path.GetFileName(partPath);
            // Staged payloads are named "<runId>.<actionId>.<sanitized>.aegissync-part"; we can't
            // reliably split the action id out, but we can record the file for forensics.
            var runId = "_unknown";
            var actionId = Path.GetFileNameWithoutExtension(name);

            var dest = EndpointJobLayout.Abandoned(jobsRoot, runId, actionId);
            _fs.EnsureDirectory(dest);
            var destPayload = Path.Combine(dest, "payload.aegissync-abandoned");
            try { _fs.Move(partPath, destPayload, overwrite: true); }
            catch { continue; }

            await _abandonedWriter.WriteAsync(new AbandonedRecord
            {
                RunId = runId,
                ActionId = actionId,
                Reason = AbandonReason.PayloadWithoutReadyMarker,
                ObservedAt = _clock.UtcNow,
                OriginalPayloadPath = partPath,
                Message = "Orphan payload found in incoming/ with no matching ready marker."
            }, Path.Combine(dest, "abandoned.json"), ct);

            entries.Add(new RecoveredItem(runId, actionId, AbandonReason.PayloadWithoutReadyMarker));
        }
    }

    private static string NormalizePathForComparison(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return path; }
    }

    private async Task<bool> TryRecoverAlreadyFinalizedAsync(
        string jobsRoot,
        ReadyMarker marker,
        string markerPath,
        string workingLogPath,
        CancellationToken ct)
    {
        if (!_claimLog.Exists(workingLogPath))
            return false;

        var sawFinalizationAttempt = false;
        await foreach (var ev in _claimLog.ReadAllAsync(workingLogPath, ct))
        {
            if (ev.Kind is EndpointEventKind.FinalizationStarted or EndpointEventKind.Finalized)
            {
                sawFinalizationAttempt = true;
            }
        }

        if (!sawFinalizationAttempt || !_fs.FileExists(marker.FinalDestinationPath))
            return false;

        var meta = _fs.TryGetMetadata(marker.FinalDestinationPath);
        if (meta?.SizeBytes != marker.ExpectedSizeBytes)
            return false;

        var hash = await _hashCalculator.ComputeAsync(marker.FinalDestinationPath, ct);
        if (hash.Status != FileStatus.Ok ||
            !string.Equals(hash.Hash, marker.ExpectedChecksum, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var result = new EndpointResult
        {
            RunId = marker.RunId,
            ActionId = marker.ActionId,
            Status = EndpointResultStatus.Succeeded,
            CompletedAt = _clock.UtcNow,
            ExpectedChecksum = marker.ExpectedChecksum,
            ActualChecksum = hash.Hash,
            FinalSizeBytes = meta.SizeBytes,
            Message = "Recovered completed result from durable endpoint finalization log."
        };
        var resultPath = EndpointJobLayout.CompletedResultPath(jobsRoot, marker.RunId, marker.ActionId);
        _fs.EnsureDirectoryFor(resultPath);
        await _resultWriter.WriteResultAsync(result, resultPath, ct);

        _fs.Delete(markerPath);
        MoveClaimLogIfPresent(workingLogPath,
            EndpointJobLayout.Completed(jobsRoot, marker.RunId, marker.ActionId),
            marker.RunId, marker.ActionId);
        return true;
    }

    private async Task AbandonClaimedAsync(
        string jobsRoot, ReadyMarker marker, string markerPath,
        bool payloadExists, AbandonReason reason, CancellationToken ct)
    {
        var dir = EndpointJobLayout.Abandoned(jobsRoot, marker.RunId, marker.ActionId);
        _fs.EnsureDirectory(dir);

        // 1. Append Abandoned event to the per-claim log (creating it if absent).
        var workingDir = Path.GetDirectoryName(markerPath)!;
        var workingLogPath = Path.Combine(workingDir,
            EndpointJobLayout.ClaimEventLogFileName(marker.RunId, marker.ActionId));
        await _claimLog.AppendAsync(workingLogPath, new EndpointClaimEvent
        {
            RunId = marker.RunId,
            ActionId = marker.ActionId,
            Timestamp = _clock.UtcNow,
            Kind = EndpointEventKind.Abandoned,
            Reason = reason,
            Message = $"Endpoint recovery abandoned this claim ({reason})."
        }, ct);

        // 2. Move the marker, the per-claim log, and the payload (if present).
        var movedMarker = Path.Combine(dir, "marker.ready.json");
        _fs.Move(markerPath, movedMarker, overwrite: true);

        var movedLog = Path.Combine(dir,
            EndpointJobLayout.ClaimEventLogFileName(marker.RunId, marker.ActionId));
        if (_claimLog.Exists(workingLogPath))
        {
            try { _fs.Move(workingLogPath, movedLog, overwrite: true); }
            catch { /* best-effort */ }
        }

        long? observedSize = null;
        string? movedPayload = null;
        if (payloadExists)
        {
            observedSize = _fs.TryGetMetadata(marker.StagedPayloadPath)?.SizeBytes;
            movedPayload = Path.Combine(dir, "payload.aegissync-abandoned");
            try { _fs.Move(marker.StagedPayloadPath, movedPayload, overwrite: true); }
            catch { movedPayload = null; }
        }

        // 3. Write abandoned.json last so its presence implies the move completed.
        await _abandonedWriter.WriteAsync(new AbandonedRecord
        {
            RunId = marker.RunId,
            ActionId = marker.ActionId,
            RelativePath = marker.RelativePath.Value,
            Reason = reason,
            ObservedAt = _clock.UtcNow,
            OriginalMarkerPath = markerPath,
            OriginalPayloadPath = movedPayload is null ? null : marker.StagedPayloadPath,
            ObservedPayloadSizeBytes = observedSize,
            Message = reason switch
            {
                AbandonReason.EndpointRestartedWithClaimedMarker =>
                    "Endpoint host restarted; in-process operation did not own this claim on resume.",
                AbandonReason.MarkerReferencesMissingPayload =>
                    "Ready marker present but the payload it references is absent on disk.",
                _ => null
            }
        }, Path.Combine(dir, "abandoned.json"), ct);
    }

    private void MoveClaimLogIfPresent(string workingLogPath, string targetDir, string runId, string actionId)
    {
        if (!_claimLog.Exists(workingLogPath)) return;
        _fs.EnsureDirectory(targetDir);
        var targetPath = Path.Combine(targetDir, EndpointJobLayout.ClaimEventLogFileName(runId, actionId));
        try { _fs.Move(workingLogPath, targetPath, overwrite: true); }
        catch { /* best-effort: the completed/abandoned record is the durable source */ }
    }

    private EndpointRecoveryRejection? ValidateMarkerForEndpointIo(
        ReadyMarker marker,
        IPathAllowlist pathPolicy)
    {
        var trust = _trustService.Validate(marker);
        if (!trust.IsAuthorized)
        {
            return new EndpointRecoveryRejection(
                "EndpointAuthorizationFailed",
                trust.Message ?? "Ready marker authorization failed.");
        }

        if (!pathPolicy.IsAllowed(marker.FinalDestinationPath))
        {
            var policyMessage = pathPolicy.RestrictedModeEnabled
                ? $"Destination '{marker.FinalDestinationPath}' is outside the restricted path policy."
                : $"Destination '{marker.FinalDestinationPath}' is not a safe absolute path.";
            return new EndpointRecoveryRejection("EndpointPolicyRejected", policyMessage);
        }

        string stagingRoot;
        try
        {
            stagingRoot = MasterStagingService.ResolveStagingRoot(marker.FinalDestinationPath);
        }
        catch (Exception ex)
        {
            return new EndpointRecoveryRejection("EndpointPolicyRejected", ex.Message);
        }

        var stagingAllowlist = new PathAllowlist([stagingRoot]);
        if (!stagingAllowlist.IsAllowed(marker.StagedPayloadPath))
        {
            return new EndpointRecoveryRejection(
                "EndpointPolicyRejected",
                $"Staged payload '{marker.StagedPayloadPath}' is outside expected staging root '{stagingRoot}'.");
        }

        return null;
    }

    private async Task RejectRecoveredMarkerAsync(
        string jobsRoot,
        ReadyMarker marker,
        string markerPath,
        string claimLogPath,
        EndpointRecoveryRejection rejection,
        CancellationToken ct)
    {
        var failure = new EndpointFailure
        {
            RunId = marker.RunId,
            ActionId = marker.ActionId,
            FailureStage = rejection.FailureStage,
            RecordedAt = _clock.UtcNow,
            Message = rejection.Message,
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

        MoveClaimLogIfPresent(claimLogPath, failureDir, marker.RunId, marker.ActionId);
    }

    private async Task AbandonMalformedAsync(
        string jobsRoot, string runId, string actionId, string markerPath, CancellationToken ct)
    {
        var safeRunId = EndpointJobLayout.IsSafeSegment(runId) ? runId : "_unknown";
        var safeActionId = EndpointJobLayout.IsSafeSegment(actionId) ? actionId : "_unknown";

        var dir = EndpointJobLayout.Abandoned(jobsRoot, safeRunId, safeActionId);
        _fs.EnsureDirectory(dir);

        var movedMarker = Path.Combine(dir, "marker.malformed.json");
        try { _fs.Move(markerPath, movedMarker, overwrite: true); }
        catch { /* best-effort */ }

        await _abandonedWriter.WriteAsync(new AbandonedRecord
        {
            RunId = safeRunId,
            ActionId = safeActionId,
            Reason = AbandonReason.MalformedMarker,
            ObservedAt = _clock.UtcNow,
            OriginalMarkerPath = markerPath,
            Message = "Ready marker failed to parse or contained unsafe identifiers."
        }, Path.Combine(dir, "abandoned.json"), ct);
    }

    private sealed record EndpointRecoveryRejection(string FailureStage, string Message);
}

public sealed record RecoveredItem(string RunId, string ActionId, AbandonReason Reason);
public sealed record EndpointRecoveryReport(IReadOnlyList<RecoveredItem> Items);
