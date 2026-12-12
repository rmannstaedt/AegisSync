namespace AegisSync.Application;

// Executes an approved plan against two local folders.
//
// Safety properties honored:
//   SR-FILE-001: never writes to the left (source) root in OneWayLeftToRight.
//   SR-FILE-002: no deletion path.
//   SR-FILE-003: source-drift detection skips actions whose pre-execution size/mtime no longer match the plan.
//   SR-FILE-004: copies go to a .aegissync-part stage, and replacement preserves the checked prior object until completion.
//   SR-FILE-005: per-action exceptions are captured into events; the run continues.
//   SR-VERIFY-001/002: copy is not verification; the staged payload is hashed before finalization.
public sealed class LocalSyncExecutor
{
    private readonly IFileSystem _fs;
    private readonly IHashCalculator _hashCalculator;
    private readonly IClock _clock;

    public LocalSyncExecutor(IFileSystem fs, IHashCalculator hashCalculator, IClock clock)
    {
        _fs = fs;
        _hashCalculator = hashCalculator;
        _clock = clock;
    }

    public async Task ExecuteAsync(JobHandle job, CancellationToken cancellationToken = default)
    {
        foreach (var action in job.Plan.Actions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Track the last state emitted for this action so an outer-catch failure event
            // records an accurate FromState (L1).
            var last = ActionState.Approved;

            try
            {
                await ExecuteSingleAsync(job, action, s => last = s, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // SR-FILE-005: per-action error capture.
                await EmitAsync(job, action, last, ActionState.Failed,
                    "Unhandled error",
                    new Dictionary<string, string> { ["error"] = ex.Message },
                    cancellationToken);
            }
        }
    }

    private async Task ExecuteSingleAsync(
        JobHandle job, SyncAction action, Action<ActionState> recordState, CancellationToken ct)
    {
        var leftRoot = job.Plan.LeftRoot;
        var rightRoot = job.Plan.RightRoot;
        var leftPath = CombineUnderRoot(leftRoot, action.RelativePath);
        var rightPath = CombineUnderRoot(rightRoot, action.RelativePath);

        if (action.Approval == PlanActionApproval.Ignore)
        {
            await EmitAndTrackAsync(job, action, ActionState.Approved, ActionState.Skipped,
                "Skipped by user during plan review.",
                new() { ["approval"] = action.Approval.ToString() }, recordState, ct);
            return;
        }

        switch (action.Type)
        {
            case SyncActionType.CopyNew:
            case SyncActionType.CopyOverwrite:
                await ExecuteCopyAsync(job, action, leftPath, rightPath, recordState, ct);
                break;

            case SyncActionType.Verify:
                await ExecuteVerifyAsync(job, action, rightPath, recordState, ct);
                break;

            case SyncActionType.Report:
                await EmitAndTrackAsync(job, action, ActionState.Approved, ActionState.Finalized,
                    "Reported; no action taken.", null, recordState, ct);
                break;
        }
    }

    private async Task ExecuteCopyAsync(
        JobHandle job, SyncAction action, string sourcePath, string destinationPath,
        Action<ActionState> recordState, CancellationToken ct)
    {
        // Pre-action source revalidation (SR-FILE-003).
        var sourceMeta = _fs.TryGetMetadata(sourcePath);
        if (sourceMeta is null)
        {
            await EmitAndTrackAsync(job, action, ActionState.Approved, ActionState.Skipped,
                "Source file missing at execution time.",
                new() { ["sourcePath"] = sourcePath }, recordState, ct);
            return;
        }
        if (HasDrifted(action, sourceMeta))
        {
            await EmitAndTrackAsync(job, action, ActionState.Approved, ActionState.Skipped,
                "Source file drifted from plan (size or mtime changed).",
                new() { ["sourcePath"] = sourcePath }, recordState, ct);
            return;
        }

        var destinationPrecondition = CheckDestinationPrecondition(action, destinationPath);
        if (destinationPrecondition is not null)
        {
            await EmitAndTrackAsync(job, action, ActionState.Approved, ActionState.Failed,
                destinationPrecondition,
                new() { ["destinationPath"] = destinationPath }, recordState, ct);
            return;
        }

        _fs.EnsureEndpointPayloadDirectory(destinationPath);
        using var destinationParents = _fs.PinPayloadWritePath(destinationPath);

        var stagingPath = StagingPath(job, action, destinationPath);
        if (_fs.FileExists(stagingPath))
            throw new IOException("The diagnostic staging file already exists.");

        await EmitAndTrackAsync(job, action, ActionState.Approved, ActionState.CopyingToStaging,
            "Copying to staging.",
            new() { ["stagingPath"] = stagingPath }, recordState, ct);

        try
        {
            await CopyAndFinalizeAsync(job, action, sourcePath, destinationPath, stagingPath, recordState, ct);
        }
        finally
        {
            TryDelete(stagingPath);
        }
    }

    private async Task CopyAndFinalizeAsync(
        JobHandle job, SyncAction action, string sourcePath, string destinationPath, string stagingPath,
        Action<ActionState> recordState, CancellationToken ct)
    {
        var outcome = string.IsNullOrWhiteSpace(action.ExpectedChecksum)
            ? await _fs.CopyWithHashAsync(sourcePath, stagingPath, ct)
            : await _fs.CopyAsync(sourcePath, stagingPath, ct);

        if (outcome.Status != FileStatus.Ok)
        {
            await EmitAndTrackAsync(job, action, ActionState.CopyingToStaging, ActionState.Skipped,
                "Source changed during copy (unstable).",
                new() { ["stagingPath"] = stagingPath }, recordState, ct);
            return;
        }

        await EmitAndTrackAsync(job, action, ActionState.CopyingToStaging, ActionState.CopiedToStaging,
            $"Copied {outcome.SizeBytes} bytes.",
            new() { ["bytes"] = outcome.SizeBytes.ToString() }, recordState, ct);

        await EmitAndTrackAsync(job, action, ActionState.CopiedToStaging, ActionState.DestinationVerifying,
            "Verifying destination hash.", null, recordState, ct);

        var stagedIdentity = _fs.TryGetFileIdentity(stagingPath);
        var stagedMetadata = _fs.TryGetMetadata(stagingPath);
        var stagedHash = await _hashCalculator.ComputeAsync(stagingPath, ct);
        if (stagedHash.Status != FileStatus.Ok || string.IsNullOrWhiteSpace(stagedHash.Hash))
        {
            await EmitAndTrackAsync(job, action, ActionState.DestinationVerifying,
                ActionState.DestinationVerificationFailed,
                "Staged payload changed during destination verification.",
                new() { ["stagingPath"] = stagingPath }, recordState, ct);
            return;
        }

        var expectedHash = action.ExpectedChecksum ?? outcome.Hash;
        if (string.IsNullOrWhiteSpace(expectedHash) ||
            !string.Equals(expectedHash, stagedHash.Hash, StringComparison.OrdinalIgnoreCase))
        {
            await EmitAndTrackAsync(job, action, ActionState.DestinationVerifying,
                ActionState.DestinationVerificationFailed,
                $"Hash mismatch: expected {expectedHash ?? ""}, got {stagedHash.Hash}.",
                HashDetails(action, stagedHash.Hash, expectedHash), recordState, ct);
            return;
        }

        await EmitAndTrackAsync(job, action, ActionState.DestinationVerifying, ActionState.Finalizing,
            "Finalizing verified file.", null, recordState, ct);

        if (CheckDestinationPrecondition(action, destinationPath) is { } changedDestination)
        {
            await EmitAndTrackAsync(job, action, ActionState.Finalizing, ActionState.Failed,
                changedDestination, new() { ["destinationPath"] = destinationPath }, recordState, ct);
            return;
        }

        ct.ThrowIfCancellationRequested();
        string? backup = null;
        FileObjectIdentity? displacedIdentity = null;
        if (action.Type == SyncActionType.CopyOverwrite)
        {
            displacedIdentity = _fs.TryGetFileIdentity(destinationPath);
            if (stagedIdentity is null || stagedMetadata is null || displacedIdentity is null ||
                _fs.TryGetMetadata(stagingPath) != stagedMetadata)
                throw new IOException("The verified stage or prior destination identity could not be established.");

            backup = EndpointFinalization.BackupPath(stagingPath);
            var expectedPrior = new FileMetadataSnapshot(
                action.ExpectedDestinationSizeBytes!.Value, action.ExpectedDestinationLastModifiedUtc!.Value);
            _fs.ReplaceWithBackup(stagingPath, destinationPath, backup,
                new(stagedIdentity, stagedMetadata), new(displacedIdentity, expectedPrior));
            if (_fs.TryGetFileIdentity(backup) != displacedIdentity ||
                _fs.TryGetMetadata(backup) != expectedPrior)
                throw new IOException($"The displaced destination differed from the approved version. Inspect '{backup}'.");
        }
        else if (stagedIdentity is not null)
        {
            if (_fs.TryGetMetadata(stagingPath) != stagedMetadata)
                throw new IOException("The verified stage changed before finalization.");
            _fs.MoveOnSameVolume(stagingPath, destinationPath, overwrite: false, stagedIdentity);
        }
        else
            _fs.Move(stagingPath, destinationPath, overwrite: false);

        if (stagedIdentity is not null)
        {
            if (!_fs.TrySetLastModifiedUtc(destinationPath, stagedIdentity, action.ExpectedLastModifiedUtc!.Value))
                throw new IOException("The final destination could not be attributed to the verified stage.");
        }
        else
        {
            _fs.SetLastModifiedUtc(destinationPath, action.ExpectedLastModifiedUtc!.Value);
        }

        await EmitAndTrackAsync(job, action, ActionState.Finalizing, ActionState.Finalized,
            $"Finalized; hash={stagedHash.Hash}.",
            HashDetails(action, stagedHash.Hash, expectedHash), recordState, CancellationToken.None);
        if (backup is not null && displacedIdentity is not null)
        {
            try { _fs.TryDeleteVerifiedFile(backup, displacedIdentity); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A failed cleanup leaves the displaced file available for inspection.
            }
        }
    }

    // Recovery derives the same path from the durable plan. Action-journal paths are only diagnostic.
    internal async Task CleanInterruptedStagingAsync(JobHandle job, CancellationToken ct)
    {
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, ct);
        var interrupted = states.Where(state => state.State is ActionState.CopyingToStaging or
            ActionState.CopiedToStaging or ActionState.DestinationVerifying or ActionState.Finalizing)
            .Select(state => state.ActionId).ToHashSet(StringComparer.Ordinal);
        foreach (var action in job.Plan.Actions)
        {
            ct.ThrowIfCancellationRequested();
            if (action.Type is SyncActionType.CopyNew or SyncActionType.CopyOverwrite && interrupted.Contains(action.ActionId))
            {
                var stagingPath = StagingPath(job, action, CombineUnderRoot(job.Plan.RightRoot, action.RelativePath));
                using var stagingParents = _fs.PinPayloadWritePath(stagingPath);
                TryDelete(stagingPath);
            }
        }
    }

    private static string StagingPath(JobHandle job, SyncAction action, string destinationPath) =>
        Path.Combine(Path.GetDirectoryName(destinationPath)!, StagedPayloadName.GenerateDiagnostic(job.RunId, action.ActionId));

    private async Task ExecuteVerifyAsync(
        JobHandle job, SyncAction action, string destinationPath,
        Action<ActionState> recordState, CancellationToken ct)
    {
        if (!_fs.FileExists(destinationPath))
        {
            await EmitAndTrackAsync(job, action, ActionState.Approved, ActionState.Failed,
                "Verify target missing.",
                new() { ["destinationPath"] = destinationPath }, recordState, ct);
            return;
        }

        await EmitAndTrackAsync(job, action, ActionState.Approved, ActionState.DestinationVerifying,
            "Hashing destination.",
            new() { ["destinationPath"] = destinationPath }, recordState, ct);

        var outcome = await _hashCalculator.ComputeAsync(destinationPath, ct);

        if (outcome.Status != FileStatus.Ok)
        {
            await EmitAndTrackAsync(job, action, ActionState.DestinationVerifying, ActionState.Skipped,
                "Destination changed during verify (unstable).",
                new() { ["destinationPath"] = destinationPath }, recordState, ct);
            return;
        }

        if (!string.IsNullOrEmpty(action.ExpectedChecksum) &&
            !string.Equals(action.ExpectedChecksum, outcome.Hash, StringComparison.OrdinalIgnoreCase))
        {
            await EmitAndTrackAsync(job, action, ActionState.DestinationVerifying,
                ActionState.DestinationVerificationFailed,
                $"Hash mismatch: expected {action.ExpectedChecksum}, got {outcome.Hash}.",
                new() { ["actualHash"] = outcome.Hash ?? "" }, recordState, ct);
            return;
        }

        await EmitAndTrackAsync(job, action, ActionState.DestinationVerifying, ActionState.Finalized,
            $"Verified; hash={outcome.Hash}.",
            new() { ["actualHash"] = outcome.Hash ?? "" }, recordState, ct);
    }

    private static bool HasDrifted(SyncAction action, FileMetadataSnapshot meta)
    {
        if (action.ExpectedSizeBytes is { } expectedSize && expectedSize != meta.SizeBytes) return true;
        if (action.ExpectedLastModifiedUtc is { } expectedMtime && expectedMtime != meta.LastModifiedUtc) return true;
        return false;
    }

    private string? CheckDestinationPrecondition(SyncAction action, string destinationPath)
    {
        var meta = _fs.TryGetMetadata(destinationPath);
        if (action.Type == SyncActionType.CopyNew && meta is not null)
            return "Destination already exists and action requested CopyNew.";

        if (action.Type != SyncActionType.CopyOverwrite)
            return null;
        if (action.ExpectedDestinationSizeBytes is null or < 0 || action.ExpectedDestinationLastModifiedUtc is null)
            return "Planned destination size and timestamp are required for CopyOverwrite.";

        if (meta is null)
            return "Destination missing and action requested CopyOverwrite.";
        if (action.ExpectedDestinationSizeBytes != meta.SizeBytes)
            return "Destination changed from plan (size differs).";
        if (action.ExpectedDestinationLastModifiedUtc != meta.LastModifiedUtc)
            return "Destination changed from plan (mtime differs).";
        return null;
    }

    private static string CombineUnderRoot(string root, RelativeFilePath relative)
    {
        var native = relative.Value.Replace('/', Path.DirectorySeparatorChar);
        return Path.Combine(root, native);
    }

    private async Task EmitAndTrackAsync(
        JobHandle job, SyncAction action,
        ActionState from, ActionState to,
        string? message, Dictionary<string, string>? details,
        Action<ActionState> recordState, CancellationToken ct)
    {
        recordState(to);
        await EmitAsync(job, action, from, to, message, details, ct);
    }

    private async Task EmitAsync(
        JobHandle job, SyncAction action,
        ActionState from, ActionState to,
        string? message, IReadOnlyDictionary<string, string>? details,
        CancellationToken ct)
    {
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = action.ActionId,
            Timestamp = _clock.UtcNow,
            FromState = from,
            ToState = to,
            Message = message,
            Details = details
        }, ct);
    }

    private void TryDelete(string path)
    {
        try { _fs.Delete(path); } catch { /* best-effort cleanup */ }
    }

    private static Dictionary<string, string> HashDetails(SyncAction action, string? actualHash, string? expectedHash) =>
        new()
        {
            ["actualHash"] = actualHash ?? "",
            ["expectedHash"] = expectedHash ?? action.ExpectedChecksum ?? ""
        };
}
