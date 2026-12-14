namespace AegisSync.Application;

// Coordinates immutable comparison evidence and exact revision checks for two-way Review.
public sealed class TwoWayReviewService(
    ITwoWayBaselineStore store, IClock clock, EndpointPathNamespaces endpointPaths,
    IProfileRepository? profiles = null, WizardWorkspaceOptions? workspace = null)
{
    public async Task<SyncPlan> PrepareAsync(FolderPair pair, string? definitionId,
        ManifestDocument left, ManifestDocument right, SyncPlan? previousReview, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(definitionId))
            throw new WizardEngineValidationException("two-way-job-required", "Save the job before preparing a two-way folder pair.");
        if (!ManagedEndpointRoles.MatchesConfiguredPair(pair) ||
            left.Header.FolderPairId != pair.Id || right.Header.FolderPairId != pair.Id ||
            !PathEquals(pair.LeftPath, left.Header.RootPath) || !PathEquals(pair.RightPath, right.Header.RootPath))
            throw new InvalidDataException("The inventories do not bind the managed endpoints to the configured pair.");

        var leftRoot = new TwoWayInventory(left, pair.CompareMode).Root;
        var rightRoot = new TwoWayInventory(right, pair.CompareMode).Root;
        var binding = new TwoWayPairBinding(
            definitionId, pair.Id, endpointPaths.Revision ?? "", left.Header.RootPath, right.Header.RootPath,
            leftRoot.PhysicalPath, rightRoot.PhysicalPath, leftRoot.VolumeIdentity, rightRoot.VolumeIdentity);
        var head = await store.ReadCurrentAsync(binding, ct);
        var snapshot = new TwoWaySnapshot(
            new(TwoWaySnapshotMetadata.CurrentVersion, Guid.NewGuid().ToString("N"), head?.Metadata.Id,
                SettlementRunId: null, binding, pair.CompareMode, clock.UtcNow),
            left, right);
        var usable = UsableBaseline(snapshot, head);
        var planner = new TwoWayPlanner(snapshot, usable);
        var plan = planner.Generate([]);
        if (previousReview?.TwoWayReview is { } earlier &&
            previousReview.JobDefinitionId == definitionId && earlier.ExpectedGeneration == head?.Metadata.Id &&
            await SameBindingAsync(earlier.SnapshotId, binding, ct))
        {
            var carry = ReuseUnchangedChoices(previousReview, plan);
            if (carry.Length != 0)
                plan = planner.Generate(carry);
        }

        await store.SaveReviewAsync(snapshot, ct);
        return plan;
    }

    public async Task<SyncPlan> ReviseAsync(SyncPlan plan, IReadOnlyList<TwoWayChoiceDto> changes, CancellationToken ct)
    {
        var (_, planner) = await OpenAsync(plan, ct);
        var selected = plan.TwoWayReview!.Resolutions.ToDictionary(
            item => (item.Path.ToUpperInvariant(), item.IsFolder));
        foreach (var change in changes)
        {
            if (!StrictEnumParser.TryParse<TwoWayChoice>(change.Choice, out var decision))
                throw new WizardEngineValidationException("invalid-two-way-choice", "Select an available direction in Review.");
            RelativeFilePath path;
            try
            {
                path = change.IsFolder && change.Path == "." ? RelativeFilePath.ConfiguredRoot : RelativeFilePath.Parse(change.Path);
            }
            catch (ArgumentException)
            {
                throw new WizardEngineValidationException("invalid-two-way-choice", "Select an existing path in Review.");
            }
            selected[(path.Value.ToUpperInvariant(), change.IsFolder)] = new(path.Value, change.IsFolder, decision);
        }

        return planner.Generate(selected.Values.OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.IsFolder).ToArray());
    }

    public async Task<TwoWaySnapshot> ValidateAsync(SyncPlan plan, CancellationToken ct)
    {
        var (snapshot, _) = await OpenAsync(plan, ct);
        return snapshot;
    }

    // Checks saved configuration again at submission and under the dispatch gate before any work is signed.
    public async Task<TwoWaySnapshot> ValidateForAdmissionAsync(
        SyncPlan plan, string? definitionName, string? folderPairId, CancellationToken ct)
    {
        var snapshot = await ValidateAsync(plan, ct);
        var binding = snapshot.Metadata.Binding;
        var profile = await ReadDefinitionAsync(definitionName, ct);
        var pair = profile.FolderPairs.SingleOrDefault(pair => pair.Id == binding.FolderPairId && pair.IsEnabled);
        if (profile.Id != binding.JobDefinitionId || folderPairId != binding.FolderPairId ||
            pair is not { SyncMode: SyncMode.TwoWay } || !ManagedEndpointRoles.MatchesConfiguredPair(pair) ||
            !PathEquals(pair.LeftPath, binding.LeftPath) || !PathEquals(pair.RightPath, binding.RightPath) ||
            (pair.CompareMode != plan.CompareMode && plan.CompareMode != CompareMode.Checksum))
            throw new WizardEngineValidationException("two-way-definition-changed", "The saved job or folder pair changed. Rescan the pair.");
        return snapshot;
    }

    public async Task<SyncProfile> ReadDefinitionAsync(string? definitionName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(definitionName) || !EndpointJobLayout.IsSafeSegment(definitionName) ||
            profiles is null || string.IsNullOrWhiteSpace(workspace?.ProfilesFolder))
            throw new WizardEngineValidationException("two-way-job-required", "Two-way sync requires a saved job definition.");
        return await profiles.ReadAsync(Path.Combine(workspace.ProfilesFolder, definitionName + ".profile.json"), ct);
    }

    private async Task<(TwoWaySnapshot Snapshot, TwoWayPlanner Planner)> OpenAsync(SyncPlan plan, CancellationToken ct)
    {
        var review = plan.TwoWayReview ?? throw new WizardEngineValidationException("two-way-review-required", "Prepare the two-way pair for Review again.");
        var snapshot = await store.ReadReviewAsync(review.SnapshotId, ct);
        var head = await store.ReadCurrentAsync(snapshot.Metadata.Binding, ct);
        if (review.ExpectedGeneration != head?.Metadata.Id || review.ExpectedGeneration != snapshot.Metadata.PreviousGeneration ||
            snapshot.Metadata.Binding.EndpointPathRevision != (endpointPaths.Revision ?? ""))
            throw new WizardEngineValidationException("two-way-review-stale", "The baseline or endpoint path configuration changed. Rescan the pair.");

        var planner = new TwoWayPlanner(snapshot, UsableBaseline(snapshot, head));
        var original = planner.Generate(review.Resolutions);
        if (PlanRevision.Compute(original) != PlanRevision.Compute(plan))
            throw new WizardEngineValidationException("two-way-review-changed", "The plan differs from its stored comparison and choices. Rescan the pair.");
        return (snapshot, planner);
    }

    private async Task<bool> SameBindingAsync(string id, TwoWayPairBinding binding, CancellationToken ct)
    {
        try { return (await store.ReadReviewAsync(id, ct)).Metadata.Binding == binding; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    private static TwoWaySnapshot? UsableBaseline(TwoWaySnapshot snapshot, TwoWaySnapshot? head)
    {
        if (head is null)
            return null;

        var current = snapshot.Metadata.Binding;
        var previous = head.Metadata.Binding;
        if (!PathEquals(current.LeftPath, previous.LeftPath) || !PathEquals(current.RightPath, previous.RightPath) ||
            current.EndpointPathRevision != previous.EndpointPathRevision || current.TrackedScope != previous.TrackedScope ||
            current.LeftEndpointId != previous.LeftEndpointId || current.RightEndpointId != previous.RightEndpointId)
            return null;
        if (!PathEquals(current.LeftPhysicalPath, previous.LeftPhysicalPath) ||
            !PathEquals(current.RightPhysicalPath, previous.RightPhysicalPath) ||
            current.LeftVolumeIdentity != previous.LeftVolumeIdentity ||
            current.RightVolumeIdentity != previous.RightVolumeIdentity)
            throw new InvalidDataException("The configured root resolves to different physical storage. Restore the original storage or correct the saved pair, then Rescan.");
        // Only a confirmed absence can enter deletion comparison without a continuing directory ID.
        RequireContinuity(snapshot.Left.Header.ObservedRoot, head.Left.Header.ObservedRoot);
        RequireContinuity(snapshot.Right.Header.ObservedRoot, head.Right.Header.ObservedRoot);
        if (snapshot.Metadata.CompareMode == CompareMode.Checksum && head.Metadata.CompareMode != CompareMode.Checksum)
            return null;

        return head;

        static void RequireContinuity(ObservedSyncRoot? observed, ObservedSyncRoot? previous)
        {
            if (observed is null || previous is null ||
                observed.Present && previous.Present &&
                (string.IsNullOrWhiteSpace(observed.DirectoryIdentity) || observed.DirectoryIdentity != previous.DirectoryIdentity))
                throw new InvalidDataException("A two-way root was replaced or cannot be identified. Restore the original folder or configure a new pair, then Rescan.");
        }
    }

    private static TwoWayResolution[] ReuseUnchangedChoices(SyncPlan previous, SyncPlan current)
    {
        var past = previous.Actions.ToDictionary(action => action.ActionId, StringComparer.Ordinal);
        return current.Actions.Where(action => past.TryGetValue(action.ActionId, out var old) &&
                action.TwoWayReview is { IsDirectory: false } review &&
                old.TwoWayReview is { Choice: not null } prior && prior.ObservationRevision == review.ObservationRevision)
            .Select(action => new TwoWayResolution(action.RelativePath.Value, false,
                past[action.ActionId].TwoWayReview!.Choice!.Value)).ToArray();
    }

    private static bool PathEquals(string left, string right) =>
        string.Equals(Path.TrimEndingDirectorySeparator(left.Replace('/', '\\')),
            Path.TrimEndingDirectorySeparator(right.Replace('/', '\\')), StringComparison.OrdinalIgnoreCase);
}
