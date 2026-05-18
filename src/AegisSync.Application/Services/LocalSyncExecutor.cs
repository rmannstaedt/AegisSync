namespace AegisSync.Application;

// Executes an approved plan against two local folders.
//
// Safety properties honored:
//   SR-FILE-001: never writes to the left (source) root in OneWayLeftToRight.
//   SR-FILE-002: no deletion path.
//   SR-FILE-003: source-drift detection skips actions whose pre-execution size/mtime no longer match the plan.
//   SR-FILE-004: copies go to a .aegissync-part staging file; finalization is an atomic move.
//   SR-FILE-005: per-action exceptions are captured into events; the run continues.
//   SR-VERIFY-001/002: the hash computed during copy is compared against the plan's expected checksum.
public sealed class LocalSyncExecutor
{
    private const string StagingSuffix = ".aegissync-part";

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

            try
            {
                await ExecuteSingleAsync(job, action, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // SR-FILE-005: per-action error capture.
                await EmitAsync(job, action, ActionState.Approved, ActionState.Failed,
                    "Unhandled error", ex.Message, cancellationToken);
            }
        }
    }

    private async Task ExecuteSingleAsync(JobHandle job, SyncAction action, CancellationToken ct)
    {
        var leftRoot = job.Plan.LeftRoot;
        var rightRoot = job.Plan.RightRoot;
        var leftPath = CombineUnderRoot(leftRoot, action.RelativePath);
        var rightPath = CombineUnderRoot(rightRoot, action.RelativePath);

        switch (action.Type)
        {
            case SyncActionType.CopyNew:
            case SyncActionType.CopyOverwrite:
                await ExecuteCopyAsync(job, action, leftPath, rightPath, ct);
                break;

            case SyncActionType.Verify:
                await ExecuteVerifyAsync(job, action, rightPath, ct);
                break;

            case SyncActionType.Report:
                // Informational only. Transition straight to Finalized so the snapshot
                // shows the action was considered. No I/O performed.
                await EmitAsync(job, action, ActionState.Approved, ActionState.Finalized,
                    "Reported; no action taken.", null, ct);
                break;
        }
    }

    private async Task ExecuteCopyAsync(
        JobHandle job, SyncAction action, string sourcePath, string destinationPath, CancellationToken ct)
    {
        // Pre-action source revalidation (SR-FILE-003).
        var sourceMeta = _fs.TryGetMetadata(sourcePath);
        if (sourceMeta is null)
        {
            await EmitAsync(job, action, ActionState.Approved, ActionState.Skipped,
                "Source file missing at execution time.", sourcePath, ct);
            return;
        }
        if (HasDrifted(action, sourceMeta))
        {
            await EmitAsync(job, action, ActionState.Approved, ActionState.Skipped,
                "Source file drifted from plan (size or mtime changed).", sourcePath, ct);
            return;
        }

        // Ensure destination directory exists before staging.
        _fs.EnsureDirectoryFor(destinationPath);

        var stagingPath = destinationPath + StagingSuffix;

        await EmitAsync(job, action, ActionState.Approved, ActionState.CopyingToStaging,
            "Copying to staging.", stagingPath, ct);

        CopyOutcome outcome;
        try
        {
            outcome = await _fs.CopyWithHashAsync(sourcePath, stagingPath, ct);
        }
        catch
        {
            TryDelete(stagingPath);
            throw;
        }

        if (outcome.Status != FileStatus.Ok)
        {
            TryDelete(stagingPath);
            await EmitAsync(job, action, ActionState.CopyingToStaging, ActionState.Skipped,
                "Source changed during copy (unstable).", stagingPath, ct);
            return;
        }

        await EmitAsync(job, action, ActionState.CopyingToStaging, ActionState.CopiedToStaging,
            $"Copied {outcome.SizeBytes} bytes.", null, ct);

        await EmitAsync(job, action, ActionState.CopiedToStaging, ActionState.DestinationVerifying,
            "Verifying destination hash.", null, ct);

        // SR-VERIFY-002: verify created/modified files by default. The hash from CopyWithHash
        // is the destination hash because we hashed bytes as we wrote them.
        if (!string.IsNullOrEmpty(action.ExpectedChecksum) &&
            !string.Equals(action.ExpectedChecksum, outcome.Hash, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(stagingPath);
            await EmitAsync(job, action, ActionState.DestinationVerifying,
                ActionState.DestinationVerificationFailed,
                $"Hash mismatch: expected {action.ExpectedChecksum}, got {outcome.Hash}.",
                Detail(action, outcome), ct);
            return;
        }

        await EmitAsync(job, action, ActionState.DestinationVerifying, ActionState.Finalizing,
            "Finalizing (atomic move).", null, ct);

        var overwrite = action.Type == SyncActionType.CopyOverwrite;
        _fs.Move(stagingPath, destinationPath, overwrite);

        await EmitAsync(job, action, ActionState.Finalizing, ActionState.Finalized,
            $"Finalized; hash={outcome.Hash}.", Detail(action, outcome), ct);
    }

    private async Task ExecuteVerifyAsync(
        JobHandle job, SyncAction action, string destinationPath, CancellationToken ct)
    {
        if (!_fs.FileExists(destinationPath))
        {
            await EmitAsync(job, action, ActionState.Approved, ActionState.Failed,
                "Verify target missing.", destinationPath, ct);
            return;
        }

        await EmitAsync(job, action, ActionState.Approved, ActionState.DestinationVerifying,
            "Hashing destination.", destinationPath, ct);

        var outcome = await _hashCalculator.ComputeAsync(destinationPath, ct);

        if (outcome.Status != FileStatus.Ok)
        {
            await EmitAsync(job, action, ActionState.DestinationVerifying, ActionState.Skipped,
                "Destination changed during verify (unstable).", destinationPath, ct);
            return;
        }

        if (!string.IsNullOrEmpty(action.ExpectedChecksum) &&
            !string.Equals(action.ExpectedChecksum, outcome.Hash, StringComparison.OrdinalIgnoreCase))
        {
            await EmitAsync(job, action, ActionState.DestinationVerifying,
                ActionState.DestinationVerificationFailed,
                $"Hash mismatch: expected {action.ExpectedChecksum}, got {outcome.Hash}.",
                $"actualHash={outcome.Hash}", ct);
            return;
        }

        await EmitAsync(job, action, ActionState.DestinationVerifying, ActionState.Finalized,
            $"Verified; hash={outcome.Hash}.", $"actualHash={outcome.Hash}", ct);
    }

    private static bool HasDrifted(SyncAction action, FileMetadataSnapshot meta)
    {
        if (action.ExpectedSizeBytes is { } expectedSize && expectedSize != meta.SizeBytes)
            return true;
        if (action.ExpectedLastModifiedUtc is { } expectedMtime && expectedMtime != meta.LastModifiedUtc)
            return true;
        return false;
    }

    private static string CombineUnderRoot(string root, RelativeFilePath relative)
    {
        var native = relative.Value.Replace('/', Path.DirectorySeparatorChar);
        return Path.Combine(root, native);
    }

    private async Task EmitAsync(
        JobHandle job, SyncAction action,
        ActionState from, ActionState to,
        string? message, string? detail,
        CancellationToken ct)
    {
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = action.ActionId,
            Timestamp = _clock.UtcNow,
            FromState = from,
            ToState = to,
            Message = message,
            Detail = detail
        }, ct);
    }

    private void TryDelete(string path)
    {
        try { _fs.Delete(path); } catch { /* best-effort cleanup */ }
    }

    private static string? Detail(SyncAction action, CopyOutcome outcome)
    {
        var actual = outcome.Hash ?? "";
        var expected = action.ExpectedChecksum ?? "";
        return $"actualHash={actual}; expectedHash={expected}";
    }
}
