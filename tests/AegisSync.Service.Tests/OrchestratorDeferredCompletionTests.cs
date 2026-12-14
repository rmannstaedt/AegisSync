using System.Text.Json;

namespace AegisSync.Service.Tests;

// Verifies orchestrator deferred completion behavior against its callers' expectations.
public sealed class OrchestratorDeferredCompletionTests
{
    [Fact]
    public async Task UncommittedChildrenCannotStarveALaterApprovedSubmission()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = limit.Token;
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: new SystemClock());
        var (path, destination) = await WritePlanAsync(host.JobsRoot, "ready", ct);
        var plan = await new JsonSyncPlanReader().ReadAsync(path, ct);
        var queue = new FileSubmitQueue(host.SubmitFolder);
        var held = Enumerable.Range(1, 4).Select(index => $"aaa-{index}").ToArray();
        await using (await new FileSetupWorkGate(host.SubmitFolder).EnterAsync(ct))
        {
            foreach (var runId in held.Append("zzz-ready"))
            {
                var request = new SubmitRequest
                {
                    RunId = runId, PlanPath = path, SubmittedAt = DateTimeOffset.UtcNow,
                    GroupId = runId == "zzz-ready" ? null : "group-" + Guid.NewGuid().ToString("N")
                };
                var approved = await SubmitProtocol.SealPlanAsync(request, plan, host.SubmitFolder, ct);
                await SubmitProtocol.WriteAsync(approved, host.SubmitFolder, ct);
            }
        }

        await WaitForAsync(async () => (await host.JobStore.ListJobsAsync(ct))
            .Any(job => job.RunId == "zzz-ready" && job.Status == JobStatus.Completed), ct);
        await AssertReportAsync(host, "zzz-ready", finalized: 1, failed: 0, ct);
        Assert.Equal("Payload for ready", await File.ReadAllTextAsync(destination, ct));
        Assert.Equal(held.Select(id => queue.SubmitPath(id, groupChild: true)), queue.ListPendingSubmitFiles());
        Assert.Single(await host.JobStore.ListJobsAsync(ct));
    }

    [Fact]
    public async Task OrdinaryWorkProducesCompatibleHistoryForBothPhases()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = limit.Token;
        var clock = new SystemClock();
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: clock);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var source = Path.Combine(host.JobsRoot, "timing-source");
        var destination = Path.Combine(host.JobsRoot, "timing-destination");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(destination);
        var largeBytes = Environment.GetEnvironmentVariable("AEGISSYNC_RUN_DISK_TIMING_TEST") == "1"
            ? 2L * 1024 * 1024 * 1024
            : 64L * 1024 * 1024;
        var actions = new List<SyncAction>();
        for (var index = 0; index <= 64; index++)
        {
            var extension = index == 0 ? "bin" : new[] { "txt", "wav", "jpg", "png" }[index % 4];
            var name = $"file-{index:D3}.{extension}";
            var path = Path.Combine(source, name);
            await using (var stream = File.Create(path))
            {
                stream.SetLength(index == 0 ? largeBytes : index % 2 == 0 ? 0 : 4096);
            }
            var info = new FileInfo(path);
            actions.Add(new SyncAction
            {
                ActionId = $"file-{index:D3}",
                RelativePath = RelativeFilePath.Parse(name),
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.MissingRight,
                ExpectedSizeBytes = info.Length,
                ExpectedLastModifiedUtc = info.LastWriteTimeUtc
            });
        }
        var plan = new SyncPlan
        {
            RunIdCandidate = "timing",
            LeftRoot = source,
            RightRoot = destination,
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Fast,
            GeneratedAt = clock.UtcNow,
            Actions = actions
        };
        var pathToPlan = Path.Combine(host.JobsRoot, "timing.plan.json");
        await new JsonSyncPlanWriter().WriteAsync(plan, pathToPlan, ct);
        var start = TimeProvider.System.GetTimestamp();
        var submitted = await client.SubmitReviewedGroupAsync(new SubmitGroupDto(
            [new SubmitGroupPlanDto(pathToPlan, "timed-pair", "Timed pair", JobDefinitionName: "timed-job")],
            Guid.NewGuid()), ct);
        var runId = Assert.Single(submitted.Children).RunId;
        var historyStore = new JsonPerformanceHistoryStore(host.ProfilesFolder, clock);
        var key = Assert.IsType<PerformanceHistoryKey>(PerformanceHistoryKeyBuilder.TryBuild(plan, "timed-job", "timed-pair"));
        PerformanceHistoryRecord? history = null;
        await WaitForAsync(async () =>
        {
            history = await historyStore.TryLoadAsync(key, ct);
            return history is not null;
        }, ct);
        var learned = Assert.IsType<AdaptiveRunTiming>(history!.AdaptiveTiming);
        var copy = Assert.IsType<EndpointTimingBuckets>(learned.Copy);
        var verify = Assert.IsType<EndpointTimingBuckets>(learned.Verify);
        Assert.Equal(64, copy.Tiny.Files);
        Assert.Equal(64, verify.Tiny.Files);
        Assert.Equal(largeBytes, copy.Large.Bytes);
        Assert.Equal(largeBytes, verify.Large.Bytes);
        Assert.True(copy.Large.StreamingSeconds > 0);
        Assert.True(verify.Large.StreamingSeconds > 0);
        Assert.Equal(largeBytes, new FileInfo(Path.Combine(destination, "file-000.bin")).Length);
        await AssertReportAsync(host, runId, finalized: actions.Count, failed: 0, ct);
        Assert.Null(await historyStore.TryLoadAsync(key with { DestinationRootIdentity = destination + "-changed" }, ct));
        var seeded = (JobProgressCheckpoint.Initial(plan) with { UseAdaptiveEta = true }).ToProgress(clock.UtcNow, history);
        Assert.Equal(ProgressEstimateSource.Historical, seeded.EtaEstimateSource);
        Assert.True(seeded.CautiousEtaSeconds > 0);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Both phases processed {largeBytes:N0} large-file bytes and {copy.Tiny.Files} tiny files in " +
            $"{TimeProvider.System.GetElapsedTime(start).TotalSeconds:N2} s end to end. " +
            $"Large copy measured {copy.Large.StreamingSeconds:N2} s and verify {verify.Large.StreamingSeconds:N2} s.");
    }

    [Fact]
    public async Task LocalControlRemainsAvailableWhileTheEndpointExchangeRootRecovers()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startWithAegisUnavailable: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        await WaitForAsync(async () =>
        {
            var health = await client.GetHealthAsync(limit.Token);
            Assert.Equal("ok", health.Status);
            return health.EndpointReachability?["aegis"] == "unavailable" &&
                   health.EndpointReachability["firebird"] == "reachable";
        }, limit.Token);
        var before = await client.ListJobsAsync(limit.Token);
        Assert.Empty(before);

        var unavailableRoot = (await client.GetHealthAsync(limit.Token)).EndpointJobRoots!["aegis"];
        File.Delete(unavailableRoot);
        await WaitForAsync(async () => (await client.GetHealthAsync(limit.Token))
            .EndpointReachability?["aegis"] == "reachable", limit.Token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeferredGroup_PublishesFinalReportsAndStatusWithoutProgressPolling(bool destinationChanged)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        var startEndpoints = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new AdvancingClock();
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            startEndpointRunners: true, orchestrationClock: clock, endpointStartGate: startEndpoints.Task);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var (firstPlan, firstDestination) = await WritePlanAsync(host.JobsRoot, "one", ct);
        var (secondPlan, secondDestination) = await WritePlanAsync(host.JobsRoot, "two", ct);
        var submitted = await client.SubmitReviewedGroupAsync(new SubmitGroupDto(
            [new SubmitGroupPlanDto(firstPlan, "one", "First"), new SubmitGroupPlanDto(secondPlan, "two", "Second")], Guid.NewGuid()), ct);

        // Both children can leave admission while the endpoints are still blocked.
        await WaitForAsync(() => Task.FromResult(submitted.Children.All(child =>
            File.Exists(ReportPath(host, child.RunId, "report.json")) &&
            !File.Exists(Path.Combine(host.SubmitFolder, $"{child.RunId}.processing.json")))), ct);
        if (destinationChanged)
            await File.WriteAllTextAsync(secondDestination, "A file appeared after plan approval.", ct);

        clock.Advance(TimeSpan.FromDays(14));
        foreach (var child in submitted.Children)
        {
            var pendingJob = await host.JobStore.LoadJobAsync(child.RunId, ct);
            Assert.Equal(JobStatus.Running, pendingJob.Metadata.Status);
            await AssertReportAsync(host, child.RunId, finalized: 0, failed: 0, ct);
        }

        startEndpoints.SetResult();

        // Observe the job files directly. The Orchestrator must complete before the UI queries it.
        await WaitForAsync(async () =>
        {
            var terminalRunIds = (await host.JobStore.ListJobsAsync(ct))
                .Where(job => JobStatuses.IsTerminal(job.Status))
                .Select(job => job.RunId)
                .ToHashSet(StringComparer.Ordinal);
            return submitted.Children.All(child => terminalRunIds.Contains(child.RunId));
        }, ct);

        await AssertReportAsync(host, submitted.Children[0].RunId, finalized: 1, failed: 0, ct);
        await AssertReportAsync(host, submitted.Children[1].RunId,
            finalized: destinationChanged ? 0 : 1, failed: destinationChanged ? 1 : 0, ct);
        Assert.Equal("Payload for one", await File.ReadAllTextAsync(firstDestination, ct));
        Assert.Equal(destinationChanged ? "A file appeared after plan approval." : "Payload for two",
            await File.ReadAllTextAsync(secondDestination, ct));

        var group = Assert.IsType<JobGroupSummaryDto>(
            await client.GetJobGroupAsync(submitted.GroupId, ct, includeExecutionProgress: true));
        Assert.Equal(destinationChanged ? JobStatus.Failed : JobStatus.Completed, group.Status);
        Assert.Equal(JobStatus.Completed, group.Children[0].Status);
        Assert.Equal(destinationChanged ? JobStatus.Failed : JobStatus.Completed, group.Children[1].Status);

        foreach (var child in submitted.Children)
        {
            var job = await host.JobStore.LoadJobAsync(child.RunId, ct);
            var revision = Assert.IsType<Guid>(job.Metadata.CompletionRevision);
            var report = Assert.IsType<RunReport>(await client.GetReportAsync(child.RunId, ct));
            Assert.Equal(revision, report.CompletionRevision);
            Assert.Equal(job.Metadata.Status, report.TerminalStatus);
            using var state = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(job.JobFolder, "current-state.json"), ct));
            Assert.Equal(revision, state.RootElement.GetProperty("completionRevision").GetGuid());
            Assert.Contains(revision.ToString(), await File.ReadAllTextAsync(ReportPath(host, child.RunId, "report.md"), ct));
        }
    }

    private static async Task<(string Plan, string Destination)> WritePlanAsync(
        string jobsRoot, string name, CancellationToken ct)
    {
        var left = Path.Combine(jobsRoot, name, "left");
        var right = Path.Combine(jobsRoot, name, "right");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        var source = Path.Combine(left, "payload.bin");
        await File.WriteAllTextAsync(source, $"Payload for {name}", ct);
        var sourceInfo = new FileInfo(source);
        var planPath = Path.Combine(jobsRoot, $"{name}.plan.json");
        await new JsonSyncPlanWriter().WriteAsync(new SyncPlan
        {
            RunIdCandidate = name,
            LeftRoot = left,
            RightRoot = right,
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Fast,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("payload.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight,
                    ExpectedSizeBytes = sourceInfo.Length,
                    ExpectedLastModifiedUtc = sourceInfo.LastWriteTimeUtc
                }
            ]
        }, planPath, ct);
        return (planPath, Path.Combine(right, "payload.bin"));
    }

    private static string ReportPath(OrchestratorHttpHostFixture host, string runId, string name) =>
        Path.Combine(host.JobsRoot, runId, "reports", name);

    private static async Task AssertReportAsync(
        OrchestratorHttpHostFixture host, string runId, int finalized, int failed, CancellationToken ct)
    {
        var json = await File.ReadAllTextAsync(ReportPath(host, runId, "report.json"), ct);
        using var report = JsonDocument.Parse(json);
        var summary = report.RootElement.GetProperty("summary");
        Assert.Equal(finalized, summary.GetProperty("finalized").GetInt32());
        Assert.Equal(failed, summary.GetProperty("failed").GetInt32());
        var markdown = await File.ReadAllTextAsync(ReportPath(host, runId, "report.md"), ct);
        Assert.Contains($"Finalized: {finalized}", markdown);
        Assert.Contains($"Failed: {failed}", markdown);
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition, CancellationToken ct)
    {
        while (!await condition())
            await Task.Delay(TimeSpan.FromMilliseconds(20), ct);
    }

    // Controls timestamps in orchestrator deferred completion so the test can check time-dependent behavior.
    private sealed class AdvancingClock : IClock
    {
        private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
        private long _elapsedTicks;

        public DateTimeOffset UtcNow => _startedAt.AddTicks(Interlocked.Add(ref _elapsedTicks, TimeSpan.TicksPerMinute));

        public void Advance(TimeSpan duration) => Interlocked.Add(ref _elapsedTicks, duration.Ticks);
    }
}
