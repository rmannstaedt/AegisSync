namespace AegisSync.Service.Roles;

// Runs progress checkpoint repair for the lifetime of the Orchestrator host.
public sealed class JobProgressRepairHostedService(JobProgressRepairQueue repairs) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => repairs.RunAsync(stoppingToken);
}
