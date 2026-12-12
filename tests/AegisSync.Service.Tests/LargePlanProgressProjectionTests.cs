namespace AegisSync.Service.Tests;

// Verifies large plan progress projection behavior against its callers' expectations.
public sealed class LargePlanProgressProjectionTests
{
    [Fact]
    public async Task MissingCheckpointServesMetadataWhileTheJournalIsUnavailableAndThenRecovers()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var ct = limit.Token;
        var job = await host.JobStore.CreateJobAsync(new SyncPlan
        {
            RunIdCandidate = "checkpoint-repair",
            LeftRoot = Path.Combine(host.JobsRoot, "source"),
            RightRoot = Path.Combine(host.JobsRoot, "destination"),
            SyncMode = SyncMode.OneWayLeftToRight,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-1",
                    RelativePath = RelativeFilePath.Parse("file.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight,
                    ExpectedSizeBytes = 8192
                }
            ]
        }, cancellationToken: ct);
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-1", FromState = ActionState.Approved, ToState = ActionState.Finalized,
            Timestamp = DateTimeOffset.UtcNow
        }, ct);
        File.Delete(Path.Combine(job.JobFolder, "progress.json"));

        using (File.Open(Path.Combine(job.JobFolder, "plan.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            for (var index = 0; index < 3; index++)
            {
                var status = Assert.IsType<JobStatusDto>(await client.GetJobAsync(job.RunId, ct));
                Assert.Equal(1, status.TotalActions);
                Assert.Null(status.ExecutionProgress);
            }
        }

        while (true)
        {
            var status = Assert.IsType<JobStatusDto>(await client.GetJobAsync(job.RunId, ct));
            if (status.ExecutionProgress is { } progress)
            {
                Assert.Equal(8192, progress.TotalCopyBytes);
                Assert.Equal(1, status.Finalized);
                break;
            }
            await Task.Delay(100, ct);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepeatedAggregateRequestsCanReadHalfAMillionRowsWithoutOpeningPlanOrJournal(bool adaptiveEta)
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = limit.Token;
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        const int rows = 500_000;
        var plan = new SyncPlan
        {
            RunIdCandidate = "projection-scale",
            LeftRoot = Path.Combine(host.JobsRoot, "source"),
            RightRoot = Path.Combine(host.JobsRoot, "destination"),
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Fast,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = Enumerable.Range(0, rows).Select(index => new SyncAction
            {
                ActionId = $"act-{index:D6}",
                RelativePath = RelativeFilePath.Parse($"data/{index:D6}.bin"),
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.MissingRight,
                ExpectedSizeBytes = 8192
            }).ToArray()
        };
        var proof = adaptiveEta ? new JobExecutionDispatchProof
        {
            CreatedAt = plan.GeneratedAt,
            ProofId = "scale",
            PlanSafetyProofSatisfied = true,
            DestinationSpaceProofSatisfied = true,
            ExecutorKind = JobExecutionDispatchProof.EndpointPreconditionedExecutorKind
        } : null;
        var job = await host.JobStore.CreateJobAsync(plan, cancellationToken: ct, dispatchProof: proof);
        if (adaptiveEta)
        {
            var sample = new EndpointWorkerTiming(Guid.NewGuid(), 1, new(Tiny: new(5, 5 * 8192, 1)), null);
            await host.JobStore.ObserveEndpointTimingAsync(job.RunId, sample, sample, ct);
        }
        using var planGuard = File.Open(Path.Combine(job.JobFolder, "plan.json"),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var journalGuard = File.Open(Path.Combine(job.JobFolder, "action-events.jsonl"),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(rows, (await client.GetJobAsync(job.RunId, ct))?.TotalActions);
        using var wire = new HttpClient { BaseAddress = new Uri(host.BaseAddress) };
        var responseBytes = (await wire.GetByteArrayAsync($"jobs/{job.RunId}", ct)).Length;
        Assert.InRange(responseBytes, 1, 8192);

        var start = TimeProvider.System.GetTimestamp();
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        for (var index = 0; index < 20; index++)
        {
            var status = Assert.IsType<JobStatusDto>(await client.GetJobAsync(job.RunId, ct));
            Assert.Equal(rows, status.TotalActions);
            Assert.Equal(rows * 8192L, status.ExecutionProgress?.TotalCopyBytes);
            Assert.Equal(adaptiveEta, status.ExecutionProgress?.UsesAdaptiveEta);
            Assert.Equal(adaptiveEta ? (double?)200_000 : null, status.ExecutionProgress?.CautiousEtaSeconds);
        }
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"20 HTTP snapshots of {rows:N0} rows (adaptive ETA {adaptiveEta}): {TimeProvider.System.GetElapsedTime(start).TotalMilliseconds:N1} ms, " +
            $"{GC.GetTotalAllocatedBytes(precise: true) - allocated:N0} process allocation bytes, " +
            $"{responseBytes:N0} response bytes. Plan and journal access denied by fixture.");
    }
}
