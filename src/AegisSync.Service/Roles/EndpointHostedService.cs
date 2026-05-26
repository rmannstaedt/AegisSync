namespace AegisSync.Service.Roles;

public sealed class EndpointServiceOptions
{
    public required string JobsFolder { get; init; }
    public required string[] AllowlistRoots { get; init; }
}

/// <summary>
/// Endpoint-role hosted service.  Runs <see cref="EndpointRunner"/> until the host
/// stops, processing ready markers as they arrive.
/// </summary>
public sealed class EndpointHostedService : BackgroundService
{
    private readonly EndpointServiceOptions _options;
    private readonly EndpointRunner _runner;
    private readonly EndpointRecoveryService _recoveryService;

    public EndpointHostedService(
        EndpointServiceOptions options,
        EndpointRunner runner,
        EndpointRecoveryService recoveryService)
    {
        _options = options;
        _runner = runner;
        _recoveryService = recoveryService;

        _runner.OnProcessed += outcome =>
        {
            Console.WriteLine(
                $"[{DateTimeOffset.Now:HH:mm:ss}] " +
                $"run={outcome.RunId ?? "?"} " +
                $"action={outcome.ActionId ?? "?"} " +
                $"status={outcome.Status}" +
                $"{(string.IsNullOrEmpty(outcome.Message) ? "" : $" — {outcome.Message}")}");
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        IPathAllowlist pathPolicy = _options.AllowlistRoots.Length == 0
            ? UnrestrictedEndpointPathPolicy.Instance
            : new PathAllowlist(_options.AllowlistRoots);

        Console.WriteLine("Endpoint service started.");
        Console.WriteLine($"Jobs folder: {_options.JobsFolder}");
        Console.WriteLine(pathPolicy.RestrictedModeEnabled
            ? $"Restricted roots: {string.Join(" | ", pathPolicy.AllowedRoots)}"
            : "Restricted roots: (off)");

        // Phase 7: classify any artifacts in incoming/ + working/ left behind by a prior run
        // before the watcher starts draining new markers.
        Console.WriteLine("[endpoint] Running startup recovery ...");
        try
        {
            var report = await _recoveryService.RecoverAsync(_options.JobsFolder, pathPolicy, stoppingToken);
            if (report.Items.Count == 0)
            {
                Console.WriteLine("[endpoint] Recovery: no abandoned items.");
            }
            else
            {
                foreach (var item in report.Items)
                    Console.WriteLine($"[endpoint] Abandoned run={item.RunId} action={item.ActionId} reason={item.Reason}");
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[endpoint] Recovery failed: {ex.Message}");
        }

        Console.WriteLine("Waiting for markers ... (Ctrl+C to stop)");

        try
        {
            await _runner.RunAsync(_options.JobsFolder, pathPolicy, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown via stoppingToken.
        }

        Console.WriteLine("Endpoint service stopped.");
    }
}
