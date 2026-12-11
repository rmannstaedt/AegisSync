namespace AegisSync.Application;

public interface IStagedPlanExecutor
{
    Task ExecuteAsync(
        JobHandle job,
        string endpointJobsFolder,
        CancellationToken cancellationToken = default);
}

public interface IEndpointPreconditionedStagedPlanExecutor : IStagedPlanExecutor
{
    bool NeedsCopyBatchDelivery(string runId) => false;

    Task ExecuteAsync(
        JobHandle job,
        string endpointJobsFolder,
        EndpointExecutionDispatchPreconditions dispatchPreconditions,
        CancellationToken cancellationToken = default);
}
