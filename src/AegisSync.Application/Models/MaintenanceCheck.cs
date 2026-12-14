namespace AegisSync.Application;

// Cached counts from one bounded worker loop. A submission candidate may still lack its receipt.
public sealed record SchedulerSample(
    int Capacity, int Active, int Candidates, DateTimeOffset? LastPollUtc, int ConsecutiveScanFailures)
{
    internal bool IsCurrent(DateTimeOffset now) =>
        Capacity > 0 && Active >= 0 && Active <= Capacity && Candidates >= 0 && ConsecutiveScanFailures == 0 &&
        LastPollUtc is { } poll && poll <= now && now - poll <= TimeSpan.FromSeconds(15);
}

// Exposes both independent Orchestrator loops without reading the file stores on health requests.
public sealed record SchedulerSnapshot(SchedulerSample Submissions, SchedulerSample Observations);

// Separates accepted work from staged group children that may still be committed by a retry.
public sealed record SubmissionActivity(IReadOnlyList<string> AcceptedRunIds, int AwaitingReceipt);

// Caps the identifiers returned on the local channel while retaining the total number of blockers.
public sealed record ActivitySummary(int Count, IReadOnlyList<string> Examples)
{
    internal static ActivitySummary From(IReadOnlyList<string> ids) => new(ids.Count, ids.Take(10).ToArray());
}

// Work observed under the same lock used by admission, claims and cleanup.
public sealed record MaintenanceActivity(
    ActivitySummary Jobs, ActivitySummary WizardTasks, ActivitySummary Accepted, int AwaitingReceipt);

// An advisory observation cannot reserve a maintenance window or authorize deletion.
public enum MaintenanceState { Unknown, Attention, Busy, Idle }

// The service supplies the observation time so the operator's clock cannot change the assessment.
public sealed record MaintenanceCheck
{
    public required DateTimeOffset ObservedAtUtc { get; init; }
    public required string RecoveryStatus { get; init; }
    public required IReadOnlyDictionary<string, string> EndpointReachability { get; init; }
    public required SchedulerSnapshot Scheduler { get; init; }
    public required MaintenanceActivity? Activity { get; init; }

    public MaintenanceState State
    {
        get
        {
            if (Activity is not { Jobs.Count: >= 0, WizardTasks.Count: >= 0, Accepted.Count: >= 0, AwaitingReceipt: >= 0 } ||
                RecoveryStatus != "complete" || EndpointReachability is null ||
                !EndpointReachability.Keys.Contains(ManagedEndpointRoles.LeftId, StringComparer.OrdinalIgnoreCase) ||
                !EndpointReachability.Keys.Contains(ManagedEndpointRoles.RightId, StringComparer.OrdinalIgnoreCase) ||
                EndpointReachability.Values.Any(value => value != "reachable") ||
                Scheduler?.Submissions?.IsCurrent(ObservedAtUtc) != true ||
                Scheduler.Observations?.IsCurrent(ObservedAtUtc) != true)
                return MaintenanceState.Attention;

            if (Activity.Jobs.Count > 0 || Activity.WizardTasks.Count > 0 || Activity.Accepted.Count > 0)
                return MaintenanceState.Busy;
            if (Activity.AwaitingReceipt > 0)
                return MaintenanceState.Attention;
            return Scheduler.Submissions.Active > 0 || Scheduler.Observations.Active > 0 ||
                Scheduler.Submissions.Candidates > 0 || Scheduler.Observations.Candidates > 0
                ? MaintenanceState.Busy : MaintenanceState.Idle;
        }
    }
}
