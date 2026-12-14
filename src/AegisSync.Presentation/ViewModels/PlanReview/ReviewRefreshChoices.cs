namespace AegisSync.Presentation;

// Carries draft choices between preparations without reusing action IDs or approval revisions.
internal sealed class ReviewRefreshChoices
{
    private readonly Dictionary<string, PairChoices> _drafts = new(StringComparer.Ordinal);

    // Visible plans supersede their earlier drafts. Absent pairs retain their last compatible draft.
    public void Capture(PlanReviewStepViewModel review, IReadOnlyList<WizardPair> pairs)
    {
        RetainBoundPairs(pairs);
        var pairsById = pairs.ToDictionary(pair => pair.Id, StringComparer.Ordinal);
        var actionsByPlan = review.Actions.ToLookup(action => action.PlanIndex);
        foreach (var source in review.Review.Plans)
        {
            if (source.FolderPairId is not { } pairId || !pairsById.TryGetValue(pairId, out var pair))
                continue;

            if (source.Plan.SyncMode == nameof(SyncMode.TwoWay))
            {
                _drafts[pair.Id] = new(pair, PreviousReview: new(source.PlanPath, [], source.Plan.PlanRevision),
                    IsDirectionalReview: source.Plan.AllowsSkip);
                continue;
            }

            var actions = actionsByPlan[source.PlanIndex]
                .Where(action => action.Reason != nameof(ActionReason.NameConflict))
                .GroupBy(action => Key(action.RelativePath, action.Type))
                .Where(group => group.Count() == 1)
                .ToDictionary(group => group.Key, group => group.Single().Approval);
            _drafts[pair.Id] = new(pair, Approvals: actions);
        }
    }

    public IReadOnlyDictionary<string, PlanApprovalRequestDto> PreviousTwoWayReviews() =>
        _drafts.Where(entry => entry.Value.PreviousReview is not null)
            .ToDictionary(entry => entry.Key, entry => entry.Value.PreviousReview!, StringComparer.Ordinal);

    public IReadOnlyList<TwoWayChoiceDto>? DirectionsFor(
        WizardPair pair, IReadOnlyDictionary<string, IReadOnlyList<TwoWayChoiceDto>>? requested) =>
        BoundDraft(pair) is { } draft
            ? requested?.GetValueOrDefault(pair.Id) ?? (draft.IsDirectionalReview ? [] : null)
            : null;

    public IReadOnlyList<TwoWayChoiceDto> BuildDirectionRequest(string pairId, IEnumerable<TwoWayChoiceDto> changes)
    {
        var draft = _drafts[pairId];
        var skipped = draft.Approvals?.Where(item => item.Value == nameof(PlanActionApproval.Ignore))
            .Select(item => new TwoWayChoiceDto(item.Key.Item1.Value, item.Key.Item2, nameof(TwoWayChoice.Skip))) ?? [];
        return skipped.Concat(changes).ToArray();
    }

    public void RetainBoundPairs(IReadOnlyList<WizardPair> pairs)
    {
        var current = pairs.ToDictionary(pair => pair.Id, StringComparer.Ordinal);
        foreach (var (id, draft) in _drafts.ToArray())
            if (!current.TryGetValue(id, out var pair) || !SamePair(draft.Pair, pair))
                _drafts.Remove(id);
    }

    public void ForgetPreparedPair(string pairId) => _drafts.Remove(pairId);

    public PlanResultDto Apply(WizardPair pair, PlanResultDto plan)
    {
        if (plan.SyncMode == nameof(SyncMode.TwoWay) || BoundDraft(pair)?.Approvals is not { } approvals)
            return plan;

        return plan with
        {
            Actions = plan.Actions.Select(action =>
                approvals.TryGetValue(Key(action.RelativePath, action.Type), out var approval) &&
                action.Reason != nameof(ActionReason.NameConflict) && action.Approval != approval
                    ? action with { Approval = approval }
                    : action).ToArray()
        };
    }

    private PairChoices? BoundDraft(WizardPair pair) =>
        _drafts.TryGetValue(pair.Id, out var draft) && SamePair(draft.Pair, pair) ? draft : null;

    private static bool SamePair(WizardPair previous, WizardPair current) =>
        previous.SyncMode == current.SyncMode && previous.CompareMode == current.CompareMode &&
        previous.DeletePolicy == current.DeletePolicy &&
        SameRoot(previous.LeftPath, current.LeftPath) && SameRoot(previous.RightPath, current.RightPath) &&
        string.Equals(previous.LeftEndpointId, current.LeftEndpointId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(previous.RightEndpointId, current.RightEndpointId, StringComparison.OrdinalIgnoreCase);

    private static bool SameRoot(string previous, string current) => string.Equals(
        Path.TrimEndingDirectorySeparator(previous.Replace('/', '\\')),
        Path.TrimEndingDirectorySeparator(current.Replace('/', '\\')), StringComparison.OrdinalIgnoreCase);

    // Files can change from CopyNew to CopyOverwrite and still accept the same include or skip choice.
    private static (RelativeFilePath Path, bool IsDirectory) Key(string path, string type) =>
        (path == "." ? RelativeFilePath.ConfiguredRoot : RelativeFilePath.Parse(path),
            type is nameof(SyncActionType.CreateDirectory) or nameof(SyncActionType.RemoveEmptyDirectory));

    private sealed record PairChoices(
        WizardPair Pair,
        IReadOnlyDictionary<(RelativeFilePath, bool), string>? Approvals = null,
        PlanApprovalRequestDto? PreviousReview = null,
        bool IsDirectionalReview = false);
}
