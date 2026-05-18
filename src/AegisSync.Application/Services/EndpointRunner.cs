namespace AegisSync.Application;

// Long-running watcher: drains markers until cancelled. Phase 5 in-process loop;
// the same loop becomes the body of the Phase 6 endpoint service-host.
public sealed class EndpointRunner
{
    private readonly EndpointService _endpoint;
    private readonly TimeSpan _idlePollInterval;

    public event Action<ProcessOutcome>? OnProcessed;

    public EndpointRunner(EndpointService endpoint, TimeSpan? idlePollInterval = null)
    {
        _endpoint = endpoint;
        _idlePollInterval = idlePollInterval ?? TimeSpan.FromMilliseconds(500);
    }

    public async Task RunAsync(
        string endpointJobsFolder,
        IPathAllowlist allowlist,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            ProcessOutcome? outcome = null;
            try
            {
                outcome = await _endpoint.ProcessOneAsync(endpointJobsFolder, allowlist, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (outcome is not null)
            {
                OnProcessed?.Invoke(outcome);
                continue; // drain the next marker immediately
            }

            // No markers available; idle briefly.
            try { await Task.Delay(_idlePollInterval, cancellationToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
