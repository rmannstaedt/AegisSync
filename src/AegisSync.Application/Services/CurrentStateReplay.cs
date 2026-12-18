namespace AegisSync.Application;

// Reconstructs a compact current-state snapshot by replaying the event log.
// Pure function over events; safe to call repeatedly.
public static class CurrentStateReplay
{
    public static async Task<IReadOnlyList<ActionCurrentState>> ReplayAsync(
        SyncPlan plan,
        IActionEventLog eventLog,
        CancellationToken cancellationToken = default)
    {
        var byId = new Dictionary<string, ActionCurrentState>();

        foreach (var action in plan.Actions)
        {
            byId[action.ActionId] = new ActionCurrentState
            {
                ActionId = action.ActionId,
                State = ActionState.Approved
            };
        }

        await foreach (var ev in eventLog.ReadAllAsync(cancellationToken))
        {
            if (!IsReplayable(ev))
                continue;

            if (byId.ContainsKey(ev.ActionId))
                byId[ev.ActionId] = Project(ev);
        }

        return [.. byId.Values];
    }

    internal static ActionCurrentState Project(ActionEvent ev) => new()
    {
        ActionId = ev.ActionId, State = ev.ToState, LastTransitionAt = ev.Timestamp,
        LastMessage = ev.Message, TransferProof = EndpointCompletionEvidence.ReadFinalization(ev)
    };

    internal static bool IsReplayable(ActionEvent ev) => !IsLegacyStillRunningFailureArtifact(ev);

    private static bool IsLegacyStillRunningFailureArtifact(ActionEvent ev)
    {
        if (ev.ToState != ActionState.Failed)
            return false;

        if (ContainsStillRunningMessage(ev.Message))
            return true;

        return ev.Details is not null &&
               ev.Details.TryGetValue("error", out var error) &&
               ContainsStillRunningMessage(error);
    }

    private static bool ContainsStillRunningMessage(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Contains("still running or not yet observable", StringComparison.OrdinalIgnoreCase);
}
