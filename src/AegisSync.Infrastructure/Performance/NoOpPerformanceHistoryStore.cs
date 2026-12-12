namespace AegisSync.Infrastructure;

// Disables history collection for callers that only need the current run.
public sealed class NoOpPerformanceHistoryStore : IPerformanceHistoryStore
{
    public static NoOpPerformanceHistoryStore Instance { get; } = new();

    private NoOpPerformanceHistoryStore()
    {
    }

    public Task<PerformanceHistoryRecord?> TryLoadAsync(
        PerformanceHistoryKey key,
        CancellationToken cancellationToken) =>
        Task.FromResult<PerformanceHistoryRecord?>(null);

    public Task SaveObservationAsync(
        PerformanceObservation observation,
        CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
