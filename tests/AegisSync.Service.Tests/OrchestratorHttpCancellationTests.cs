using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http;
using AegisSync.Service.Http;
using AegisSync.Service.Roles;

namespace AegisSync.Service.Tests;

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
            new OrchestratorJobReconciliationService(new NoOpEndpointWorkArtifactStore(), new FixedClock()),
            new OrchestratorServiceOptions
            {
                SubmitFolder = "unused",
                JobsRoot = "unused",
                EndpointJobRoots = EndpointJobRootMap.Empty
            },
            cts.Token);

        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(499, status.StatusCode);
    }

    private sealed class CancellingEventsJobStore : IJobStore
    {
        public Task<JobHandle> CreateJobAsync(
            SyncPlan plan,
            string? profileId = null,
            string? displayName = null,
            CancellationToken cancellationToken = default,
            string? folderPairId = null) =>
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

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 6, 14, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class NoOpEndpointWorkArtifactStore : IEndpointWorkArtifactStore
    {
        public Task WriteRequestAsync(
            EndpointWorkRequest request,
            string path,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<EndpointWorkRequest> ReadRequestAsync(
            string path,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task WriteProgressAsync(
            EndpointWorkProgress progress,
            string path,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<EndpointWorkProgress> ReadProgressAsync(
            string path,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task AppendActivityAsync(
            EndpointWorkActivity activity,
            string path,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<EndpointWorkActivity>> ReadActivityAsync(
            string path,
            long afterSequenceNumber,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task WriteResultAsync(
            EndpointWorkResult result,
            string path,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public bool ResultExists(string path) => false;

        public Task<EndpointWorkResult> ReadResultAsync(
            string path,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
