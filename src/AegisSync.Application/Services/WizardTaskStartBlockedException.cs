namespace AegisSync.Application;

public sealed class WizardTaskStartBlockedException : InvalidOperationException
{
    public WizardTaskStartBlockedException(
        string errorCode,
        string jobStatus,
        string? taskId,
        string message)
        : base(message)
    {
        ErrorCode = errorCode;
        JobStatus = jobStatus;
        TaskId = taskId;
    }

    public string ErrorCode { get; }
    public string JobStatus { get; }
    public string? TaskId { get; }
}
