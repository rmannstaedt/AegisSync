namespace AegisSync.Application;

public static class JobOutcomeClassifier
{
    public static JobStatus TerminalStatusFor(RunReport report) =>
        report.Actions.Any(IsFailedOutcome) ? JobStatus.Failed : JobStatus.Completed;

    private static bool IsFailedOutcome(ActionReportEntry entry) =>
        entry.FinalState switch
        {
            ActionState.Failed or ActionState.DestinationVerificationFailed => true,
            ActionState.Skipped => entry.Approval != PlanActionApproval.Ignore,
            _ => false
        };
}
