namespace AegisSync.Application;

// Checks source evidence or applies the exact reviewed changes on the receiving endpoint.
internal sealed class EndpointMirrorWork(
    IFileSystem fileSystem, IHashCalculator hashes, IEndpointWorkArtifactStore artifacts,
    DestinationStagingRoots stagingRoots)
{
    private IMirrorFileSystem MirrorFileSystem => fileSystem as IMirrorFileSystem
        ?? throw new NotSupportedException("This endpoint does not support verified mirror filesystem operations.");

    public IDisposable? PinSourceRoot(EndpointWorkRequest request, IPathAllowlist policy)
    {
        CheckAllowed(request.RootPath!, policy);
        if (request.ExpectedSyncRoot is not null)
        {
            EndpointSyncRoot.Require(fileSystem, request, policy, mustBePresent: false);
            if (MirrorFileSystem.InspectMirrorPath(request.RootPath!) == MirrorPathKind.Missing)
                return null;
        }
        return MirrorFileSystem.PinMirrorDirectory(request.RootPath!);
    }

    public string VerifySource(EndpointWorkRequest request, EndpointWorkItem item, IPathAllowlist policy)
    {
        var path = ResolveTarget(request, item, policy);
        var expected = item.MirrorAction == SyncActionType.CreateDirectory ? MirrorPathKind.Directory : MirrorPathKind.Missing;
        EndpointSyncRoot.Require(fileSystem, request, policy, mustBePresent: expected == MirrorPathKind.Directory);
        if (MirrorFileSystem.InspectMirrorPath(path) != expected)
            throw new IOException($"Source path '{path}' changed after review. Prepare the mirror again.");
        return "The source endpoint confirmed the reviewed path.";
    }

    public async Task<MirrorResult> ApplyAsync(string jobsRoot, EndpointWorkRequest request, EndpointWorkItem item,
        IPathAllowlist policy, CancellationToken cancellationToken)
    {
        CheckAllowed(request.RootPath!, policy);
        var path = ResolveTarget(request, item, policy);
        var fs = MirrorFileSystem;
        var twoWay = request.ExpectedSyncRoot is not null;
        var rootRemoval = twoWay && item.RelativePath == "." && item.MirrorAction == SyncActionType.RemoveEmptyDirectory;
        var journal = await ReadIntentAsync(jobsRoot, request, item, path, cancellationToken);
        EndpointSyncRoot.Require(fileSystem, request, policy, mustBePresent: false, settledRemoval: rootRemoval && journal is not null);
        var kind = fs.InspectMirrorPath(path);
        if (item.MirrorAction == SyncActionType.CreateDirectory)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (twoWay)
            {
                using var rootPin = item.RelativePath == "." ? null : fs.PinMirrorDirectory(request.RootPath!);
                if (rootPin is not null && request.ExpectedSyncRoot is { Present: false })
                {
                    var creation = request.Items!.SingleOrDefault(i => i.RelativePath == "." &&
                        i.MirrorAction == SyncActionType.CreateDirectory)
                        ?? throw new InvalidDataException("The missing root has no approved creation.");
                    var saved = await ReadIntentAsync(jobsRoot, request, creation,
                        Path.GetFullPath(request.RootPath!), cancellationToken);
                    if (saved?.Identity != fs.ReadMirrorDirectoryIdentity(request.RootPath!))
                        throw new IOException("The newly created root changed before child directory creation.");
                }
                else if (rootPin is not null)
                    EndpointSyncRoot.Require(fileSystem, request, policy, mustBePresent: true);
                if (journal is not null)
                {
                    if (kind != MirrorPathKind.Directory || fs.ReadMirrorDirectoryIdentity(path) != journal.Identity)
                        throw new IOException($"The created destination directory '{path}' changed after its operation.");
                    return new(path, null, "Recovered the reviewed directory creation.");
                }
                if (kind != MirrorPathKind.Missing)
                    throw new IOException($"Destination path '{path}' appeared after Review. Select Refresh in Review.");
                fs.CreateNewSyncDirectory(path);
                using var created = fs.PinMirrorDirectory(path);
                await WriteIntentAsync(jobsRoot, request, item,
                    new(request.Authorization!.Signature, item.ActionId, path, fs.ReadMirrorDirectoryIdentity(path)), CancellationToken.None);
                return new(path, null, "Created the reviewed destination directory.", Changed: true);
            }
            if (kind == MirrorPathKind.File)
                throw new IOException($"Destination path '{path}' became a file after review.");
            fs.CreateMirrorDirectory(path);
            return new(path, null, kind == MirrorPathKind.Directory ? "Destination directory already exists." : "Created destination directory.",
                Changed: kind == MirrorPathKind.Missing);
        }

        using var root = rootRemoval ? fileSystem.PinPayloadWritePath(path) : fs.PinMirrorDirectory(request.RootPath!);
        return item.MirrorAction == SyncActionType.RemoveEmptyDirectory
            ? await RemoveDirectoryAsync(jobsRoot, request, item, path, kind, journal, cancellationToken)
            : await RemoveFileAsync(jobsRoot, request, item, path, kind, journal, policy, cancellationToken);
    }

    // Cancellation settles a recorded disposal without starting another mutation.
    public async Task<MirrorResult?> ObserveInterruptedAsync(string jobsRoot, EndpointWorkRequest request, EndpointWorkItem item,
        IPathAllowlist policy, CancellationToken cancellationToken)
    {
        var path = ResolveTarget(request, item, policy);
        var intent = await ReadIntentAsync(jobsRoot, request, item, path, cancellationToken);
        EndpointSyncRoot.Require(fileSystem, request, policy, mustBePresent: false,
            settledRemoval: intent is not null && item.RelativePath == "." && item.MirrorAction == SyncActionType.RemoveEmptyDirectory);
        if (item.MirrorAction == SyncActionType.CreateDirectory)
            return intent is not null && request.ExpectedSyncRoot is not null &&
                MirrorFileSystem.InspectMirrorPath(path) == MirrorPathKind.Directory &&
                MirrorFileSystem.ReadMirrorDirectoryIdentity(path) == intent.Identity
                ? new(path, null, "Created the reviewed destination directory.") : null;
        if (intent is null || MirrorFileSystem.InspectMirrorPath(path) != MirrorPathKind.Missing)
            return null;
        if (item.MirrorAction == SyncActionType.RemoveEmptyDirectory)
            return new(path, null, "The destination-only directory is absent.");
        var heldPath = intent.HoldingPath!;
        return intent.Disposition is { } disposition
            ? new(path, heldPath, DisposalMessage(disposition, heldPath))
            : throw new IOException($"Removal was interrupted. Inspect '{heldPath}' and the Recycle Bin.");
    }

    private async Task<MirrorResult> RemoveDirectoryAsync(string jobsRoot, EndpointWorkRequest request, EndpointWorkItem item,
        string path, MirrorPathKind kind, EndpointMirrorIntent? intent, CancellationToken cancellationToken)
    {
        if (kind == MirrorPathKind.Missing)
        {
            if (request.ExpectedSyncRoot is not null && intent is null)
                throw new IOException($"Destination directory '{path}' disappeared after Review.");
            return new(path, null, "The reviewed destination directory is absent.");
        }
        if (kind != MirrorPathKind.Directory)
            throw new IOException($"Destination path '{path}' became a file after review.");
        var identity = MirrorFileSystem.ReadMirrorDirectoryIdentity(path);
        if (intent is null)
        {
            intent = new EndpointMirrorIntent(request.Authorization!.Signature, item.ActionId, path, identity);
            await WriteIntentAsync(jobsRoot, request, item, intent, cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
        MirrorFileSystem.RemoveEmptyMirrorDirectory(path, intent.Identity);
        return new(path, null, "Removed empty destination-only directory.", Changed: true);
    }

    private async Task<MirrorResult> RemoveFileAsync(string jobsRoot, EndpointWorkRequest request, EndpointWorkItem item,
        string path, MirrorPathKind kind, EndpointMirrorIntent? intent, IPathAllowlist policy, CancellationToken cancellationToken)
    {
        if (!item.MetadataOnlyRemoval && !MirrorActions.IsSha256(item.ExpectedChecksum, item.ExpectedChecksumAlgorithm))
            throw new InvalidDataException("Mirror file removal requires SHA-256 evidence.");
        var fs = MirrorFileSystem;
        var expected = new FileMetadataSnapshot(item.ExpectedDestinationSizeBytes!.Value, item.ExpectedDestinationLastModifiedUtc!.Value);
        var resuming = intent is not null;
        if (intent is null)
        {
            if (kind != MirrorPathKind.File || fileSystem.TryGetFileIdentity(path) is not { } identity)
                throw new IOException($"The reviewed destination file '{path}' is missing or changed. Prepare the mirror again.");
            await VerifyFileAsync(path, new(identity, expected), item, cancellationToken);
            var slot = Guid.NewGuid().ToString("N");
            intent = new EndpointMirrorIntent(request.Authorization!.Signature, item.ActionId, path, identity,
                HoldingSlot: slot, HoldingPath: HoldingPath(request, path, slot));
            await WriteIntentAsync(jobsRoot, request, item, intent, cancellationToken);
        }

        var heldPath = HoldingPath(request, path, intent.HoldingSlot!);
        if (!string.Equals(heldPath, intent.HoldingPath, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"Mirror staging changed after approval. Inspect the original holding path '{intent.HoldingPath}'.");
        if (PathAllowlist.Contains(request.RootPath!, heldPath))
            throw new IOException("Mirror holding must be outside the destination tree.");
        CheckAllowed(heldPath, policy);
        var heldKind = fs.InspectMirrorPath(heldPath);
        if (intent.Disposition is { } recorded)
        {
            if (kind != MirrorPathKind.Missing)
                throw new IOException($"A new item appeared at '{path}' after removal. It was preserved.");
            return new(path, heldPath, DisposalMessage(recorded, heldPath));
        }
        if (heldKind == MirrorPathKind.Missing)
        {
            if (intent.Held || kind != MirrorPathKind.File)
                throw new IOException($"Removal of '{path}' could not be reconciled. Inspect '{heldPath}' and the Recycle Bin.");
            if (resuming)
                await VerifyFileAsync(path, new(intent.Identity, expected), item, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            fileSystem.EnsureEndpointPayloadDirectory(heldPath);
            fs.MoveVerifiedMirrorFile(path, heldPath, new(intent.Identity, expected));
        }
        else
        {
            // A previous attempt can have moved the file before recording the holding phase.
            if (heldKind != MirrorPathKind.File)
                throw new IOException($"The mirror holding path '{heldPath}' is occupied by a different object.");
            await VerifyFileAsync(heldPath, new(intent.Identity, expected), item, cancellationToken);
        }

        // After the rename, settle this item even if an operator stop arrived.
        // The journal and verified holding identity let recovery distinguish this object from a replacement.
        if (!intent.Held)
        {
            intent = intent with { Held = true };
            await WriteIntentAsync(jobsRoot, request, item, intent, CancellationToken.None);
        }
        try
        {
            if (fs.InspectMirrorPath(path) != MirrorPathKind.Missing)
                throw new IOException($"A new item appeared at '{path}'. It was preserved.");
            var disposition = fs.DisposeHeldMirrorFile(heldPath, new(intent.Identity, expected));
            if (fs.InspectMirrorPath(heldPath) != MirrorPathKind.Missing)
                throw new IOException("The held file remains after the removal request.");
            await WriteIntentAsync(jobsRoot, request, item, intent with { Disposition = disposition }, CancellationToken.None);
            return new(path, heldPath, DisposalMessage(disposition, heldPath), Changed: true);
        }
        catch (Exception ex) when (ex is not (JournalUnavailableException or FileBusyException) &&
                                   ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new IOException($"{ex.Message} Mirror holding path '{heldPath}'.", ex);
        }
    }

    private async Task VerifyFileAsync(string path, VerifiedFile expected, EndpointWorkItem item, CancellationToken cancellationToken)
    {
        using var pins = fileSystem.PinPayloadWritePath(path);
        bool MatchesMetadata() => fileSystem.TryGetFileIdentity(path) == expected.Identity &&
                                  fileSystem.TryGetMetadata(path) == expected.Metadata;
        if (!MatchesMetadata())
            throw new IOException($"Destination file '{path}' changed after review.");
        // Previously signed work still requires its original content check, including on recovery.
        if (item.MetadataOnlyRemoval)
            return;
        var hash = await hashes.ComputeAsync(path, cancellationToken);
        if (hash.Status != FileStatus.Ok || !MatchesMetadata() ||
            !string.Equals(hash.Hash, item.ExpectedChecksum, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(hash.AlgorithmName, item.ExpectedChecksumAlgorithm, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"Destination file '{path}' no longer matches the reviewed checksum.");
    }

    private async Task<EndpointMirrorIntent?> ReadIntentAsync(string jobsRoot, EndpointWorkRequest request,
        EndpointWorkItem item, string target, CancellationToken cancellationToken)
    {
        var intent = await artifacts.TryReadMirrorIntentAsync(IntentPath(jobsRoot, request, item), cancellationToken);
        if (intent is not null &&
            (intent.RequestSignature != request.Authorization!.Signature || intent.ActionId != item.ActionId ||
             !string.Equals(intent.DestinationPath, target, StringComparison.OrdinalIgnoreCase) ||
             (item.MirrorAction == SyncActionType.Delete &&
              (!Guid.TryParseExact(intent.HoldingSlot, "N", out _) || string.IsNullOrWhiteSpace(intent.HoldingPath)))))
            throw new InvalidDataException("The saved removal intent does not match the authorized mirror action.");
        return intent;
    }

    private async Task WriteIntentAsync(string jobsRoot, EndpointWorkRequest request, EndpointWorkItem item,
        EndpointMirrorIntent intent, CancellationToken cancellationToken)
    {
        try { await artifacts.WriteMirrorIntentAsync(intent, IntentPath(jobsRoot, request, item), cancellationToken); }
        catch (FileBusyException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new JournalUnavailableException(ex); }
    }

    private string HoldingPath(EndpointWorkRequest request, string original, string slot) => Path.Combine(
        DestinationVolumeStagingPaths.ResolveStagingRoot(original,
            stagingRoots.GetConfiguredRoot(request.DestinationEndpointId!.Value), fileSystem),
        "mirror-removals", request.RunId!, slot, Path.GetFileName(original));

    private static string IntentPath(string jobsRoot, EndpointWorkRequest request, EndpointWorkItem item) =>
        EndpointJobLayout.EndpointWorkItemStatePath(jobsRoot, request.OperationId.Value, item.ActionId) + ".mirror-intent";

    private static string ResolveTarget(EndpointWorkRequest request, EndpointWorkItem item, IPathAllowlist policy)
    {
        var root = request.RootPath!;
        if (!EndpointPathSafety.IsSafeAbsolutePath(root))
            throw new UnauthorizedAccessException("Mirror work requires an absolute endpoint-local root.");
        var relative = item.ParseMirrorPath();
        if (relative == RelativeFilePath.ConfiguredRoot && request.ExpectedSyncRoot is not null)
        {
            CheckAllowed(root, policy);
            return Path.GetFullPath(root);
        }
        foreach (var segment in relative.Value.Split('/'))
            EndpointJobLayout.EnsureSafeSegment(segment);
        var path = Path.Combine(root, relative.Value.Replace('/', Path.DirectorySeparatorChar));
        CheckAllowed(path, policy);
        return path;
    }

    private static void CheckAllowed(string path, IPathAllowlist policy)
    {
        if (!policy.IsAllowed(path))
            throw new UnauthorizedAccessException($"Mirror path '{path}' is outside endpoint policy.");
    }

    private static string DisposalMessage(MirrorFileDisposition disposition, string holdingPath) =>
        disposition == MirrorFileDisposition.Recycled
            ? $"Moved to the Recycle Bin. Windows restores it to '{holdingPath}'."
            : "Permanently deleted because the Recycle Bin could not accept this file.";

    // Describes a settled mutation and any retained holding location.
    internal sealed record MirrorResult(string DestinationPath, string? HoldingPath, string Message, bool Changed = false);
    // Preserves an interrupted journal update for recovery by the spool owner.
    internal sealed class JournalUnavailableException(Exception inner) : IOException(inner.Message, inner);
}
