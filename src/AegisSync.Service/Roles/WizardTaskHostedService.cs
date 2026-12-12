namespace AegisSync.Service.Roles;

// Connects host startup and shutdown to wizard task recovery and cancellation.
public sealed class WizardTaskHostedService : IHostedService
{
    private readonly WizardTaskService _tasks;

    public WizardTaskHostedService(WizardTaskService tasks) => _tasks = tasks;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) =>
        _tasks.StopAsync(cancellationToken);
}
