namespace AegisSync.Application;

public delegate Task StagedScheduledActionExecutor(
    SyncAction action,
    CancellationToken cancellationToken);

// Defines when work may advance and how it observes operator control.
public interface IStagedExecutionScheduler
{
    Task ExecuteAsync(
        JobHandle job,
        IReadOnlyList<SyncAction> actions,
        StagedScheduledActionExecutor executeActionAsync,
        CancellationToken cancellationToken = default);
}

// Advances actions in approved order and observes control before starting another action.
public sealed class SequentialStagedExecutionScheduler : IStagedExecutionScheduler
{
    private readonly IJobPauseController? _pauseController;

    public SequentialStagedExecutionScheduler(IJobPauseController? pauseController = null)
    {
        _pauseController = pauseController;
    }

    public async Task ExecuteAsync(
        JobHandle job,
        IReadOnlyList<SyncAction> actions,
        StagedScheduledActionExecutor executeActionAsync,
        CancellationToken cancellationToken = default)
    {
        foreach (var action in actions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await WaitForControlGateAsync(job.RunId, cancellationToken);
            await executeActionAsync(action, cancellationToken);
        }
    }

    private async Task WaitForControlGateAsync(string runId, CancellationToken cancellationToken)
    {
        // ADR-016: honor soft pause/cancel between actions.
        if (_pauseController is null)
            return;

        if (_pauseController.IsCancelRequested(runId))
            throw new OperationCanceledException("Cancelled via control channel.");

        await _pauseController.WaitWhilePausedAsync(runId, cancellationToken);

        if (_pauseController.IsCancelRequested(runId))
            throw new OperationCanceledException("Cancelled via control channel.");
    }
}
