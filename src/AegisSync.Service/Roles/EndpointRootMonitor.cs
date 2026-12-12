namespace AegisSync.Service.Roles;

// Observes spool reachability separately from job or endpoint completion.
public sealed class EndpointRootMonitor(
    EndpointJobRootMap roots, EndpointSpoolAvailability availability, Action<string, string> initialize,
    TimeSpan? interval = null) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(roots.RootsByEndpointId.Select(pair =>
            Task.Run(() => MonitorAsync(pair.Key, pair.Value, stoppingToken), stoppingToken)));

    private async Task MonitorAsync(string endpoint, string root, CancellationToken cancellationToken)
    {
        var baseDelay = interval ?? TimeSpan.FromSeconds(1);
        var failureDelay = baseDelay;
        var initialized = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (!initialized)
                    initialize(endpoint, root);
                if ((File.GetAttributes(root) & FileAttributes.Directory) == 0)
                    throw new IOException("The endpoint exchange root is not a directory.");

                initialized = true;
                failureDelay = baseDelay;
                availability.Set(root, reachable: true);
                await Task.Delay(TimeSpan.FromTicks(baseDelay.Ticks * 5), cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                if (initialized)
                    Console.Error.WriteLine($"[orchestrator] Endpoint {endpoint} unavailable: {ex.Message}");
                initialized = false;
                availability.Set(root, reachable: false);
                await Task.Delay(failureDelay, cancellationToken);
                failureDelay = TimeSpan.FromTicks(Math.Min(TimeSpan.FromSeconds(30).Ticks, failureDelay.Ticks * 2));
            }
        }
    }
}
