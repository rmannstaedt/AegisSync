namespace AegisSync.Application;

// Endpoint-local journal for the gap between a verified rename and its published outcome.
internal sealed class EndpointFinalization(
    IFileSystem fileSystem, IHashCalculator hashes, IEndpointWorkArtifactStore artifacts, EndpointPayloadAccess payload)
{
    private const int IntentVersion = 2;

    internal static string BackupPath(string stagedPath) => stagedPath + ".aegissync-replaced";

    public Task<EndpointFinalizationIntent?> ReadAsync(
        string jobsRoot, EndpointWorkRequest request, string? actionId, CancellationToken cancellationToken) =>
        artifacts.TryReadFinalizationIntentAsync(IntentPath(jobsRoot, request, actionId), cancellationToken);

    // Null means that the staged file still owns the verified identity and may be reverified.
    public async Task<RecoveryResult?> RecoverAsync(
        EndpointFinalizationIntent? intent, EndpointWorkRequest request, string? actionId, int attempt,
        CancellationToken cancellationToken)
    {
        if (intent is null)
            return null;

        if (intent.Version != IntentVersion)
            return new($"Unsupported finalization intent version {intent.Version}. Payload files were preserved.");

        if (intent.StagedIdentity is null ||
            (intent with { VerifiedCopyRoots = null }) != CreateIntent(request, actionId, attempt, intent.StagedIdentity,
                intent.StagedLastModifiedUtc, intent.PriorDestinationIdentity))
        {
            return new("The finalization intent does not match the authorized work. Both paths were preserved.");
        }

        if (fileSystem.FileExists(intent.StagedPath))
        {
            if (fileSystem.TryGetFileIdentity(intent.StagedPath) != intent.StagedIdentity ||
                fileSystem.TryGetMetadata(intent.StagedPath) != new FileMetadataSnapshot(intent.Size, intent.StagedLastModifiedUtc))
                return new("The staged file changed after verification. Both paths were preserved.");

            var backup = BackupPath(intent.StagedPath);
            if (intent.Mode == FinalizationMode.Overwrite && fileSystem.FileExists(backup))
            {
                if (fileSystem.FileExists(intent.DestinationPath) || !await DisplacedDestinationMatchesAsync(intent, cancellationToken))
                    return new($"An interrupted replacement needs inspection. The backup was preserved at '{backup}'.");

                // Finish rolling back a replacement that moved only the prior destination before interruption.
                try
                {
                    fileSystem.MoveOnSameVolume(backup, intent.DestinationPath, overwrite: false, intent.PriorDestinationIdentity);
                }
                catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException)
                {
                    return new($"The prior destination could not be restored. Inspect '{backup}'. {ex.Message}");
                }
            }

            if (CurrentDestinationMatches(request, intent.PriorDestinationIdentity))
                return null;

            return new("The staged file or prior destination changed after verification. Both paths were preserved.");
        }

        if (fileSystem.TryGetFileIdentity(intent.DestinationPath) != intent.StagedIdentity ||
            fileSystem.TryGetMetadata(intent.DestinationPath)?.SizeBytes != intent.Size)
        {
            return new("The staged file is gone and the final file cannot be attributed to this rename. The destination was preserved.");
        }

        if (!await DisplacedDestinationMatchesAsync(intent, cancellationToken))
            return new($"The displaced destination could not be verified. Inspect '{BackupPath(intent.StagedPath)}'.");

        var hash = await hashes.ComputeAsync(intent.DestinationPath, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (hash.Status != FileStatus.Ok ||
            !string.Equals(hash.Hash, intent.Checksum, StringComparison.OrdinalIgnoreCase) ||
            !fileSystem.TrySetLastModifiedUtc(intent.DestinationPath, intent.StagedIdentity, intent.LastModifiedUtc))
        {
            return new("The final file changed or its verified identity could not be confirmed. The destination was preserved.");
        }

        return new(null);
    }

    // Persist the intent before moving the verified object so restart can identify a completed rename.
    public async Task<string?> CommitAsync(
        string jobsRoot, EndpointWorkRequest request, string? actionId, int attempt,
        FileObjectIdentity? verifiedIdentity, FileMetadataSnapshot verifiedMetadata, EndpointFinalizationIntent? existingIntent,
        IPathAllowlist policy, CancellationToken cancellationToken, VerifiedCopyRoots? verifiedCopyRoots = null)
    {
        if (verifiedIdentity is null)
            return "The staged file has no verifiable filesystem identity.";

        // A prior intent means we are reconciling an uncertain mutation. Only a
        // first-time precondition check belongs to the payload attempt budget.
        var destination = request.DestinationPath!;
        var priorDestinationIdentity = request.FinalizationMode == FinalizationMode.Overwrite
            ? existingIntent is null ? payload.Identity(destination) : fileSystem.TryGetFileIdentity(destination)
            : null;
        if (priorDestinationIdentity == verifiedIdentity ||
            (existingIntent is not null && existingIntent.PriorDestinationIdentity != priorDestinationIdentity) ||
            !(existingIntent is null
                ? payload.Inspect(destination, () => CurrentDestinationMatches(request, priorDestinationIdentity))
                : CurrentDestinationMatches(request, priorDestinationIdentity)))
            return "The current destination does not match the approved precondition.";
        if (request.ExpectedDestinationChecksum is { } expectedChecksum &&
            !await HasChecksumAsync(destination, expectedChecksum, cancellationToken, precommit: existingIntent is null))
            return "The destination content changed since the approved plan. The file was preserved.";

        var intent = CreateIntent(request, actionId, attempt, verifiedIdentity,
            verifiedMetadata.LastModifiedUtc, priorDestinationIdentity);
        if (existingIntent is not null && intent != (existingIntent with { VerifiedCopyRoots = null }))
            return "The verified staged file differs from the pending finalization intent.";

        intent = intent with { VerifiedCopyRoots = verifiedCopyRoots };
        if (existingIntent != intent)
            await artifacts.WriteFinalizationIntentAsync(intent, IntentPath(jobsRoot, request, actionId), cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        if (!policy.IsAllowed(intent.DestinationPath) ||
            (policy.RestrictedModeEnabled && !policy.IsAllowed(intent.StagedPath)) ||
            fileSystem.TryGetFileIdentity(intent.StagedPath) != intent.StagedIdentity ||
            fileSystem.TryGetMetadata(intent.StagedPath) != verifiedMetadata ||
            !CurrentDestinationMatches(request, intent.PriorDestinationIdentity))
        {
            return "A finalization precondition changed before the rename. Both paths were preserved.";
        }

        try
        {
            if (intent.Mode == FinalizationMode.Overwrite)
                fileSystem.ReplaceWithBackup(intent.StagedPath, intent.DestinationPath, BackupPath(intent.StagedPath),
                    new(verifiedIdentity, verifiedMetadata),
                    new(priorDestinationIdentity!, new(intent.ExpectedDestinationSize!.Value, intent.ExpectedDestinationLastModifiedUtc!.Value)));
            else
                fileSystem.MoveOnSameVolume(intent.StagedPath, intent.DestinationPath,
                    overwrite: false, expectedIdentity: verifiedIdentity);
        }
        catch (NotSupportedException ex)
        {
            return ex.Message;
        }

        if (!await DisplacedDestinationMatchesAsync(intent, CancellationToken.None))
            return $"The displaced destination differed from the approved version. Its contents were preserved at '{BackupPath(intent.StagedPath)}'.";

        return fileSystem.TrySetLastModifiedUtc(intent.DestinationPath, intent.StagedIdentity, intent.LastModifiedUtc)
            ? null
            : "The renamed file's identity could not be confirmed. The destination was preserved for inspection.";
    }

    // Called only after success is durable, so restarting an unsettled rename still has both identities.
    public async Task TryReleaseDisplacedFileAsync(string jobsRoot, EndpointWorkRequest request, string? actionId)
    {
        if (request.FinalizationMode != FinalizationMode.Overwrite)
            return;

        var path = BackupPath(request.StagedPayloadPath!);
        try
        {
            var intent = await ReadAsync(jobsRoot, request, actionId, CancellationToken.None);
            if (intent is { Version: IntentVersion, PriorDestinationIdentity: { } identity } &&
                string.Equals(intent.StagedPath, request.StagedPayloadPath, StringComparison.OrdinalIgnoreCase) &&
                intent.Authorization == request.Authorization && await DisplacedDestinationMatchesAsync(intent, CancellationToken.None))
                fileSystem.TryDeleteVerifiedFile(path, identity);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // A backup that cannot be attributed and removed safely remains in staging.
        }
    }

    private async Task<bool> DisplacedDestinationMatchesAsync(EndpointFinalizationIntent intent, CancellationToken ct)
    {
        if (intent.Mode != FinalizationMode.Overwrite)
            return true;

        var backup = BackupPath(intent.StagedPath);
        return intent.PriorDestinationIdentity is not null &&
            fileSystem.TryGetFileIdentity(backup) == intent.PriorDestinationIdentity &&
            fileSystem.TryGetMetadata(backup) is { } metadata &&
            metadata.SizeBytes == intent.ExpectedDestinationSize &&
            metadata.LastModifiedUtc == intent.ExpectedDestinationLastModifiedUtc &&
            (intent.ExpectedDestinationChecksum is not { } hash || await HasChecksumAsync(backup, hash, ct));
    }

    private async Task<bool> HasChecksumAsync(string path, string expected, CancellationToken ct, bool precommit = false)
    {
        var outcome = precommit ? await payload.VerifyDestinationAsync(path, ct)
            : await hashes.ComputeVerifiedPathAsync(path, ct);
        return outcome.Status == FileStatus.Ok && string.Equals(outcome.Hash, expected, StringComparison.OrdinalIgnoreCase);
    }

    private bool CurrentDestinationMatches(EndpointWorkRequest request, FileObjectIdentity? previous)
    {
        if (request.FinalizationMode == FinalizationMode.CreateNew)
            return previous is null && !fileSystem.FileExists(request.DestinationPath!);

        var path = request.DestinationPath!;
        return request.FinalizationMode == FinalizationMode.Overwrite &&
            previous is not null && fileSystem.TryGetFileIdentity(path) == previous &&
            fileSystem.TryGetMetadata(path) is { } metadata &&
            request.ExpectedDestinationSizeBytes == metadata.SizeBytes &&
            request.ExpectedDestinationLastModifiedUtc == metadata.LastModifiedUtc;
    }

    private static EndpointFinalizationIntent CreateIntent(
        EndpointWorkRequest request, string? actionId, int attempt, FileObjectIdentity verifiedIdentity,
        DateTimeOffset verifiedLastModifiedUtc, FileObjectIdentity? priorDestinationIdentity) =>
        new(IntentVersion, request.OperationId.Value, request.EndpointId.Value, request.RunId, actionId, attempt,
            request.Authorization, request.StagedPayloadPath!, request.DestinationPath!, verifiedIdentity, verifiedLastModifiedUtc,
            priorDestinationIdentity, request.ExpectedSizeBytes!.Value, request.ExpectedChecksum!,
            request.ExpectedChecksumAlgorithm, request.ExpectedLastModifiedUtc!.Value, request.FinalizationMode,
            request.ExpectedDestinationSizeBytes, request.ExpectedDestinationLastModifiedUtc, request.ExpectedDestinationChecksum);

    private static string IntentPath(string jobsRoot, EndpointWorkRequest request, string? actionId)
    {
        if (actionId is not null && !EndpointJobLayout.IsSafeSegment(actionId))
            throw new InvalidDataException("The finalization intent requires a safe action identity.");
        var directory = Path.Combine(EndpointJobLayout.Working(jobsRoot), request.OperationId.Value);
        return Path.Combine(directory, (actionId ?? "_single") + ".finalization-intent.json");
    }

    // Represents a reconciled rename or a reason its outcome could not be established.
    internal sealed record RecoveryResult(string? Error);
}
