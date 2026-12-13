namespace AegisSync.Service.Roles;

// Delivers durable control intent independently to each reachable endpoint.
public sealed class OrchestratorControlDelivery(
    DurableJobPauseController control,
    IJobStore jobs,
    IEndpointOperatorControlClient endpoints,
    EndpointCoordinatedStagedExecutorOptions options,
    ILogger<OrchestratorControlDelivery> logger,
    PreparationControlLedger? preparationControl = null,
    WizardTaskService? wizardTasks = null,
    OrchestratorServiceOptions? serviceOptions = null) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var configured = serviceOptions?.EndpointJobRoots.RootsByEndpointId.Keys.Select(EndpointIdentity.Parse) ?? [];
        return Task.WhenAll(configured.Append(options.SourceEndpointId).Append(options.DestinationEndpointId)
            .Distinct()
            .Select(endpoint => Task.Run(() => DeliverToEndpointAsync(endpoint, stoppingToken), stoppingToken)));
    }

    private async Task DeliverToEndpointAsync(EndpointIdentity endpoint, CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        do
        {
            if (endpoint == options.SourceEndpointId)
                await DeliverSubmittedRunControlsAsync(EndpointSide.Left, endpoint, stoppingToken);
            if (endpoint == options.DestinationEndpointId)
                await DeliverSubmittedRunControlsAsync(EndpointSide.Right, endpoint, stoppingToken);
            await DeliverPreparationCancellationsAsync(endpoint, stoppingToken);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private Task DeliverSubmittedRunControlsAsync(EndpointSide side, EndpointIdentity endpoint, CancellationToken ct) =>
        Parallel.ForEachAsync(control.Pending().Where(intent =>
                side == EndpointSide.Left ? !intent.SourceAcknowledged : !intent.DestinationAcknowledged),
            new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 },
            (intent, token) => DeliverAsync(intent, side, endpoint, token));

    private async Task DeliverPreparationCancellationsAsync(EndpointIdentity endpoint, CancellationToken ct)
    {
        if (preparationControl is null || wizardTasks is null)
            return;

        foreach (var task in preparationControl.Pending())
        {
            try
            {
                foreach (var target in task.Targets.Where(target =>
                             !target.Acknowledged && string.Equals(target.EndpointId, endpoint.Value, StringComparison.OrdinalIgnoreCase)))
                {
                    var requestedAt = target.CancellationRequestedAt ?? task.CancellationRequestedAt;
                    if (requestedAt is null)
                        continue;

                    var intent = new JobControlIntent(task.TaskId, 1, JobControlMode.Cancel,
                        requestedAt.Value, Acknowledged: false);
                    if (await endpoints.DeliverOperatorControlAsync(
                            intent, EndpointOperationId.Parse(target.OperationId), endpoint, ct))
                        preparationControl.Acknowledge(task.TaskId, target);
                }
                wizardTasks.FinishPreparationCancellation(task.TaskId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Preparation task {TaskId} cancellation is pending for endpoint {EndpointId}",
                    task.TaskId, endpoint.Value);
            }
        }
    }

    private async ValueTask DeliverAsync(
        JobControlIntent intent, EndpointSide side, EndpointIdentity endpoint, CancellationToken cancellationToken)
    {
        try
        {
            JobMetadata? metadata;
            try
            {
                metadata = await jobs.ReadMetadataAsync(intent.RunId, cancellationToken);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                metadata = null;
            }

            if (metadata is null || metadata.Owner != JobOwner.Orchestrator || JobStatuses.IsTerminal(metadata.Status) ||
                metadata.ExecutionDispatchProof is not { EndpointOperationIds.Count: > 0 })
            {
                control.Acknowledge(intent);
                return;
            }

            var operations = side == EndpointSide.Left
                ? new[] { EndpointCopyBatchOperations.SourceFor(intent.RunId), EndpointMirrorOperations.SourceFor(intent.RunId) }
                : new[] { EndpointCopyBatchOperations.DestinationFor(intent.RunId), EndpointMirrorOperations.DestinationFor(intent.RunId) };
            var acknowledged = true;
            foreach (var operation in operations.Where(operation => metadata.ExecutionDispatchProof.EndpointOperationIds.Contains(operation.Value)))
                acknowledged &= await endpoints.DeliverOperatorControlAsync(intent, operation, endpoint, cancellationToken);
            if (acknowledged)
                control.Acknowledge(intent, side);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Job {RunId} control revision {Revision} is pending", intent.RunId, intent.Revision);
        }
    }
}
