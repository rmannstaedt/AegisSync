namespace AegisSync.Service.Roles;

internal sealed class OrchestratorControlDelivery(
    DurableJobPauseController control,
    IJobStore jobs,
    FileEndpointExecutionWorkClient endpoints,
    EndpointCoordinatedStagedExecutorOptions options,
    ILogger<OrchestratorControlDelivery> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        do
        {
            await Parallel.ForEachAsync(control.Pending(),
                new ParallelOptions { CancellationToken = stoppingToken, MaxDegreeOfParallelism = 4 },
                DeliverAsync);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async ValueTask DeliverAsync(JobControlIntent intent, CancellationToken cancellationToken)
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

            var delivered = await Task.WhenAll(
                endpoints.DeliverOperatorControlAsync(intent, EndpointCopyBatchOperations.SourceFor(intent.RunId),
                    options.SourceEndpointId, cancellationToken),
                endpoints.DeliverOperatorControlAsync(intent, EndpointCopyBatchOperations.DestinationFor(intent.RunId),
                    options.DestinationEndpointId, cancellationToken));
            if (delivered.All(ack => ack))
                control.Acknowledge(intent);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Job {RunId} control revision {Revision} is pending", intent.RunId, intent.Revision);
        }
    }
}
