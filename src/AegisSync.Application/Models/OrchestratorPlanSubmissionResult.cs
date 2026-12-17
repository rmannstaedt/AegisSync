namespace AegisSync.Application;

// Distinguishes submitted work, a deferred observation and an unsuccessful admission.
public sealed record OrchestratorPlanSubmissionResult
{
    public required bool Succeeded { get; init; }
    public string? WaitingForFile { get; init; }
    public bool IsDeferred { get; init; }
    public required string RunId { get; init; }
    public string? JobFolder { get; init; }
    public string? Message { get; init; }
    public RunReportSummary? Summary { get; init; }

    public static OrchestratorPlanSubmissionResult Success(JobHandle job, RunReport report) => new()
    {
        Succeeded = true,
        RunId = job.RunId,
        JobFolder = job.JobFolder,
        Summary = report.Summary,
        Message = "Job completed."
    };

    public static OrchestratorPlanSubmissionResult Running(JobHandle job, RunReport? report, string message) => new()
    {
        Succeeded = true,
        IsDeferred = true,
        RunId = job.RunId,
        JobFolder = job.JobFolder,
        Summary = report?.Summary,
        Message = message
    };

    public static OrchestratorPlanSubmissionResult Failure(string runId, string message, string? jobFolder = null) => new()
    {
        Succeeded = false,
        RunId = runId,
        JobFolder = jobFolder,
        Message = message
    };
}
