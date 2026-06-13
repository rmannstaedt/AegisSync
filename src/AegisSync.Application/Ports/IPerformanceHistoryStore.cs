namespace AegisSync.Application;

public interface IPerformanceHistoryStore
{
    Task<PerformanceHistoryRecord?> TryLoadAsync(
        PerformanceHistoryKey key,
        CancellationToken cancellationToken);

    Task SaveObservationAsync(
        PerformanceObservation observation,
        CancellationToken cancellationToken);
}
