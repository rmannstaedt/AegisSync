namespace AegisSync.Infrastructure;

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
