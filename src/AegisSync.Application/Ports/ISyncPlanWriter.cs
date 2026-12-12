namespace AegisSync.Application;

// Publishes the plan artifact that review and admission refer to by revision.
public interface ISyncPlanWriter
{
    Task WriteAsync(SyncPlan plan, string outputPath, CancellationToken cancellationToken = default);
}
