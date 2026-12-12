namespace AegisSync.Application;

// Loads a persisted plan as the input to review or admission.
public interface ISyncPlanReader
{
    Task<SyncPlan> ReadAsync(string sourcePath, CancellationToken cancellationToken = default);
}
