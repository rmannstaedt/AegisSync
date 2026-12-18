namespace AegisSync.Service.Roles;

// Delivers durable control intent independently to each reachable endpoint.
public sealed class OrchestratorControlDelivery(
    DurableJobPauseController control,
    IJobReader jobs,
    IEndpointOperatorControlClient endpoints,
    ILogger<OrchestratorControlDelivery> logger,
    PreparationControlLedger? preparationControl = null,
    WizardTaskService? wizardTasks = null,
    OrchestratorServiceOptions? serviceOptions = null) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var configured = serviceOptions?.EndpointJobRoots.RootsByEndpointId.Keys.Select(EndpointIdentity.Parse) ?? [];
        return Task.WhenAll(configured.Append(ManagedEndpointRoles.Left).Append(ManagedEndpointRoles.Right)
            .Distinct()
            .Select(endpoint => Task.Run(() => DeliverToEndpointAsync(endpoint, stoppingToken), stoppingToken)));
    }

    private async Task DeliverToEndpointAsync(EndpointIdentity endpoint, CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        do
        {
            if (endpoint == ManagedEndpointRoles.Left || endpoint == ManagedEndpointRoles.Right)
                await DeliverSubmittedRunControlsAsync(endpoint, stoppingToken);
            await DeliverPreparationCancellationsAsync(endpoint, stoppingToken);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private Task DeliverSubmittedRunControlsAsync(EndpointIdentity endpoint, CancellationToken ct) =>
        Parallel.ForEachAsync(control.Pending(),
            new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 },
            (intent, token) => DeliverAsync(intent, endpoint, token));

    private async Task DeliverPreparationCancellationsAsync(EndpointIdentity endpoint, CancellationToken ct)
    {
        if (preparationControl is null || wizardTasks is null)
            return;

        IReadOnlyList<PreparationControlTask> pending;
        try { pending = preparationControl.Pending(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Preparation controls unavailable for {EndpointId}. Retrying delivery.", endpoint.Value);
            return;
        }

        foreach (var task in pending)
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
        JobControlIntent intent, EndpointIdentity endpoint, CancellationToken cancellationToken)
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

            // Missing routing evidence is not an acknowledgement from either running endpoint.
            if (metadata is { Owner: JobOwner.Orchestrator, Status: JobStatus.Running,
                PendingCompletion: null, ExecutionDispatchProof: null })
                return;

            if (metadata is null || metadata.Owner != JobOwner.Orchestrator || JobStatuses.IsTerminal(metadata.Status) ||
                metadata.PendingCompletion is not null ||
                metadata.ExecutionDispatchProof is not { EndpointOperationIds.Count: > 0 } proof)
            {
                control.Acknowledge(intent);
                return;
            }

            var isSource = endpoint == ManagedEndpointRoles.ForSide(proof.SourceSide);
            if (isSource ? intent.SourceAcknowledged : intent.DestinationAcknowledged)
                return;
            var operations = proof.EndpointRoutes.Count > 0
                ? proof.EndpointRoutes.Where(route => route.EndpointId == endpoint.Value)
                    .Select(route => EndpointOperationId.Parse(route.OperationId)).ToArray()
                : isSource
                    ? new[] { EndpointCopyBatchOperations.SourceFor(intent.RunId), EndpointMirrorOperations.SourceFor(intent.RunId) }
                    : new[] { EndpointCopyBatchOperations.DestinationFor(intent.RunId), EndpointMirrorOperations.DestinationFor(intent.RunId) };
            var acknowledged = true;
            foreach (var operation in operations.Where(operation => proof.EndpointOperationIds.Contains(operation.Value)))
                acknowledged &= await endpoints.DeliverOperatorControlAsync(intent, operation, endpoint, cancellationToken);
            if (acknowledged)
                control.Acknowledge(intent, isSource ? JobControlEndpointRole.Source : JobControlEndpointRole.Destination);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Job {RunId} control revision {Revision} is pending", intent.RunId, intent.Revision);
        }
    }
}
