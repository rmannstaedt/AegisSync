namespace AegisSync.Service.Roles;

// Identifies the local endpoint worker and the roots it is configured to open.
public sealed class EndpointServiceOptions
{
    public required string JobsFolder { get; init; }
    public required string EndpointId { get; init; }
    public required string[] AllowlistRoots { get; init; }
}

// Owns one endpoint spool lease, startup recovery and worker lifetime.
/// <summary>
/// Endpoint-role hosted service. Runs durable endpoint-work requests until the host stops.
/// </summary>
public sealed class EndpointHostedService : BackgroundService
{
    private readonly EndpointServiceOptions _options;
    private readonly EndpointWorkRunner _workRunner;
    private readonly EndpointWorkRecoveryService _workRecoveryService;

    public EndpointHostedService(
        EndpointServiceOptions options,
        EndpointWorkRunner workRunner,
        EndpointWorkRecoveryService workRecoveryService)
    {
        _options = options;
        _workRunner = workRunner;
        _workRecoveryService = workRecoveryService;
        _workRunner.OnProcessed += outcome =>
        {
            Console.WriteLine(
                $"[{DateTimeOffset.Now:HH:mm:ss}] " +
                $"endpointWork={outcome.ActionId ?? "?"} " +
                $"status={outcome.Status}" +
                $"{(string.IsNullOrEmpty(outcome.Message) ? "" : $" — {outcome.Message}")}");
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        IPathAllowlist pathPolicy = _options.AllowlistRoots.Length == 0
            ? UnrestrictedEndpointPathPolicy.Instance
            : new WindowsEndpointPathPolicy(_options.AllowlistRoots);
        var endpointId = EndpointIdentity.Parse(_options.EndpointId);

        Console.WriteLine("Endpoint service started.");
        Console.WriteLine($"Endpoint id: {_options.EndpointId}");
        Console.WriteLine($"Jobs folder: {_options.JobsFolder}");
        Console.WriteLine(pathPolicy.RestrictedModeEnabled
            ? $"Restricted roots: {string.Join(" | ", pathPolicy.AllowedRoots)}"
            : "Restricted roots: (off)");

        Console.WriteLine("[endpoint] Waiting for exclusive spool ownership ...");
        await using var spoolLease = await FileEndpointSpoolLease.EnterAsync(_options.JobsFolder, stoppingToken);
        Console.WriteLine("[endpoint] Running startup recovery ...");
        var delay = TimeSpan.FromSeconds(1);
        while (true)
        {
            try
            {
                var workReport = await _workRecoveryService.RecoverAsync(_options.JobsFolder, endpointId, stoppingToken);
                if (workReport.Items.Count == 0)
                {
                    Console.WriteLine("[endpoint] Endpoint-work recovery: no claimed requests.");
                }
                else
                {
                    foreach (var item in workReport.Items)
                    {
                        Console.WriteLine(
                            $"[endpoint] Recovered endpointWork={item.OperationId} outcome={item.Outcome}" +
                            $"{(string.IsNullOrWhiteSpace(item.Message) ? "" : $" — {item.Message}")}");
                    }
                }
                break;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[endpoint] Recovery failed, retrying: {ex.Message}");
                await Task.Delay(delay, stoppingToken);
                delay = TimeSpan.FromSeconds(Math.Min(30, 2 * delay.TotalSeconds));
            }
        }

        Console.WriteLine("Waiting for endpoint work ... (Ctrl+C to stop)");

        try
        {
            await _workRunner.RunAsync(_options.JobsFolder, endpointId, pathPolicy, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown via stoppingToken.
        }

        Console.WriteLine("Endpoint service stopped.");
    }
}
