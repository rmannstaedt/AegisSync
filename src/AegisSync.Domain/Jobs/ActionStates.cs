namespace AegisSync.Domain;

// Domain-level predicates for ActionState. Kept in Domain so Application services
// (executor, status, recovery) share a single definition.
public static class ActionStates
{
    // Terminal = no further executor work is required to advance this action.
    // Matches docs/AegisSync-SystemArchitecture.md §11 + the resume policy in
    // ADR-009/ADR-013: failures stay failed unless an explicit retry policy says otherwise.
    public static bool IsTerminal(ActionState state) =>
        state is ActionState.Finalized
            or ActionState.Failed
            or ActionState.Skipped
            or ActionState.DestinationVerificationFailed;
}
