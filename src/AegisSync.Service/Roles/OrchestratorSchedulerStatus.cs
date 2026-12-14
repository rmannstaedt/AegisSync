namespace AegisSync.Service.Roles;

// Each loop publishes an immutable sample. A missed scan retains its last successful timestamp.
internal sealed class OrchestratorSchedulerStatus
{
    public const int SubmissionCapacity = 4;
    public const int ObservationCapacity = 4;
    private volatile SchedulerSample _submissions = new(SubmissionCapacity, 0, 0, null, 0);
    private volatile SchedulerSample _observations = new(ObservationCapacity, 0, 0, null, 0);

    public SchedulerSnapshot Snapshot => new(_submissions, _observations);

    public void SubmissionPoll(int active, int candidates) =>
        _submissions = new(SubmissionCapacity, active, candidates, DateTimeOffset.UtcNow, 0);

    public void SubmissionScanFailed(int active, int failures) =>
        _submissions = _submissions with { Active = active, ConsecutiveScanFailures = failures };

    public void ObservationPoll(int active, int candidates) =>
        _observations = new(ObservationCapacity, active, candidates, DateTimeOffset.UtcNow, 0);
}
