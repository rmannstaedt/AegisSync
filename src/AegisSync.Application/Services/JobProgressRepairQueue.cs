using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace AegisSync.Application;

// Rebuilds compact progress from bounded journal pages outside interactive status requests.
public sealed class JobProgressRepairQueue(IJobRunStore store, ILogger<JobProgressRepairQueue> logger)
{
    private readonly Channel<string> _queue = Channel.CreateBounded<string>(new BoundedChannelOptions(64)
    {
        SingleReader = true
    });
    private readonly HashSet<string> _scheduled = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _lastFailure = new(StringComparer.Ordinal);

    public void Request(string runId)
    {
        lock (_scheduled)
        {
            if (_lastFailure.TryGetValue(runId, out var failure))
            {
                if (TimeProvider.System.GetElapsedTime(failure) < TimeSpan.FromSeconds(5))
                    return;
                _lastFailure.Remove(runId);
            }

            if (_scheduled.Add(runId) && !_queue.Writer.TryWrite(runId))
                _scheduled.Remove(runId);
        }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await foreach (var runId in _queue.Reader.ReadAllAsync(cancellationToken))
        {
            try
            {
                await using var writer = await store.TryAcquireRunWriterAsync(runId, cancellationToken);
                if (writer is null)
                    continue;
                var metadata = await store.ReadMetadataAsync(runId, cancellationToken);
                var current = await store.ReadProgressAsync(runId, cancellationToken);
                if (current?.Matches(metadata) == true)
                    continue;

                var job = await store.LoadJobAsync(runId, cancellationToken);
                if (job.EventLog is ProgressTrackingActionEventLog progress)
                    await progress.RebuildAsync(job.Metadata, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                       or System.Text.Json.JsonException or NotSupportedException)
            {
                logger.LogWarning(ex, "Progress checkpoint repair for run {RunId} will retry", runId);
                lock (_scheduled)
                {
                    if (_lastFailure.Count >= 128)
                        _lastFailure.Remove(_lastFailure.MinBy(pair => pair.Value).Key);
                    _lastFailure[runId] = TimeProvider.System.GetTimestamp();
                }
            }
            finally
            {
                lock (_scheduled)
                    _scheduled.Remove(runId);
            }
        }
    }
}
