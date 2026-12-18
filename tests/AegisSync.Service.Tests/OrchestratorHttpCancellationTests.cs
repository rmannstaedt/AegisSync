using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http;
using AegisSync.Service.Http;

namespace AegisSync.Service.Tests;

// Verifies orchestrator HTTP cancellation behavior against its callers' expectations.
public sealed class OrchestratorHttpCancellationTests
{
    [Fact]
    public async Task GetJobEvents_WhenRequestIsCancelledDuringEventRead_ReturnsClientClosedRequest()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await OrchestratorHttpEndpoints.GetJobEventsAsync(
            "run-cancelled-events",
            since: null,
            new CancellingEventsJobStore(),
            cts.Token);

        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(499, status.StatusCode);
    }

    // Signals cancellation from events job store work to exercise interrupted execution.
    private sealed class CancellingEventsJobStore : IJobReader
    {
        public Task<JobHandle> CreateJobAsync(
            SyncPlan plan,
            string? profileId = null,
            string? displayName = null,
            CancellationToken cancellationToken = default,
            string? folderPairId = null,
            JobExecutionDispatchProof? dispatchProof = null,
            JobRecoveryContext? recovery = null) =>
            throw new NotSupportedException();

        public Task<JobHandle> LoadJobAsync(
            string runId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new JobHandle
            {
                RunId = runId,
                JobFolder = "unused",
                Metadata = new JobMetadata
                {
                    RunId = runId,
                    CreatedAt = DateTimeOffset.UtcNow
                },
                Plan = new SyncPlan
                {
                    RunIdCandidate = runId,
                    LeftRoot = "L",
                    RightRoot = "R",
                    SyncMode = SyncMode.OneWayLeftToRight,
                    CompareMode = CompareMode.Checksum,
                    GeneratedAt = DateTimeOffset.UtcNow,
                    Actions =
                    [
                        new SyncAction
                        {
                            ActionId = "act-0001",
                            RelativePath = RelativeFilePath.Parse("payload.bin"),
                            Type = SyncActionType.CopyNew,
                            Reason = ActionReason.MissingRight
                        }
                    ]
                },
                EventLog = new CancellingActionEventLog()
            });

        public Task<IReadOnlyList<JobSummary>> ListJobsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<JobSummary>> ListNonTerminalJobsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task UpdateStatusAsync(
            JobHandle job,
            JobStatus status,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task UpdateExecutionDispatchProofAsync(
            JobHandle job,
            JobExecutionDispatchProof proof,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task WriteCurrentStateAsync(
            JobHandle job,
            IReadOnlyList<ActionCurrentState> states,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task WriteReportAsync(
            JobHandle job,
            string reportFileName,
            string content,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    // Signals cancellation from action event log work to exercise interrupted execution.
    private sealed class CancellingActionEventLog : IActionEventLog
    {
        public Task AppendAsync(ActionEvent ev, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ActionEvent> ReadAllAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield break;
        }
    }
}
