using System.Collections.Concurrent;

namespace AegisSync.Application;

public interface IEndpointVolumeWorkScheduler
{
    Task<T> RunAsync<T>(
        EndpointVolumeWorkItem item,
        Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default);
}

public sealed record EndpointVolumeWorkItem(
    EndpointOperationId OperationId,
    EndpointOperationKind OperationKind,
    string LocalPath);

public enum EndpointVolumeWorkScheduleState
{
    Queued,
    Running,
    Completed,
    Failed,
    Cancelled
}

public sealed record EndpointVolumeWorkScheduleEvent(
    EndpointOperationId OperationId,
    EndpointOperationKind OperationKind,
    string LocalPath,
    string LaneKey,
    EndpointVolumeWorkScheduleState State,
    string? Message = null);

public sealed class EndpointVolumeWorkScheduler : IEndpointVolumeWorkScheduler
{
    private readonly IEndpointVolumeIdentityResolver _volumeIdentityResolver;
    private readonly SemaphoreSlim _concurrency;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _lanes = new(StringComparer.OrdinalIgnoreCase);

    public EndpointVolumeWorkScheduler(
        IEndpointVolumeIdentityResolver volumeIdentityResolver,
        int maxConcurrentLanes = 4)
    {
        _volumeIdentityResolver = volumeIdentityResolver;
        _concurrency = new SemaphoreSlim(Math.Max(1, maxConcurrentLanes));
    }

    public event Action<EndpointVolumeWorkScheduleEvent>? OnScheduled;

    public async Task<T> RunAsync<T>(
        EndpointVolumeWorkItem item,
        Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentException.ThrowIfNullOrWhiteSpace(item.LocalPath);

        var laneKey = _volumeIdentityResolver.ResolveLaneKey(item.LocalPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(laneKey);

        OnScheduled?.Invoke(new(item.OperationId, item.OperationKind, item.LocalPath, laneKey, EndpointVolumeWorkScheduleState.Queued));
        var lane = _lanes.GetOrAdd(laneKey, _ => new SemaphoreSlim(1, 1));
        await lane.WaitAsync(cancellationToken);
        try
        {
            await _concurrency.WaitAsync(cancellationToken);
            try
            {
                OnScheduled?.Invoke(new(item.OperationId, item.OperationKind, item.LocalPath, laneKey, EndpointVolumeWorkScheduleState.Running));
                var result = await work(cancellationToken);
                OnScheduled?.Invoke(new(item.OperationId, item.OperationKind, item.LocalPath, laneKey, EndpointVolumeWorkScheduleState.Completed));
                return result;
            }
            catch (OperationCanceledException)
            {
                OnScheduled?.Invoke(new(item.OperationId, item.OperationKind, item.LocalPath, laneKey, EndpointVolumeWorkScheduleState.Cancelled));
                throw;
            }
            catch (Exception ex)
            {
                OnScheduled?.Invoke(new(
                    item.OperationId,
                    item.OperationKind,
                    item.LocalPath,
                    laneKey,
                    EndpointVolumeWorkScheduleState.Failed,
                    ex.Message));
                throw;
            }
            finally
            {
                _concurrency.Release();
            }
        }
        finally
        {
            lane.Release();
        }
    }
}

public sealed class InlineEndpointVolumeWorkScheduler : IEndpointVolumeWorkScheduler
{
    public static InlineEndpointVolumeWorkScheduler Instance { get; } = new();

    private InlineEndpointVolumeWorkScheduler()
    {
    }

    public Task<T> RunAsync<T>(
        EndpointVolumeWorkItem item,
        Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default) =>
        work(cancellationToken);
}
