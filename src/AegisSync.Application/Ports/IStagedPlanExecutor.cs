namespace AegisSync.Application;

public interface IStagedPlanExecutor
{
    Task ExecuteAsync(
        JobHandle job,
        string endpointJobsFolder,
        CancellationToken cancellationToken = default);
}
