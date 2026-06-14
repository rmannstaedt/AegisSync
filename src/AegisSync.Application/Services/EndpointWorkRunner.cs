namespace AegisSync.Application;

public interface IEndpointWorkProcessor
{
    Task<ProcessOutcome?> ProcessOneAsync(
        string endpointJobsFolder,
        EndpointIdentity endpointId,
        IPathAllowlist allowlist,
        CancellationToken cancellationToken = default);
}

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
        var active = new List<Task<ProcessOutcome?>>();
        while (!cancellationToken.IsCancellationRequested)
        {
            while (active.Count < _maxConcurrentWork)
            {
                active.Add(_endpointWork.ProcessOneAsync(
                    endpointJobsFolder,
                    endpointId,
                    allowlist,
                    cancellationToken));
            }

            Task<ProcessOutcome?> completed;
            try
            {
                completed = await Task.WhenAny(active).WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            active.Remove(completed);

            ProcessOutcome? outcome;
            try { outcome = await completed; }
            catch (OperationCanceledException) { return; }

            if (outcome is null || outcome.Status == EndpointOperationStatus.Running)
            {
                try { await Task.Delay(_idlePollInterval, cancellationToken); }
                catch (OperationCanceledException) { return; }

                continue;
            }

            OnProcessed?.Invoke(outcome);
        }
    }
}
