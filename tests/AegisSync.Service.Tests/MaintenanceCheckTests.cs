using AegisSync.Service.Roles;

namespace AegisSync.Service.Tests;

// Exercises the maintenance projection through the actual operator transport and durable stores.
public sealed class MaintenanceCheckTests
{
    [Fact]
    public async Task LocalCheckTracksUnavailableSpoolsRecoveryAndQueuedWorkWithoutClearingAnything()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = limit.Token;
        using var reservation = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        reservation.Start();
        var selector = ((System.Net.IPEndPoint)reservation.LocalEndpoint).Port;
        await using var host = await OrchestratorHttpHostFixture.StartAsync(
            orchestrationClock: new SystemClock(), startWithAegisUnavailable: true, localControlSelector: selector);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var unavailable = await UntilAsync(check => check.EndpointReachability["aegis"] == "unavailable");
        Assert.Equal(MaintenanceState.Attention, unavailable.State);
        File.Delete(host.EndpointJobRoots["aegis"]);
        var idle = await UntilAsync(check => check.State == MaintenanceState.Idle);
        Assert.Equal("complete", idle.RecoveryStatus);
        Assert.Equal(4, idle.Scheduler.Submissions.Capacity);
        Assert.Equal(4, idle.Scheduler.Observations.Capacity);
        Assert.NotNull((await client.GetHealthAsync(ct)).Scheduler?.Submissions.LastPollUtc);
        Assert.Equal(MaintenanceState.Attention, (idle with { ObservedAtUtc = idle.ObservedAtUtc.AddMinutes(1) }).State);

        var profile = Path.Combine(host.ProfilesFolder, "photos.profile.json");
        await File.WriteAllTextAsync(profile, "retained", ct);
        var preview = await client.PreviewClearAllDataAsync(["Profiles"], ct);
        Assert.Equal(profile, Assert.Single(Assert.Single(preview.Paths).Entries).Path);

        var claimPath = Path.Combine(host.SubmitFolder, "interrupted.processing.json");
        await File.WriteAllTextAsync(claimPath, "retained claim", ct);
        var busy = await client.CheckMaintenanceAsync(ct);
        Assert.Equal(MaintenanceState.Busy, busy.State);
        Assert.Equal("interrupted", Assert.Single(busy.Activity!.Accepted.Examples));
        var blocked = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.ClearAllDataAsync(["Profiles"], preview.Revision, ct));
        Assert.Contains("accepted-work-present", blocked.Message);
        Assert.Equal("retained claim", await File.ReadAllTextAsync(claimPath, ct));
        Assert.Equal("retained", await File.ReadAllTextAsync(profile, ct));
        Assert.False(Directory.Exists(Path.Combine(host.SubmitFolder, ".aegissync-maintenance", "cleanup")));

        async Task<MaintenanceCheck> UntilAsync(Func<MaintenanceCheck, bool> condition)
        {
            while (true)
            {
                var check = await client.CheckMaintenanceAsync(ct);
                if (condition(check)) return check;
                await Task.Delay(50, ct);
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnreadableWorkBlocksBothPreviewAndPreviouslyConfirmedCleanup(bool job)
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var profile = Path.Combine(host.ProfilesFolder, "saved.profile.json");
        await File.WriteAllTextAsync(profile, "retained");
        var preview = await client.PreviewClearAllDataAsync(["Profiles"]);
        var root = job ? host.JobsRoot : Path.Combine(host.ScratchFolder, "Tasks");
        var record = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "bad")).FullName,
            job ? "job.json" : "task.json");
        await File.WriteAllTextAsync(record, "{");

        var check = await client.CheckMaintenanceAsync();
        Assert.Null(check.Activity);
        Assert.Equal(MaintenanceState.Attention, check.State);
        var rejected = await Assert.ThrowsAsync<HttpRequestException>(() => client.PreviewClearAllDataAsync(["Profiles"]));
        Assert.Contains("work-state-unavailable", rejected.Message);
        var blocked = await Assert.ThrowsAsync<HttpRequestException>(() => client.ClearAllDataAsync(["Profiles"], preview.Revision));
        Assert.Contains("work-state-unavailable", blocked.Message);
        Assert.Equal("retained", await File.ReadAllTextAsync(profile));
        Assert.Equal("{", await File.ReadAllTextAsync(record));
    }

    [Fact]
    public async Task CheckIncludesActiveJobTaskAndUncommittedChildrenWithoutPublishingOrClaimingThem()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        await host.JobStore.CreateJobAsync(new SyncPlan
        {
            RunIdCandidate = "copy", LeftRoot = "L", RightRoot = "R", SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Fast, GeneratedAt = DateTimeOffset.UtcNow, Actions = []
        });
        host.WizardTaskStore.Save(new WizardTaskDto("scan", "RunPreparation", "Running",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, new WizardTaskProgressDto("Preparing", 0, 0, 0, null),
            null, null, null));
        await SubmitProtocol.WriteAsync(new SubmitRequest
        {
            RunId = "held", PlanPath = "uncommitted", GroupId = "group-held"
        }, host.SubmitFolder);
        for (var index = 0; index < 12; index++)
            await SubmitProtocol.WriteAsync(new SubmitRequest { RunId = $"pending-{index}", PlanPath = "pending" }, host.SubmitFolder);

        var check = await client.CheckMaintenanceAsync();
        Assert.Equal("copy", Assert.Single(check.Activity!.Jobs.Examples));
        Assert.Equal("scan", Assert.Single(check.Activity.WizardTasks.Examples));
        Assert.Equal(1, check.Activity.AwaitingReceipt);
        Assert.Equal(12, check.Activity.Accepted.Count);
        Assert.Equal(10, check.Activity.Accepted.Examples.Count);
        Assert.Equal(13, new FileSubmitQueue(host.SubmitFolder).ListPendingSubmitFiles().Count);
        Assert.Empty(new FileSubmitQueue(host.SubmitFolder).ListOrphanedProcessingFiles());
    }

    [Fact]
    public void ScanFailureKeepsTheLastGoodSampleAndSuccessfulPollingResetsIt()
    {
        var status = new OrchestratorSchedulerStatus();
        status.SubmissionPoll(2, 5);
        var lastGood = status.Snapshot;
        status.SubmissionScanFailed(1, 3);
        Assert.Equal(lastGood.Submissions.LastPollUtc, status.Snapshot.Submissions.LastPollUtc);
        Assert.Equal(3, status.Snapshot.Submissions.ConsecutiveScanFailures);
        Assert.Equal(1, status.Snapshot.Submissions.Active);
        status.SubmissionPoll(0, 0);
        Assert.Equal(0, status.Snapshot.Submissions.ConsecutiveScanFailures);
        Assert.Equal(0, status.Snapshot.Submissions.Candidates);
    }

    [Fact]
    public void StaleSpoolObservationIsVisibleWithoutAlteringDispatchPolicy()
    {
        var time = new ManualTime();
        var availability = new EndpointSpoolAvailability(time);
        var roots = EndpointJobRootMap.FromDictionary(new Dictionary<string, string>
        {
            ["firebird"] = Path.GetFullPath("firebird"), ["aegis"] = Path.GetFullPath("aegis")
        });
        var left = roots.RootsByEndpointId["firebird"];
        availability.Set(left, true);
        time.Seconds = 31;
        Assert.Equal("stale", availability.Snapshot(roots)["firebird"]);
        Assert.True(availability.CanAccess(left));
        availability.Set(left, true);
        Assert.Equal("reachable", availability.Snapshot(roots)["firebird"]);
    }

    // Advances only the monotonic clock used by the spool monitor.
    private sealed class ManualTime : TimeProvider
    {
        public long Seconds { get; set; }
        public override long GetTimestamp() => Seconds * TimestampFrequency;
    }
}
