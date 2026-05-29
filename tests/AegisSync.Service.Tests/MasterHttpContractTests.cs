using AegisSync.Infrastructure;

namespace AegisSync.Service.Tests;

// Phase 8: contract tests exercising the master service's HTTP control channel end-to-end
// (Kestrel + minimal-API handlers + HttpMasterControlClient round-trip).
public sealed class MasterHttpContractTests
{
    [Fact]
    public async Task Health_ReportsOkAndMasterRole()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        var health = await client.GetHealthAsync();

        Assert.Equal("ok", health.Status);
        Assert.Equal("master", health.Role);
        Assert.True(health.ReadyMarkerSigningEnabled);
        Assert.Equal("test-master", health.MasterId);
        Assert.Equal("test-endpoint", health.EndpointId);
        Assert.Equal("test-key", health.KeyId);
        Assert.Equal(host.EndpointJobsFolder, health.EndpointJobsFolder);
        Assert.Equal(host.SubmitFolder, health.SubmitFolder);
        Assert.Equal(host.JobsRoot, health.JobsRoot);
        Assert.Equal(host.ProfilesFolder, health.ProfilesFolder);
        Assert.Equal(host.ScratchFolder, health.ScratchFolder);
        Assert.Equal(host.DeepVerificationRoot, health.DeepVerificationRoot);
        Assert.Contains("--pairing-key <redacted>", health.ServiceCommandLine);
    }

    [Fact]
    public async Task ListJobs_NoJobs_ReturnsEmpty()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        var jobs = await client.ListJobsAsync();
        Assert.Empty(jobs);
    }

    [Fact]
    public async Task GetJob_UnknownRunId_ReturnsNull()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        var job = await client.GetJobAsync("nope");
        Assert.Null(job);
    }

    [Fact]
    public async Task Submit_WritesSubmitFile()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);
        var planPath = Path.Combine(host.JobsRoot, "plan.json");
        await new JsonSyncPlanWriter().WriteAsync(new SyncPlan
        {
            RunIdCandidate = "run-from-plan",
            LeftRoot = "L",
            RightRoot = "R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        }, planPath);

        var result = await client.SubmitAsync(new SubmitDto(
            PlanPath: planPath,
            EndpointJobsFolder: host.EndpointJobsFolder));

        Assert.NotEqual("run-from-plan", result.RunId);
        Assert.Matches("^[a-f0-9]{32}$", result.RunId);
        Assert.True(File.Exists(result.SubmitFile));

        var submit = await SubmitProtocol.TryReadAsync(result.SubmitFile);
        Assert.NotNull(submit);
        Assert.Equal(result.RunId, submit.RunId);
    }

    [Fact]
    public async Task Submit_SuspiciousPlanWithoutOverride_ReturnsDetailedFailure()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);
        var planPath = Path.Combine(host.JobsRoot, "suspicious.plan.json");
        await new JsonSyncPlanWriter().WriteAsync(SuspiciousNewExtensionPlan(), planPath);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.SubmitAsync(new SubmitDto(
            PlanPath: planPath,
            EndpointJobsFolder: host.EndpointJobsFolder)));

        Assert.Contains("suspicious-plan", ex.Message);
        Assert.Contains("SUSPICIOUS_NEW_EXTENSION_WAVE", ex.Message);
        Assert.Empty(Directory.EnumerateFiles(host.SubmitFolder, "*.submit.json"));
    }

    [Fact]
    public async Task Submit_SuspiciousPlanWithOverride_WritesSubmitFileAndCarriesApproval()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);
        var planPath = Path.Combine(host.JobsRoot, "reviewed-suspicious.plan.json");
        await new JsonSyncPlanWriter().WriteAsync(SuspiciousNewExtensionPlan(), planPath);

        var result = await client.SubmitAsync(new SubmitDto(
            PlanPath: planPath,
            EndpointJobsFolder: host.EndpointJobsFolder,
            SafetyOverrideApproved: true));

        var submit = await SubmitProtocol.TryReadAsync(result.SubmitFile);
        Assert.NotNull(submit);
        Assert.True(submit.SafetyOverrideApproved);
    }

    [Fact]
    public async Task SubmitGroup_WritesSubmitFilesAndReturnsAggregatedGroup()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);
        var firstPlan = Path.Combine(host.JobsRoot, "pair-1.plan.json");
        var secondPlan = Path.Combine(host.JobsRoot, "pair-2.plan.json");
        await WritePlanAsync(firstPlan, "run-pair-1");
        await WritePlanAsync(secondPlan, "run-pair-2");

        var result = await client.SubmitGroupAsync(new SubmitGroupDto(
        [
            new SubmitGroupPlanDto(firstPlan, host.EndpointJobsFolder, "photos", "Photos"),
            new SubmitGroupPlanDto(secondPlan, host.EndpointJobsFolder, "docs", "Docs")
        ]));

        Assert.StartsWith("group-", result.GroupId);
        Assert.Equal(2, result.Children.Count);
        Assert.All(result.Children, child => Assert.True(File.Exists(child.SubmitFile)));
        Assert.DoesNotContain(result.Children, child => child.RunId is "run-pair-1" or "run-pair-2");
        Assert.Equal(2, result.Children.Select(child => child.RunId).Distinct(StringComparer.Ordinal).Count());

        var groups = await client.ListJobGroupsAsync();
        var group = Assert.Single(groups);
        Assert.Equal(result.GroupId, group.GroupId);
        Assert.Equal(JobStatus.Created, group.Status);
        Assert.Equal(["photos", "docs"], group.Children.Select(c => c.FolderPairId ?? "").ToArray());
    }

    [Fact]
    public async Task PauseResume_KnownRunId_TogglesPauseController()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);
        var job = await host.JobStore.CreateJobAsync(new SyncPlan
        {
            RunIdCandidate = "run-1",
            LeftRoot = "L",
            RightRoot = "R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        });
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Running);

        var pauseResult = await client.PauseAsync("run-1");
        Assert.True(pauseResult.Paused);
        Assert.True(host.PauseController.IsPaused("run-1"));

        var resumeResult = await client.ResumeAsync("run-1");
        Assert.False(resumeResult.Paused);
        Assert.False(host.PauseController.IsPaused("run-1"));
    }

    [Fact]
    public async Task Pause_UnknownRunId_Returns404()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.PauseAsync("does-not-exist"));
    }

    [Fact]
    public async Task Cancel_UnknownRunId_Returns404()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.CancelAsync("does-not-exist"));
    }

    [Fact]
    public async Task GetJob_KnownRunId_RoundTripsStatus()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        // Seed: create a job through the JobStore (same path the master uses).
        var plan = new SyncPlan
        {
            RunIdCandidate = "run-roundtrip",
            LeftRoot = @"C:\L",
            RightRoot = @"C:\R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("a.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.OnlyInLeft
                }
            ]
        };
        var job = await host.JobStore.CreateJobAsync(plan);
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Running);

        var status = await client.GetJobAsync("run-roundtrip");

        Assert.NotNull(status);
        Assert.Equal(JobStatus.Running, status!.Status);
        Assert.Equal(1, status.TotalActions);
        Assert.Equal(1, status.Approved);
    }

    [Fact]
    public async Task GetEvents_IncludesPlanRelativePath()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        var plan = new SyncPlan
        {
            RunIdCandidate = "run-events",
            LeftRoot = @"C:\L",
            RightRoot = @"C:\R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("folder/a.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.OnlyInLeft
                }
            ]
        };
        var job = await host.JobStore.CreateJobAsync(plan);
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = DateTimeOffset.UtcNow,
            FromState = ActionState.Approved,
            ToState = ActionState.CopyingToStaging,
            Message = "Copying."
        });

        var events = await client.GetEventsAsync("run-events");

        var ev = Assert.Single(events);
        Assert.Equal("folder/a.bin", ev.RelativePath);
    }

    [Fact]
    public async Task GetJobDefinition_KnownRunId_ReturnsRerunnableDefinition()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        var plan = new SyncPlan
        {
            RunIdCandidate = "run-definition",
            LeftRoot = @"C:\L",
            RightRoot = @"C:\R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        };
        await host.JobStore.CreateJobAsync(plan, profileId: "photos", displayName: "Photos");

        var definition = await client.GetJobDefinitionAsync("run-definition");

        Assert.NotNull(definition);
        Assert.Equal("Photos", definition!.DisplayName);
        Assert.Equal("photos", definition.JobDefinitionName);
        var pair = Assert.Single(definition.FolderPairs);
        Assert.Equal(@"C:\L", pair.LeftPath);
        Assert.Equal(@"C:\R", pair.RightPath);
    }

    [Fact]
    public async Task Cancel_KnownRunId_RequestsCancelWithoutMarkingTerminal()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        var plan = new SyncPlan
        {
            RunIdCandidate = "run-to-cancel",
            LeftRoot = "L", RightRoot = "R",
            SyncMode = SyncMode.OneWayLeftToRight, CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        };
        var job = await host.JobStore.CreateJobAsync(plan);
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Running);

        var result = await client.CancelAsync("run-to-cancel");

        Assert.True(result.CancelRequested);
        Assert.True(host.PauseController.IsCancelRequested("run-to-cancel"));

        var reloaded = await host.JobStore.LoadJobAsync("run-to-cancel");
        Assert.Equal(JobStatus.Running, reloaded.Metadata.Status);
    }

    [Fact]
    public async Task Cancel_TerminalRunId_Returns400_AndDoesNotSetCancelFlag()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        var plan = new SyncPlan
        {
            RunIdCandidate = "run-completed",
            LeftRoot = "L", RightRoot = "R",
            SyncMode = SyncMode.OneWayLeftToRight, CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        };
        var job = await host.JobStore.CreateJobAsync(plan);
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Completed);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.CancelAsync("run-completed"));

        Assert.False(host.PauseController.IsCancelRequested("run-completed"));
    }

    private static Task WritePlanAsync(string path, string runId) =>
        new JsonSyncPlanWriter().WriteAsync(new SyncPlan
        {
            RunIdCandidate = runId,
            LeftRoot = "L",
            RightRoot = "R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        }, path);

    private static SyncPlan SuspiciousNewExtensionPlan() => new()
    {
        RunIdCandidate = "run-suspicious",
        LeftRoot = "L",
        RightRoot = "R",
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        GeneratedAt = DateTimeOffset.UtcNow,
        Actions = Enumerable.Range(1, 50).Select(i => new SyncAction
        {
            ActionId = $"act-{i:0000}",
            RelativePath = RelativeFilePath.Parse($"photo-{i:0000}.jpg"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.OnlyInLeft,
            ExpectedSizeBytes = 100
        }).ToArray()
    };
}
