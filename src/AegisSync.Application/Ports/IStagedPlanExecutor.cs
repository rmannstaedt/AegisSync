namespace AegisSync.Application;

// Execution always carries the validated dispatch evidence, including after replay.
public interface IStagedPlanExecutor
{
    /// <summary>Report an incomplete paired delivery so recovery can finish delivery before polling.</summary>
    bool NeedsCopyBatchDelivery(string runId);

    Task ExecuteAsync(
        JobHandle job,
        string endpointJobsFolder,
        EndpointExecutionDispatchPreconditions dispatchPreconditions,
        CancellationToken cancellationToken = default);
}
