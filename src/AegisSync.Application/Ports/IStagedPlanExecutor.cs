namespace AegisSync.Application;

// Executes admitted plan actions and records action transitions for progress and recovery.
public interface IStagedPlanExecutor
{
    Task ExecuteAsync(
        JobHandle job,
        string endpointJobsFolder,
        CancellationToken cancellationToken = default);
}

// Runs endpoint batches only with the orchestrator's dispatch preconditions.
public interface IEndpointPreconditionedStagedPlanExecutor : IStagedPlanExecutor
{
    bool NeedsCopyBatchDelivery(string runId) => false;

    Task ExecuteAsync(
        JobHandle job,
        string endpointJobsFolder,
        EndpointExecutionDispatchPreconditions dispatchPreconditions,
        CancellationToken cancellationToken = default);
}
