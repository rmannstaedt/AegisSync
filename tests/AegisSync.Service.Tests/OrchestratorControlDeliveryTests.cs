using AegisSync.Infrastructure;
using AegisSync.Service.Roles;
using Microsoft.Extensions.Logging.Abstractions;

namespace AegisSync.Service.Tests;

// Verifies orchestrator control delivery behavior against its callers' expectations.
public sealed class OrchestratorControlDeliveryTests
{
    [Theory]
    [InlineData(SyncMode.OneWayLeftToRight)]
    [InlineData(SyncMode.OneWayRightToLeft)]
    public async Task StalledDestinationDoesNotDelayNewControlForReachableSource(SyncMode direction)
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var clock = new SystemClock();
        const string runId = "control-lanes";
        await host.JobStore.CreateJobAsync(
            new SyncPlan { RunIdCandidate = runId, GeneratedAt = clock.UtcNow, SyncMode = direction },
            dispatchProof: new JobExecutionDispatchProof
            {
                ProofId = "control-test",
                CreatedAt = clock.UtcNow,
                PlanRevision = "test-revision",
                SourceSide = direction.SourceSide(),
                PlanSafetyProofSatisfied = true,
                DestinationSpaceProofSatisfied = true,
                EndpointOperationIds =
                [
                    EndpointCopyBatchOperations.SourceFor(runId).Value,
                    EndpointCopyBatchOperations.DestinationFor(runId).Value
                ]
            }, cancellationToken: limit.Token);
        var controls = new DurableJobPauseController(new FileSystemJobControlIntentStore(host.JobsRoot), clock);
        var transport = new StalledDestination(ManagedEndpointRoles.ForSide(direction.DestinationSide()));
        using var delivery = new OrchestratorControlDelivery(
            controls, host.JobStore, transport, NullLogger<OrchestratorControlDelivery>.Instance);

        controls.Pause(runId);
        await delivery.StartAsync(limit.Token);
        try
        {
            await transport.DestinationBlocked.Task.WaitAsync(limit.Token);
            controls.RequestCancel(runId);
            await WaitForAsync(() => controls.CurrentIntent(runId) is
                { Mode: JobControlMode.Cancel, SourceAcknowledged: true }, limit.Token);
            Assert.False(controls.CurrentIntent(runId)!.Acknowledged);
            Assert.False(controls.CurrentIntent(runId)!.DestinationAcknowledged);

            transport.ResumeDestination.TrySetResult();
            await WaitForAsync(() => controls.CurrentIntent(runId) is
                { Mode: JobControlMode.Cancel, Revision: 2, Acknowledged: true }, limit.Token);
        }
        finally
        {
            transport.ResumeDestination.TrySetResult();
            await delivery.StopAsync(CancellationToken.None);
        }
    }

    private static async Task WaitForAsync(Func<bool> condition, CancellationToken token)
    {
        while (!condition())
            await Task.Delay(TimeSpan.FromMilliseconds(20), token);
    }

    // Supplies stalled destination state for orchestrator control delivery.
    private sealed class StalledDestination(EndpointIdentity destination) : IEndpointOperatorControlClient
    {
        public TaskCompletionSource DestinationBlocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ResumeDestination { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<bool> DeliverOperatorControlAsync(
            JobControlIntent intent, EndpointOperationId operation, EndpointIdentity endpoint,
            CancellationToken cancellationToken)
        {
            var isDestination = endpoint == destination;
            Assert.Equal(
                isDestination ? EndpointCopyBatchOperations.DestinationFor(intent.RunId) : EndpointCopyBatchOperations.SourceFor(intent.RunId),
                operation);
            if (isDestination && intent.Mode == JobControlMode.Pause)
            {
                DestinationBlocked.TrySetResult();
                await ResumeDestination.Task.WaitAsync(cancellationToken);
            }

            return true;
        }
    }
}
