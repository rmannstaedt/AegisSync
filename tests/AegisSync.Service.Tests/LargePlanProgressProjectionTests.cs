namespace AegisSync.Service.Tests;

public sealed class LargePlanProgressProjectionTests
{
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
