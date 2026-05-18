namespace AegisSync.Application;

public interface ISyncPlanReader
{
    Task<SyncPlan> ReadAsync(string sourcePath, CancellationToken cancellationToken = default);
}
