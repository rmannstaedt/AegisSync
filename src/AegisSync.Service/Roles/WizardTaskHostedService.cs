namespace AegisSync.Service.Roles;

// Connects host startup and shutdown to wizard task recovery and cancellation.
public sealed class WizardTaskHostedService(WizardTaskService tasks, ISetupWorkGate gate,
    ILogger<WizardTaskHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                if (!tasks.NeedsReconciliation) continue;
                await using var lease = await gate.EnterAsync(stoppingToken);
                await tasks.ReconcileReviewsAsync(null, false, stoppingToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                logger.LogWarning(ex, "Review ownership unavailable. Preserving preparation records for retry.");
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await tasks.StopAsync(cancellationToken);
    }
}
