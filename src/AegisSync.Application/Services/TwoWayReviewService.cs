namespace AegisSync.Application;

// Coordinates immutable comparison evidence and exact revision checks for two-way Review.
public sealed class TwoWayReviewService(
    ITwoWayBaselineStore store, IClock clock, EndpointPathNamespaces endpointPaths,
    IProfileRepository? profiles = null, WizardWorkspaceOptions? workspace = null, OneWayReviewHistory? history = null)
{
    public async Task<SyncPlan> PrepareAsync(FolderPair pair, string? definitionId,
        ManifestDocument left, ManifestDocument right, SyncPlan? previousReview, CancellationToken ct,
        DirectionalReviewDefaults? defaults = null, IReadOnlyList<TwoWayChoiceDto>? directions = null,
        DateTimeOffset? selectionStartedAt = null)
    {
        if (string.IsNullOrWhiteSpace(definitionId))
            throw new WizardEngineValidationException("two-way-job-required", "Save the job before preparing a two-way folder pair.");
        if (!ManagedEndpointRoles.MatchesConfiguredPair(pair) ||
            left.Header.FolderPairId != pair.Id || right.Header.FolderPairId != pair.Id ||
            !PathEquals(pair.LeftPath, left.Header.RootPath) || !PathEquals(pair.RightPath, right.Header.RootPath))
            throw new InvalidDataException("The inventories do not bind the managed endpoints to the configured pair.");

        var leftRoot = new TwoWayInventory(left).Root;
        var rightRoot = new TwoWayInventory(right).Root;
        var binding = new TwoWayPairBinding(
            definitionId, pair.Id, endpointPaths.Revision ?? "", left.Header.RootPath, right.Header.RootPath,
            leftRoot.PhysicalPath, rightRoot.PhysicalPath, leftRoot.VolumeIdentity, rightRoot.VolumeIdentity);
        var head = await store.ReadCurrentAsync(binding, ct);
        var capturedAt = clock.UtcNow;
        // Record the comparison rules independently of the snapshot identifier.
        var snapshot = new TwoWaySnapshot(
            new(TwoWaySnapshotMetadata.CurrentVersion, Guid.CreateVersion7(capturedAt).ToString("N"), head?.Metadata.Id,
                SettlementRunId: null, binding, pair.CompareMode, capturedAt, defaults,
                selectionStartedAt ?? (left.Header.ScannedAt < right.Header.ScannedAt ? left.Header.ScannedAt : right.Header.ScannedAt))
                { SelectiveComparison = true, ComparisonRules = ReviewComparisonRules.ModeSpecific },
            left, right);
        var usable = UsableBaseline(snapshot, head);
        snapshot = await ResolveHistoryAsync(snapshot, head, includeCopies: true, ct);
        if (snapshot.Metadata.RequiresFreshChoices)
            usable = null;
        var planner = new TwoWayPlanner(snapshot, usable);
        var plan = planner.Generate([]);
        if (!snapshot.Metadata.RequiresFreshChoices &&
            previousReview?.TwoWayReview is { } earlier && plan.TwoWayReview is { } current &&
            previousReview.JobDefinitionId == definitionId && earlier.ExpectedGeneration == head?.Metadata.Id &&
            previousReview.CompareMode == pair.CompareMode && earlier.RootRevision == current.RootRevision &&
            await SameBindingAsync(earlier.SnapshotId, binding, ct))
        {
            var carry = planner.ReuseChoices(previousReview, plan);
            if (carry.Length != 0)
                plan = planner.Generate(carry);
        }

        if (directions is { Count: > 0 })
            plan = planner.Generate(TwoWayPlanner.KeepVisibleChoices(plan, MergeChoices(plan, directions)));

        await store.SaveReviewAsync(snapshot, ct);
        return plan;
    }

    public async Task<SyncPlan> ReviseAsync(SyncPlan plan, IReadOnlyList<TwoWayChoiceDto> changes, CancellationToken ct)
    {
        var (_, planner) = await OpenAsync(plan, validateHistory: false, ct);
        return planner.Generate(MergeChoices(plan, changes));
    }

    private static TwoWayResolution[] MergeChoices(SyncPlan plan, IReadOnlyList<TwoWayChoiceDto> changes)
    {
        var selected = plan.TwoWayReview!.Resolutions.ToDictionary(
            item => (item.Path.ToUpperInvariant(), item.IsFolder));
        var actions = plan.Actions.ToDictionary(action =>
            (action.RelativePath, action.TwoWayReview?.IsDirectory == true));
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
            if (decision == TwoWayChoice.Skip)
            {
                if (change.IsFolder)
                {
                    var prefix = path == RelativeFilePath.ConfiguredRoot ? "" : path.Value + "/";
                    foreach (var action in plan.Actions.Where(action => action.RelativePath == path ||
                                 action.RelativePath.Value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                        Skip(action);
                }
                else if (actions.GetValueOrDefault((path, false)) is { } action)
                    Skip(action);
                continue;
            }
            if (change.IsFolder)
            {
                var prefix = path == RelativeFilePath.ConfiguredRoot ? "" : path.Value + "/";
                foreach (var key in selected.Keys.Where(key => key.Item1 != "." &&
                             key.Item1.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray())
                    selected.Remove(key);
            }
            selected[(path.Value.ToUpperInvariant(), change.IsFolder)] = new(path.Value, change.IsFolder, decision);
        }

        return selected.Values.OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.IsFolder).ToArray();

        void Skip(SyncAction action)
        {
            if (action.TwoWayReview is not { NeedsResolution: false } review)
                return;
            var key = (action.RelativePath.Value.ToUpperInvariant(), review.IsDirectory);
            var retained = review.Choice == TwoWayChoice.Skip ? selected.GetValueOrDefault(key)?.RetainedChoice : review.Choice;
            selected[key] = new(action.RelativePath.Value, review.IsDirectory, TwoWayChoice.Skip, retained);
        }
    }

    public async Task<TwoWaySnapshot> ValidateAsync(SyncPlan plan, CancellationToken ct)
    {
        var (snapshot, _) = await OpenAsync(plan, validateHistory: true, ct);
        return snapshot;
    }

    // Outside the admission gate, check the saved definition without consulting a live writer's history.
    internal async Task CheckReviewDefinitionAsync(
        SyncPlan plan, string? definitionName, string? folderPairId, CancellationToken ct)
    {
        var snapshot = await store.ReadReviewAsync(RequireReview(plan).SnapshotId, ct);
        await CheckDefinitionAsync(snapshot, definitionName, folderPairId, ct);
    }

    // Checks saved configuration again at submission and under the dispatch gate before any work is signed.
    public async Task<TwoWaySnapshot> ValidateForAdmissionAsync(
        SyncPlan plan, string? definitionName, string? folderPairId, CancellationToken ct)
    {
        var snapshot = await ValidateAsync(plan, ct);
        await CheckDefinitionAsync(snapshot, definitionName, folderPairId, ct);
        return snapshot;
    }

    private async Task CheckDefinitionAsync(
        TwoWaySnapshot snapshot, string? definitionName, string? folderPairId, CancellationToken ct)
    {
        var binding = snapshot.Metadata.Binding;
        var profile = await ReadDefinitionAsync(definitionName, ct);
        var pair = profile.FolderPairs.SingleOrDefault(pair => pair.Id == binding.FolderPairId);
        var defaults = snapshot.Metadata.Defaults;
        if (profile.Id != binding.JobDefinitionId || folderPairId != binding.FolderPairId ||
            pair is null || pair.SyncMode != (defaults?.Mode ?? SyncMode.TwoWay) ||
            (defaults is not null && pair.DeletePolicy != defaults.DeletePolicy) ||
            !ManagedEndpointRoles.MatchesConfiguredPair(pair) ||
            !PathEquals(pair.LeftPath, binding.LeftPath) || !PathEquals(pair.RightPath, binding.RightPath))
            throw new WizardEngineValidationException("two-way-definition-changed", "The saved job or folder pair changed. Select Refresh in Review.");
    }

    public async Task<SyncProfile> ReadDefinitionAsync(string? definitionName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(definitionName) || !EndpointJobLayout.IsSafeSegment(definitionName) ||
            profiles is null || string.IsNullOrWhiteSpace(workspace?.ProfilesFolder))
            throw new WizardEngineValidationException("two-way-job-required", "Two-way sync requires a saved job definition.");
        return await profiles.ReadAsync(Path.Combine(workspace.ProfilesFolder, definitionName + ".profile.json"), ct);
    }

    // Preparation, submission and dispatch derive evidence from the same
    // captured observations. Row edits can reuse the comparison until Run.
    private async Task<TwoWaySnapshot> ResolveHistoryAsync(TwoWaySnapshot snapshot, TwoWaySnapshot? head,
        bool includeCopies, CancellationToken ct)
    {
        var settlement = head is not null && history is not null ? await history.ReadVerifiedSettlementAsync(head, ct) : null;
        if (head is not null && settlement is null)
            return snapshot with { Metadata = snapshot.Metadata with { RequiresFreshChoices = true } };
        if (!includeCopies) return snapshot;

        var inventories = snapshot with { PriorOneWayCopies = null, IncompleteHistoryPaths = null };
        return history is null ? inventories : await history.WithEvidenceAsync(inventories, settlement, endpointPaths, ct);
    }

    private static TwoWayReview RequireReview(SyncPlan plan) => plan.TwoWayReview ??
        throw new WizardEngineValidationException("two-way-review-required", "Prepare the two-way pair for Review again.");

    private async Task<(TwoWaySnapshot Snapshot, TwoWayPlanner Planner)> OpenAsync(
        SyncPlan plan, bool validateHistory, CancellationToken ct)
    {
        var review = RequireReview(plan);
        var snapshot = await store.ReadReviewAsync(review.SnapshotId, ct);
        var head = await store.ReadCurrentAsync(snapshot.Metadata.Binding, ct);
        if (review.ExpectedGeneration != head?.Metadata.Id || review.ExpectedGeneration != snapshot.Metadata.PreviousGeneration ||
            snapshot.Metadata.Binding.EndpointPathRevision != (endpointPaths.Revision ?? ""))
            throw new WizardEngineValidationException("two-way-review-stale", "The baseline or endpoint path configuration changed. Select Refresh in Review.");

        var usable = UsableBaseline(snapshot, head);
        if (snapshot.Metadata.RequiresFreshChoices)
            usable = null;
        else
        {
            var current = await ResolveHistoryAsync(snapshot, head, validateHistory, ct);
            if (current.Metadata.RequiresFreshChoices)
                throw new WizardEngineValidationException("two-way-review-stale",
                    "The prior run cannot be verified. Select Refresh and review the affected files again.");

            if (validateHistory && (!(snapshot.PriorOneWayCopies ?? []).SequenceEqual(current.PriorOneWayCopies ?? []) ||
                !(snapshot.IncompleteHistoryPaths ?? []).SequenceEqual(current.IncompleteHistoryPaths ?? [])))
                throw new WizardEngineValidationException("two-way-review-stale",
                    "The copy history changed after Review. Select Refresh and review the affected files again.");
            snapshot = current;
        }
        var planner = new TwoWayPlanner(snapshot, usable);
        var original = planner.Generate(review.Resolutions);
        if (PlanRevision.Compute(original) != PlanRevision.Compute(plan))
            throw new WizardEngineValidationException("two-way-review-changed", "The plan differs from its stored comparison and choices. Select Refresh in Review.");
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
            throw new InvalidDataException("The configured root resolves to different physical storage. Restore the original storage or correct the saved pair, then select Refresh in Review.");
        // Only a confirmed absence can enter deletion comparison without a continuing directory ID.
        RequireContinuity(snapshot.Left.Header.ObservedRoot, head.Left.Header.ObservedRoot);
        RequireContinuity(snapshot.Right.Header.ObservedRoot, head.Right.Header.ObservedRoot);
        if (!snapshot.Metadata.SelectiveComparison &&
            snapshot.Metadata.CompareMode == CompareMode.Checksum && head.Metadata.CompareMode != CompareMode.Checksum)
            return null;

        return head;

        static void RequireContinuity(ObservedSyncRoot? observed, ObservedSyncRoot? previous)
        {
            if (observed is null || previous is null ||
                observed.Present && previous.Present &&
                (string.IsNullOrWhiteSpace(observed.DirectoryIdentity) || observed.DirectoryIdentity != previous.DirectoryIdentity))
                throw new InvalidDataException("A two-way root was replaced or cannot be identified. Restore the original folder or configure a new pair, then select Refresh in Review.");
        }
    }

    internal static bool PathEquals(string left, string right) =>
        string.Equals(Path.TrimEndingDirectorySeparator(left.Replace('/', '\\')),
            Path.TrimEndingDirectorySeparator(right.Replace('/', '\\')), StringComparison.OrdinalIgnoreCase);
}
