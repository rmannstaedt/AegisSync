namespace AegisSync.Application;

public sealed class EndpointWorkRunner
{
    private readonly EndpointWorkService _endpointWork;
    private readonly TimeSpan _idlePollInterval;

    public event Action<ProcessOutcome>? OnProcessed;

    public EndpointWorkRunner(EndpointWorkService endpointWork, TimeSpan? idlePollInterval = null)
    {
        _endpointWork = endpointWork;
        _idlePollInterval = idlePollInterval ?? TimeSpan.FromMilliseconds(500);
    }

    public async Task RunAsync(
        string endpointJobsFolder,
        EndpointIdentity endpointId,
        IPathAllowlist allowlist,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            ProcessOutcome? outcome = null;
            try
            {
                outcome = await _endpointWork.ProcessOneAsync(
                    endpointJobsFolder,
                    endpointId,
                    allowlist,
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (outcome is not null)
            {
                OnProcessed?.Invoke(outcome);
                continue;
            }

            try { await Task.Delay(_idlePollInterval, cancellationToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
