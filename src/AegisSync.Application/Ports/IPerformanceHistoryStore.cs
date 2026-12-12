namespace AegisSync.Application;

// Stores observed execution costs separately from the durable job outcome.
public interface IPerformanceHistoryStore
{
    Task<PerformanceHistoryRecord?> TryLoadAsync(
        PerformanceHistoryKey key,
        CancellationToken cancellationToken);

    Task SaveObservationAsync(
        PerformanceObservation observation,
        CancellationToken cancellationToken);
}
