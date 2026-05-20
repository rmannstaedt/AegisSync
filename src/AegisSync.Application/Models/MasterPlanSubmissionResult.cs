namespace AegisSync.Application;

public sealed record MasterPlanSubmissionResult
{
    public required bool Succeeded { get; init; }
    public required string RunId { get; init; }
    public string? JobFolder { get; init; }
    public string? Message { get; init; }
    public RunReportSummary? Summary { get; init; }

    public static MasterPlanSubmissionResult Success(JobHandle job, RunReport report) => new()
    {
        Succeeded = true,
        RunId = job.RunId,
        JobFolder = job.JobFolder,
        Summary = report.Summary,
        Message = "Job completed."
    };

    public static MasterPlanSubmissionResult Failure(string runId, string message, string? jobFolder = null) => new()
    {
        Succeeded = false,
        RunId = runId,
        JobFolder = jobFolder,
        Message = message
    };
}
