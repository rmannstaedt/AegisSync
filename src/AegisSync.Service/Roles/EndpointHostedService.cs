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

    public EndpointHostedService(EndpointServiceOptions options, EndpointRunner runner)
    {
        _options = options;
        _runner = runner;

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
        var allowlist = new PathAllowlist(_options.AllowlistRoots);

        Console.WriteLine("Endpoint service started.");
        Console.WriteLine($"Jobs folder: {_options.JobsFolder}");
        Console.WriteLine($"Allowlist:   {string.Join(" | ", allowlist.AllowedRoots)}");
        Console.WriteLine("Waiting for markers ... (Ctrl+C to stop)");

        try
        {
            await _runner.RunAsync(_options.JobsFolder, allowlist, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown via stoppingToken.
        }

        Console.WriteLine("Endpoint service stopped.");
    }
}
