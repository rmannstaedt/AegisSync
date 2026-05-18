namespace AegisSync.Application;

public interface ISyncPlanWriter
{
    Task WriteAsync(SyncPlan plan, string outputPath, CancellationToken cancellationToken = default);
}
