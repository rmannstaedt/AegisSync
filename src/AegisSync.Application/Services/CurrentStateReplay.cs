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
            if (byId.TryGetValue(ev.ActionId, out var current))
            {
                byId[ev.ActionId] = current with
                {
                    State = ev.ToState,
                    LastTransitionAt = ev.Timestamp,
                    LastMessage = ev.Message
                };
            }
        }

        return [.. byId.Values];
    }
}
