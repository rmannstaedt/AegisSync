namespace AegisSync.Service.Roles;

public sealed class OrchestratorServiceOptions
{
    public string DurableRole { get; init; } = "orchestrator";
    public string CompatibilityRole { get; init; } = "master";
}

public sealed class OrchestratorHostedService : IHostedService
{
    private readonly MasterHostedService _masterHostedService;

    public OrchestratorHostedService(MasterHostedService masterHostedService) =>
        _masterHostedService = masterHostedService;

    public Task StartAsync(CancellationToken cancellationToken) =>
        _masterHostedService.StartAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) =>
        _masterHostedService.StopAsync(cancellationToken);
}
