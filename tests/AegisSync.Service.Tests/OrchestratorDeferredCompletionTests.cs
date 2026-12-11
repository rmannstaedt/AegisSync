using System.Text.Json;

namespace AegisSync.Service.Tests;

public sealed class OrchestratorDeferredCompletionTests
{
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
        var submitted = await client.SubmitGroupAsync(new SubmitGroupDto(
            [new SubmitGroupPlanDto(firstPlan, "one", "First"), new SubmitGroupPlanDto(secondPlan, "two", "Second")]), ct);

        // Let both children pass the real five-minute observation window on the test clock.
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

    private sealed class AdvancingClock : IClock
    {
        private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
        private long _elapsedTicks;

        public DateTimeOffset UtcNow => _startedAt.AddTicks(Interlocked.Add(ref _elapsedTicks, TimeSpan.TicksPerMinute));

        public void Advance(TimeSpan duration) => Interlocked.Add(ref _elapsedTicks, duration.Ticks);
    }
}
