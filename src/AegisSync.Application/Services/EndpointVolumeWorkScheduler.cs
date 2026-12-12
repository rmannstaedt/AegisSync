using System.Collections.Concurrent;

namespace AegisSync.Application;

// Queues endpoint work under the appropriate storage lane.
public interface IEndpointVolumeWorkScheduler
{
    Task<T> RunAsync<T>(
        EndpointVolumeWorkItem item,
        Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default);
}

// Represents one endpoint volume work entry within its batch.
public sealed record EndpointVolumeWorkItem(
    EndpointOperationId OperationId,
    EndpointOperationKind OperationKind,
    string LocalPath,
    EndpointVolumeWorkLaneKind LaneKind = EndpointVolumeWorkLaneKind.Default);

// Defines the recognized kinds for endpoint volume work lane.
public enum EndpointVolumeWorkLaneKind
{
    Default,
    MetadataEnumeration,
    ContentHash
}

// Defines the states for endpoint volume work schedule.
public enum EndpointVolumeWorkScheduleState
{
    Queued,
    Running,
    Completed,
    Failed,
    Cancelled
}

// Reports a storage lane transition for progress observation.
public sealed record EndpointVolumeWorkScheduleEvent(
    EndpointOperationId OperationId,
    EndpointOperationKind OperationKind,
    string LocalPath,
    string LaneKey,
    EndpointVolumeWorkScheduleState State,
    string? Message = null);

// Limits endpoint-local storage contention with separate metadata and content lanes.
public sealed class EndpointVolumeWorkScheduler : IEndpointVolumeWorkScheduler
{
    private readonly IEndpointVolumeIdentityResolver _volumeIdentityResolver;
    private readonly SemaphoreSlim _contentConcurrency;
    private readonly SemaphoreSlim _metadataConcurrency;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _lanes = new(StringComparer.OrdinalIgnoreCase);

    public EndpointVolumeWorkScheduler(
        IEndpointVolumeIdentityResolver volumeIdentityResolver,
        int maxConcurrentLanes = 4)
    {
        _volumeIdentityResolver = volumeIdentityResolver;
        var boundedLanes = Math.Max(1, maxConcurrentLanes);
        _contentConcurrency = new SemaphoreSlim(boundedLanes);
        _metadataConcurrency = new SemaphoreSlim(boundedLanes);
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

        var volumeLaneKey = _volumeIdentityResolver.ResolveLaneKey(item.LocalPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(volumeLaneKey);
        var laneKey = BuildLaneKey(volumeLaneKey, item.LaneKind);

        OnScheduled?.Invoke(new(item.OperationId, item.OperationKind, item.LocalPath, laneKey, EndpointVolumeWorkScheduleState.Queued));
        var lane = _lanes.GetOrAdd(laneKey, _ => new SemaphoreSlim(1, 1));
        await lane.WaitAsync(cancellationToken);
        try
        {
            var concurrency = ConcurrencyFor(item.LaneKind);
            await concurrency.WaitAsync(cancellationToken);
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
                concurrency.Release();
            }
        }
        finally
        {
            lane.Release();
        }
    }

    private SemaphoreSlim ConcurrencyFor(EndpointVolumeWorkLaneKind laneKind) =>
        laneKind == EndpointVolumeWorkLaneKind.MetadataEnumeration
            ? _metadataConcurrency
            : _contentConcurrency;

    private static string BuildLaneKey(string volumeLaneKey, EndpointVolumeWorkLaneKind laneKind) =>
        laneKind == EndpointVolumeWorkLaneKind.Default
            ? volumeLaneKey
            : $"{volumeLaneKey}\u001F{laneKind}";
}

// Runs work immediately for callers that supply their own storage scheduling.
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
