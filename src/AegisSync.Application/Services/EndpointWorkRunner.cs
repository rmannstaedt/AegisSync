namespace AegisSync.Application;

// Claims and processes one endpoint request from its assigned spool.
public interface IEndpointWorkProcessor
{
    Task<ProcessOutcome?> ProcessOneAsync(
        string endpointJobsFolder,
        EndpointIdentity endpointId,
        IPathAllowlist allowlist,
        CancellationToken cancellationToken = default);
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
        var active = new List<Task<ProcessOutcome?>>();
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                while (active.Count < _maxConcurrentWork && !stopping.IsCancellationRequested)
                {
                    active.Add(_endpointWork.ProcessOneAsync(endpointJobsFolder, endpointId, allowlist, stopping));
                }

                stopping.ThrowIfCancellationRequested();
                var completed = await Task.WhenAny(active).WaitAsync(stopping);
                active.Remove(completed);
                var outcome = await completed;

                if (outcome is null || outcome.Status == EndpointOperationStatus.Running)
                    await Task.Delay(_idlePollInterval, stopping);
                else
                    OnProcessed?.Invoke(outcome);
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
