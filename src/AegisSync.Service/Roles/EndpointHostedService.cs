namespace AegisSync.Service.Roles;

public sealed class EndpointServiceOptions
{
    public required string JobsFolder { get; init; }
    public required string EndpointId { get; init; }
    public required string[] AllowlistRoots { get; init; }
}

/// <summary>
/// Endpoint-role hosted service. Runs durable endpoint-work requests and compatibility
/// ready markers until the host stops.
/// </summary>
public sealed class EndpointHostedService : BackgroundService
{
    private readonly EndpointServiceOptions _options;
    private readonly EndpointRunner _runner;
    private readonly EndpointWorkRunner _workRunner;
    private readonly EndpointRecoveryService _recoveryService;
    private readonly EndpointWorkRecoveryService _workRecoveryService;

    public EndpointHostedService(
        EndpointServiceOptions options,
        EndpointRunner runner,
        EndpointWorkRunner workRunner,
        EndpointRecoveryService recoveryService,
        EndpointWorkRecoveryService workRecoveryService)
    {
        _options = options;
        _runner = runner;
        _workRunner = workRunner;
        _recoveryService = recoveryService;
        _workRecoveryService = workRecoveryService;

        _runner.OnProcessed += outcome =>
        {
            Console.WriteLine(
                $"[{DateTimeOffset.Now:HH:mm:ss}] " +
                $"run={outcome.RunId ?? "?"} " +
                $"action={outcome.ActionId ?? "?"} " +
                $"status={outcome.Status}" +
                $"{(string.IsNullOrEmpty(outcome.Message) ? "" : $" — {outcome.Message}")}");
        };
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
            : new PathAllowlist(_options.AllowlistRoots);
        var endpointId = EndpointIdentity.Parse(_options.EndpointId);

        Console.WriteLine("Endpoint service started.");
        Console.WriteLine($"Endpoint id: {_options.EndpointId}");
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
                Console.WriteLine("[endpoint] Marker recovery: no abandoned items.");
            }
            else
            {
                foreach (var item in report.Items)
                    Console.WriteLine($"[endpoint] Abandoned marker run={item.RunId} action={item.ActionId} reason={item.Reason}");
            }

            var workReport = await _workRecoveryService.RecoverAsync(_options.JobsFolder, endpointId, stoppingToken);
            if (workReport.Items.Count == 0)
            {
                Console.WriteLine("[endpoint] Endpoint-work recovery: no abandoned items.");
            }
            else
            {
                foreach (var item in workReport.Items)
                    Console.WriteLine($"[endpoint] Abandoned endpointWork={item.OperationId} outcome={item.Outcome}");
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[endpoint] Recovery failed: {ex.Message}");
        }

        Console.WriteLine("Waiting for endpoint work and compatibility ready markers ... (Ctrl+C to stop)");

        try
        {
            await Task.WhenAll(
                _workRunner.RunAsync(_options.JobsFolder, endpointId, pathPolicy, stoppingToken),
                _runner.RunAsync(_options.JobsFolder, pathPolicy, stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown via stoppingToken.
        }

        Console.WriteLine("Endpoint service stopped.");
    }
}
