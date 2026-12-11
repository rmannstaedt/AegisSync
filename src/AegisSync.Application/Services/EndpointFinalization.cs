namespace AegisSync.Application;

// Endpoint-local journal for the gap between a verified rename and its published outcome.
internal sealed class EndpointFinalization(
    IFileSystem fileSystem, IHashCalculator hashes, IEndpointWorkArtifactStore artifacts)
{
    private const int Version = 1;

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

        if (intent.StagedIdentity is null ||
            intent != CreateIntent(request, actionId, attempt, intent.StagedIdentity,
                intent.StagedLastModifiedUtc, intent.PriorDestinationIdentity))
        {
            return new("The finalization intent does not match the authorized work. Both paths were preserved.");
        }

        if (fileSystem.FileExists(intent.StagedPath))
        {
            if (fileSystem.TryGetFileIdentity(intent.StagedPath) == intent.StagedIdentity &&
                fileSystem.TryGetMetadata(intent.StagedPath) == new FileMetadataSnapshot(intent.Size, intent.StagedLastModifiedUtc) &&
                CurrentDestinationMatches(request, intent.PriorDestinationIdentity))
                return null;

            return new("The staged file or prior destination changed after verification. Both paths were preserved.");
        }

        if (fileSystem.TryGetFileIdentity(intent.DestinationPath) != intent.StagedIdentity ||
            fileSystem.TryGetMetadata(intent.DestinationPath)?.SizeBytes != intent.Size)
        {
            return new("The staged file is gone and the final file cannot be attributed to this rename. The destination was preserved.");
        }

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

    public async Task<string?> CommitAsync(
        string jobsRoot, EndpointWorkRequest request, string? actionId, int attempt,
        FileObjectIdentity? verifiedIdentity, FileMetadataSnapshot verifiedMetadata, EndpointFinalizationIntent? existingIntent,
        IPathAllowlist policy, CancellationToken cancellationToken)
    {
        if (verifiedIdentity is null)
            return "The staged file has no verifiable filesystem identity.";

        var priorDestinationIdentity = request.FinalizationMode == FinalizationMode.Overwrite
            ? fileSystem.TryGetFileIdentity(request.DestinationPath!)
            : null;
        if (priorDestinationIdentity == verifiedIdentity ||
            (existingIntent is not null && existingIntent.PriorDestinationIdentity != priorDestinationIdentity) ||
            !CurrentDestinationMatches(request, priorDestinationIdentity))
            return "The current destination does not match the approved precondition.";

        var intent = CreateIntent(request, actionId, attempt, verifiedIdentity,
            verifiedMetadata.LastModifiedUtc, priorDestinationIdentity);
        if (existingIntent is not null && intent != existingIntent)
            return "The verified staged file differs from the pending finalization intent.";

        if (existingIntent is null)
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
            fileSystem.MoveOnSameVolume(intent.StagedPath, intent.DestinationPath,
                overwrite: intent.Mode == FinalizationMode.Overwrite, expectedIdentity: intent.StagedIdentity);
        }
        catch (NotSupportedException ex)
        {
            return ex.Message;
        }

        return fileSystem.TrySetLastModifiedUtc(intent.DestinationPath, intent.StagedIdentity, intent.LastModifiedUtc)
            ? null
            : "The renamed file's identity could not be confirmed. The destination was preserved for inspection.";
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
        new(Version, request.OperationId.Value, request.EndpointId.Value, request.RunId, actionId, attempt,
            request.Authorization, request.StagedPayloadPath!, request.DestinationPath!, verifiedIdentity, verifiedLastModifiedUtc,
            priorDestinationIdentity, request.ExpectedSizeBytes!.Value, request.ExpectedChecksum!,
            request.ExpectedChecksumAlgorithm, request.ExpectedLastModifiedUtc!.Value, request.FinalizationMode,
            request.ExpectedDestinationSizeBytes, request.ExpectedDestinationLastModifiedUtc);

    private static string IntentPath(string jobsRoot, EndpointWorkRequest request, string? actionId)
    {
        if (actionId is not null && !EndpointJobLayout.IsSafeSegment(actionId))
            throw new InvalidDataException("The finalization intent requires a safe action identity.");
        var directory = Path.Combine(EndpointJobLayout.Working(jobsRoot), request.OperationId.Value);
        return Path.Combine(directory, (actionId ?? "_single") + ".finalization-intent.json");
    }

    internal sealed record RecoveryResult(string? Error);
}
