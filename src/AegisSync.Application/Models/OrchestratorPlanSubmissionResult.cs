namespace AegisSync.Application;

// Only ArchiveRejected may publish a failed submission. A durable job owns its own outcome.
public enum SubmissionClaimDisposition { ArchiveRejected, TrackRunning, Release }

// The queue reader handles the claim, while the terminal report describes the actual run.
public sealed record OrchestratorPlanSubmissionResult
{
    private OrchestratorPlanSubmissionResult() { }

    public required SubmissionClaimDisposition Disposition { get; init; }
    public JobStatus? TerminalStatus { get; private init; }
    public string? WaitingForFile { get; init; }
    public bool IsDeferred => Disposition == SubmissionClaimDisposition.TrackRunning;
    public required string RunId { get; init; }
    public string? JobFolder { get; private init; }
    public string? Message { get; init; }
    public RunReportSummary? Summary { get; private init; }

    public static OrchestratorPlanSubmissionResult Published(JobHandle job, RunReport report, string? message)
    {
        if (report.TerminalStatus is not { } status || !JobStatuses.IsTerminal(status))
            throw new InvalidDataException("A terminal report is required to release a completed job.");
        return new()
        {
            Disposition = SubmissionClaimDisposition.Release,
            TerminalStatus = status,
            RunId = job.RunId,
            JobFolder = job.JobFolder,
            Summary = report.Summary,
            Message = report.UnverifiedReason ?? report.BaselineFailure ?? message ?? $"Job {status}."
        };
    }

    public static OrchestratorPlanSubmissionResult Running(JobHandle job, RunReport? report, string message) => new()
    {
        Disposition = SubmissionClaimDisposition.TrackRunning,
        RunId = job.RunId,
        JobFolder = job.JobFolder,
        Summary = report?.Summary,
        Message = message
    };

    public static OrchestratorPlanSubmissionResult Rejected(string runId, string message) => new()
    {
        Disposition = SubmissionClaimDisposition.ArchiveRejected,
        RunId = runId,
        Message = message
    };
}
