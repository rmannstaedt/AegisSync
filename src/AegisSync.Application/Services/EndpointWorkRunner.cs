namespace AegisSync.Application;

// Claims and processes one endpoint request from its assigned spool.
public interface IEndpointWorkProcessor
{
    Task<ProcessOutcome?> ProcessOneAsync(
        string endpointJobsFolder,
        EndpointIdentity endpointId,
        IPathAllowlist allowlist,
        CancellationToken cancellationToken = default);

    Task<ProcessOutcome?> ProcessWithSlotAsync(string endpointJobsFolder, EndpointIdentity endpointId,
        IPathAllowlist allowlist, Func<TimeSpan, CancellationToken, Task> waitOutsideSlot, CancellationToken ct) =>
        ProcessOneAsync(endpointJobsFolder, endpointId, allowlist, ct);
}

// Runs concurrent endpoint work and drains the worker tasks before returning spool ownership.
public sealed class EndpointWorkRunner
{
    private readonly IEndpointWorkProcessor _endpointWork;
    private readonly TimeSpan _idlePollInterval;
    private readonly int _maxConcurrentWork;

    public event Action<ProcessOutcome>? OnProcessed;

    public EndpointWorkRunner(
        IEndpointWorkProcessor endpointWork,
        TimeSpan? idlePollInterval = null,
        int maxConcurrentWork = 4)
    {
        _endpointWork = endpointWork;
        _idlePollInterval = idlePollInterval ?? TimeSpan.FromMilliseconds(500);
        _maxConcurrentWork = Math.Max(1, maxConcurrentWork);
    }

    public async Task RunAsync(
        string endpointJobsFolder,
        EndpointIdentity endpointId,
        IPathAllowlist allowlist,
        CancellationToken cancellationToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var stopping = lifetime.Token;
        // Bound live scan sessions separately from executing work. The endpoint keeps
        // ownership of the claimed request throughout a parked scan.
        var maxOutstanding = _maxConcurrentWork + 32;
        using var slots = new SemaphoreSlim(_maxConcurrentWork, _maxConcurrentWork);
        var active = new List<Task<ProcessOutcome?>>();

        async Task WaitOutsideSlot(TimeSpan delay, CancellationToken token)
        {
            slots.Release();
            try { await Task.Delay(delay, token); }
            finally
            {
                // Reacquire before the scheduler takes the volume lane. Even cancellation
                // returns with a balanced slot for the worker's finally block.
                await slots.WaitAsync(CancellationToken.None);
            }
        }

        async Task<ProcessOutcome?> ProcessAsync()
        {
            try
            {
                var outcome = await _endpointWork.ProcessWithSlotAsync(
                    endpointJobsFolder, endpointId, allowlist, WaitOutsideSlot, stopping);
                if (outcome is null || outcome.Status == EndpointOperationStatus.Running)
                {
                    await Task.Delay(_idlePollInterval, stopping);
                    return null;
                }
                return outcome;
            }
            finally { slots.Release(); }
        }

        try
        {
            while (!stopping.IsCancellationRequested)
            {
                if (active.Count >= maxOutstanding)
                    await Task.WhenAny(active).WaitAsync(stopping);
                await slots.WaitAsync(stopping);
                try
                {
                    for (var index = active.Count - 1; index >= 0; index--)
                    {
                        var task = active[index];
                        if (!task.IsCompleted)
                            continue;
                        active.RemoveAt(index);
                        if (await task is { } outcome)
                            OnProcessed?.Invoke(outcome);
                    }
                    stopping.ThrowIfCancellationRequested();
                }
                catch
                {
                    slots.Release();
                    throw;
                }
                active.Add(ProcessAsync());
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        finally
        {
            await lifetime.CancelAsync();
            try { await Task.WhenAll(active); }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        }
    }
}
