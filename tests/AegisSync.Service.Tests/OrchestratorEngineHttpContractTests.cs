using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AegisSync.Infrastructure;

namespace AegisSync.Service.Tests;

// Phase 8.1: HTTP contract tests for the wizard-supporting engine endpoints.
public sealed class OrchestratorEngineHttpContractTests
{
    [Fact]
    public async Task WizardTask_RunPreparation_PreparesBothEndpointsAndReturnsPlan()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var left = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "PrepareLeft"));
        var right = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "PrepareRight"));
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        await File.WriteAllTextAsync(Path.Combine(left, "new.txt"), "new file");
        await SaveProfileAsync(client, "prepare", "Prepare", left, right);

        var result = await client.PrepareRunAsync(new RunPreparationRequestDto(
            JobName: "Prepare",
            FolderPairs:
            [
                new RunPreparationFolderPairDto(
                    "pair-1",
                    "Pair 1",
                    IsEnabled: true,
                    left,
                    right,
                    LeftEndpointId: null,
                    RightEndpointId: null,
                    "OneWayLeftToRight",
                    "Checksum")
            ],
            JobDefinitionName: "prepare"));

        var plan = Assert.Single(result.Plans);
        Assert.True(File.Exists(plan.PlanPath));
        Assert.Equal(left, plan.LeftRoot);
        Assert.Equal(right, plan.RightRoot);
        Assert.Equal(1, plan.CopyNew);
        Assert.Equal("Succeeded", result.Snapshot.Status);
        Assert.Contains(result.Snapshot.Endpoints, e => e.EndpointId == "firebird" && e.Side == "Left");
        Assert.Contains(result.Snapshot.Endpoints, e => e.EndpointId == "aegis" && e.Side == "Right");
        Assert.NotEmpty(Directory.EnumerateFiles(host.ScratchFolder, "*.imported.manifest.jsonl"));
    }

    [Fact]
    public async Task WizardTask_RunPreparationTask_ReturnsPlansAndPairResultsAfterHttpRoundTrip()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var left = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "PrepareTaskLeft"));
        var right = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "PrepareTaskRight"));
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        await File.WriteAllTextAsync(Path.Combine(left, "new.txt"), "new file");
        await SaveProfileAsync(client, "prepare-task", "Prepare task", left, right);

        var started = await client.StartRunPreparationTaskAsync(new RunPreparationRequestDto(
            JobName: "Prepare task",
            FolderPairs:
            [
                new RunPreparationFolderPairDto(
                    "pair-1",
                    "Pair 1",
                    IsEnabled: true,
                    left,
                    right,
                    LeftEndpointId: null,
                    RightEndpointId: null,
                    "OneWayLeftToRight",
                    "Checksum")
            ],
            JobDefinitionName: "prepare-task"));

        var completed = await WaitForWizardTaskAsync(client, started.TaskId);

        Assert.Equal("Succeeded", completed.Status);
        Assert.NotNull(completed.RunPreparationResult);
        var result = completed.RunPreparationResult!;
        var plan = Assert.Single(result.Plans);
        Assert.True(File.Exists(plan.PlanPath));
        var pairResult = Assert.Single(result.PairResults);
        Assert.Equal("pair-1", pairResult.FolderPairId);
        Assert.Equal("Planned", pairResult.Status);
        Assert.NotNull(pairResult.Plan);
    }

    [Fact]
    public async Task WizardTask_RunPreparation_RejectsStartWhileSameJobIsShuttingDown()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        await SaveProfileAsync(client, "prepare", "Prepare", @"C:\Left", @"C:\Right");

        host.WizardTaskStore.Save(new WizardTaskDto(
            TaskId: "wiz-cancelling",
            Kind: "RunPreparation",
            Status: "Cancelling",
            CreatedAt: DateTimeOffset.UtcNow,
            StartedAt: DateTimeOffset.UtcNow,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto("Cancelling...", 0, 0, 0, null),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            JobDefinitionName: "prepare"));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.StartRunPreparationTaskAsync(
            new RunPreparationRequestDto(
                JobName: "Prepare",
                FolderPairs:
                [
                    new RunPreparationFolderPairDto(
                        "pair-1",
                        "Pair 1",
                        IsEnabled: true,
                        @"C:\Left",
                        @"C:\Right",
                        LeftEndpointId: null,
                        RightEndpointId: null,
                        "OneWayLeftToRight",
                        "Checksum")
                ],
                JobDefinitionName: "prepare")));

        Assert.Equal(System.Net.HttpStatusCode.Conflict, ex.StatusCode);
        Assert.Contains("job-not-ready", ex.Message);
        Assert.Contains("shutting down", ex.Message);
    }

    [Fact]
    public async Task WizardTask_DeepVerification_WritesReportsAndResultPaths()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var left = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "VerifyLeft"));
        var right = Path.GetFullPath(Path.Combine(host.JobsRoot, "..", "VerifyRight"));
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        await File.WriteAllTextAsync(Path.Combine(left, "same.txt"), "same");
        await File.WriteAllTextAsync(Path.Combine(right, "same.txt"), "same");
        await File.WriteAllTextAsync(Path.Combine(left, "different.txt"), "left");
        await File.WriteAllTextAsync(Path.Combine(right, "different.txt"), "right");

        await client.SaveProfileAsync(new SaveProfileRequestDto(
            "verify-profile",
            new ProfileDto(
                SchemaVersion: "1",
                Id: "verify-profile",
                Name: "Verify Profile",
                FolderPairs:
                [
                    new FolderPairDto(
                        "pair-1", "Pair 1", true,
                        left, right,
                        null, null,
                        "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                        "ReportOnly", "LeaveUnresolved")
                ],
                Endpoints: [])));

        var started = await client.StartDeepVerificationTaskAsync(new DeepVerificationRequestDto("verify-profile"));
        Assert.Equal("DeepVerification", started.Kind);
        Assert.Equal("verify-profile", started.JobDefinitionName);

        var completed = await WaitForWizardTaskAsync(client, started.TaskId);

        Assert.True(
            string.Equals("Succeeded", completed.Status, StringComparison.Ordinal),
            completed.ErrorMessage ?? $"Task status was {completed.Status}.");
        Assert.Equal("verify-profile", completed.JobDefinitionName);
        Assert.NotNull(completed.DeepVerificationResult);
        Assert.Equal(1, completed.DeepVerificationResult!.Problems);
        Assert.True(File.Exists(completed.DeepVerificationResult.MarkdownReportPath));
        Assert.True(File.Exists(completed.DeepVerificationResult.JsonReportPath));
        Assert.StartsWith(host.DeepVerificationRoot, completed.DeepVerificationResult.OutputFolder, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WizardTask_ClearCompleted_RemovesTerminalRecordsOnly()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var leftManifest = await WriteManifestAsync(
            Path.Combine(host.ScratchFolder, "clear-left.manifest.jsonl"),
            "L",
            ("a.txt", "alpha"));
        var rightManifest = await WriteManifestAsync(
            Path.Combine(host.ScratchFolder, "clear-right.manifest.jsonl"),
            "R");

        var completed = await client.StartPlanTaskAsync(new PlanRequestDto(
            leftManifest,
            rightManifest,
            "OneWayLeftToRight",
            "Checksum"));
        completed = await WaitForWizardTaskAsync(client, completed.TaskId);
        Assert.True(
            string.Equals("Succeeded", completed.Status, StringComparison.Ordinal),
            completed.ErrorMessage ?? $"Task status was {completed.Status}.");
        Assert.NotNull(completed.PlanResult);
        Assert.True(File.Exists(completed.PlanResult!.PlanPath));

        var running = new WizardTaskDto(
            "manual-running",
            "RunPreparation",
            "Running",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            null,
            new WizardTaskProgressDto("Preparing run...", 0, 0, 0, null),
            null,
            null,
            null);
        var runningFolder = Path.Combine(host.ScratchFolder, "Tasks", running.TaskId);
        Directory.CreateDirectory(runningFolder);
        await File.WriteAllTextAsync(
            Path.Combine(runningFolder, "task.json"),
            JsonSerializer.Serialize(running, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            }));

        var deleted = await client.ClearCompletedWizardTasksAsync();

        Assert.True(deleted >= 1);
        Assert.Null(await client.GetWizardTaskAsync(completed.TaskId));
        Assert.NotNull(await client.GetWizardTaskAsync(running.TaskId));
        Assert.False(File.Exists(completed.PlanResult.PlanPath));
    }

    [Fact]
    public async Task WizardTask_ClearAll_RemovesAllPreparationRecords()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var leftManifest = await WriteManifestAsync(
            Path.Combine(host.ScratchFolder, "clear-all-left.manifest.jsonl"),
            "L",
            ("a.txt", "alpha"));
        var rightManifest = await WriteManifestAsync(
            Path.Combine(host.ScratchFolder, "clear-all-right.manifest.jsonl"),
            "R");

        var completed = await client.StartPlanTaskAsync(new PlanRequestDto(
            leftManifest,
            rightManifest,
            "OneWayLeftToRight",
            "Checksum"));
        completed = await WaitForWizardTaskAsync(client, completed.TaskId);
        Assert.True(
            string.Equals("Succeeded", completed.Status, StringComparison.Ordinal),
            completed.ErrorMessage ?? $"Task status was {completed.Status}.");
        Assert.NotNull(completed.PlanResult);
        Assert.True(File.Exists(completed.PlanResult!.PlanPath));

        var manual = new WizardTaskDto(
            "manual-running",
            "RunPreparation",
            "Running",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            null,
            new WizardTaskProgressDto("Preparing run...", 0, 0, 0, null),
            null,
            null,
            null);
        var runningFolder = Path.Combine(host.ScratchFolder, "Tasks", manual.TaskId);
        Directory.CreateDirectory(runningFolder);
        await File.WriteAllTextAsync(
            Path.Combine(runningFolder, "task.json"),
            JsonSerializer.Serialize(manual, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            }));

        var deleted = await client.ClearWizardTasksAsync();

        Assert.True(deleted >= 2);
        Assert.Empty(await client.ListWizardTasksAsync());
        Assert.False(File.Exists(completed.PlanResult.PlanPath));
    }

    [Fact]
    public async Task WizardTask_ClearAll_RemovesOrphanScratchArtifactsButKeepsSubmitReferencedPlans()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var referencedPlan = Path.Combine(host.ScratchFolder, "referenced.plan.json");
        var orphanPlan = Path.Combine(host.ScratchFolder, "orphan.plan.json");
        var orphanManifest = Path.Combine(host.ScratchFolder, "orphan.manifest.jsonl");
        await File.WriteAllTextAsync(referencedPlan, "{}");
        await File.WriteAllTextAsync(orphanPlan, "{}");
        await File.WriteAllTextAsync(orphanManifest, "{}");
        await SubmitProtocol.WriteAsync(
            new SubmitRequest
            {
                RunId = "referenced-run",
                PlanPath = referencedPlan,
                SubmittedAt = DateTimeOffset.UtcNow
            },
            host.SubmitFolder);

        var deleted = await client.ClearWizardTasksAsync();

        Assert.Equal(0, deleted);
        Assert.True(File.Exists(referencedPlan));
        Assert.False(File.Exists(orphanPlan));
        Assert.False(File.Exists(orphanManifest));
    }

    [Fact]
    public async Task Plan_FromTwoManifests_ProducesExpectedActionCounts()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var leftManifest = await WriteManifestAsync(
            Path.Combine(host.ScratchFolder, "left.manifest.jsonl"),
            "Left",
            ("a.txt", "alpha"),
            ("b.txt", "beta"));
        var rightManifest = await WriteManifestAsync(
            Path.Combine(host.ScratchFolder, "right.manifest.jsonl"),
            "Right");

        var planResult = await client.PlanAsync(new PlanRequestDto(
            LeftManifestPath: leftManifest,
            RightManifestPath: rightManifest,
            SyncMode: "OneWayLeftToRight",
            CompareMode: "Checksum"));

        Assert.True(File.Exists(planResult.PlanPath));
        Assert.Equal(2, planResult.TotalActions);
        Assert.Equal(2, planResult.CopyNew);
        Assert.Equal(0, planResult.CopyOverwrite);
        Assert.Equal(2, planResult.Actions.Count);
    }

    [Fact]
    public async Task PlanApprovals_PersistsUserChoicesIntoPlanArtifact()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var leftManifest = await WriteManifestAsync(
            Path.Combine(host.ScratchFolder, "approval-left.manifest.jsonl"),
            "ApprovalLeft",
            ("a.txt", "alpha"));
        var rightManifest = await WriteManifestAsync(
            Path.Combine(host.ScratchFolder, "approval-right.manifest.jsonl"),
            "ApprovalRight");
        var plan = await client.PlanAsync(new PlanRequestDto(
            leftManifest, rightManifest, "OneWayLeftToRight", "Checksum"));

        var updated = await client.SavePlanApprovalsAsync(new PlanApprovalRequestDto(
            plan.PlanPath,
            [new PlanActionApprovalDto(plan.Actions[0].ActionId, "Ignore")]));

        Assert.Equal("Ignore", Assert.Single(updated.Actions).Approval);
        var reloaded = await new JsonSyncPlanReader().ReadAsync(plan.PlanPath);
        Assert.Equal(PlanActionApproval.Ignore, Assert.Single(reloaded.Actions).Approval);
    }

    [Fact]
    public async Task DestinationSpaceCheck_UsesSubmittedApprovalsAcrossPlans()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var drive = new DriveInfo(Path.GetPathRoot(host.JobsRoot)!);
        var perPlanBytes = drive.AvailableFreeSpace / 2;
        var firstPlan = Path.Combine(host.JobsRoot, "space-check-1.plan.json");
        var secondPlan = Path.Combine(host.JobsRoot, "space-check-2.plan.json");
        await WriteCopyPlanAsync(firstPlan, "space-check-1", Path.Combine(host.JobsRoot, "dest-a"), perPlanBytes);
        await WriteCopyPlanAsync(secondPlan, "space-check-2", Path.Combine(host.JobsRoot, "dest-b"), perPlanBytes);

        var blocked = await client.CheckDestinationSpaceAsync(new DestinationSpaceCheckRequestDto(
        [
            new PlanApprovalRequestDto(firstPlan, [new PlanActionApprovalDto("act-0001", "Process")]),
            new PlanApprovalRequestDto(secondPlan, [new PlanActionApprovalDto("act-0001", "Process")])
        ]));

        Assert.Contains(blocked.Issues, i => i.Code == "PREFLIGHT_INSUFFICIENT_FREE_SPACE");

        var unblocked = await client.CheckDestinationSpaceAsync(new DestinationSpaceCheckRequestDto(
        [
            new PlanApprovalRequestDto(firstPlan, [new PlanActionApprovalDto("act-0001", "Ignore")]),
            new PlanApprovalRequestDto(secondPlan, [new PlanActionApprovalDto("act-0001", "Process")])
        ]));

        Assert.DoesNotContain(unblocked.Issues, i => string.Equals(i.Severity, "Error", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Preflight_WithoutProfile_ReturnsBadRequest()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.PreflightAsync(new PreflightRequestDto(
            ProfilePath: null,
            PlanPath: null)));

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, ex.StatusCode);
    }

    [Fact]
    public async Task WizardTask_RunPreparation_WithoutJobDefinition_ReturnsBadRequest()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.StartRunPreparationTaskAsync(
            new RunPreparationRequestDto(
                JobName: "One-shot raw pair",
                FolderPairs:
                [
                    new RunPreparationFolderPairDto(
                        "pair-1",
                        "Pair 1",
                        IsEnabled: true,
                        @"C:\Left",
                        @"C:\Right",
                        LeftEndpointId: null,
                        RightEndpointId: null,
                        "OneWayLeftToRight",
                        "Checksum")
                ],
                JobDefinitionName: null)));

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, ex.StatusCode);
    }

    [Fact]
    public async Task WizardTask_RunPreparation_WithPairRootsNotInJobDefinition_ReturnsBadRequest()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        await SaveProfileAsync(client, "saved-profile", "Saved Profile", @"C:\SavedLeft", @"C:\SavedRight");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.StartRunPreparationTaskAsync(
            new RunPreparationRequestDto(
                JobName: "Raw pair wearing a profile name",
                FolderPairs:
                [
                    new RunPreparationFolderPairDto(
                        "pair-1",
                        "Pair 1",
                        IsEnabled: true,
                        @"C:\OtherLeft",
                        @"C:\OtherRight",
                        LeftEndpointId: null,
                        RightEndpointId: null,
                        "OneWayLeftToRight",
                        "Checksum")
                ],
                JobDefinitionName: "saved-profile")));

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, ex.StatusCode);
    }

    [Fact]
    public async Task Profiles_SaveListGet_RoundTrips()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var dto = new ProfileDto(
            SchemaVersion: "1",
            Id: "my-id",
            Name: "My Profile",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "Pair 1", true,
                    @"C:\Source", @"H:\Dest",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "ReportOnly", "LeaveUnresolved")
            ],
            Endpoints: []);

        await client.SaveProfileAsync(new SaveProfileRequestDto("test-profile", dto));

        var list = await client.ListProfilesAsync();
        Assert.Contains(list, s => s.Name == "test-profile");

        var loaded = await client.GetProfileAsync("test-profile");
        Assert.NotNull(loaded);
        Assert.Equal("my-id", loaded!.Id);
        Assert.Single(loaded.FolderPairs);
        Assert.Equal(@"C:\Source", loaded.FolderPairs[0].LeftPath);
    }

    [Fact]
    public async Task Profiles_GetUnknown_ReturnsNull()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var loaded = await client.GetProfileAsync("never-saved-" + Guid.NewGuid().ToString("N"));
        Assert.Null(loaded);
    }

    [Fact]
    public async Task Profiles_Delete_RemovesSavedProfile()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var dto = new ProfileDto(
            SchemaVersion: "1",
            Id: "delete-me",
            Name: "Delete Me",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "Pair 1", true,
                    @"C:\Source", @"H:\Dest",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "ReportOnly", "LeaveUnresolved")
            ],
            Endpoints: []);

        await client.SaveProfileAsync(new SaveProfileRequestDto("delete-me", dto));
        await client.DeleteProfileAsync("delete-me");

        Assert.Null(await client.GetProfileAsync("delete-me"));
        Assert.DoesNotContain(await client.ListProfilesAsync(), p => p.Name == "delete-me");
        Assert.False(File.Exists(Path.Combine(host.ProfilesFolder, "delete-me.profile.json")));
    }

    [Fact]
    public async Task Profiles_SaveInvalidProfile_Returns400()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var dto = new ProfileDto(
            SchemaVersion: "1",
            Id: "",
            Name: "Invalid",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "Pair 1", true,
                    @"C:\Same", @"C:\Same",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "ReportOnly", "LeaveUnresolved")
            ],
            Endpoints: []);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SaveProfileAsync(new SaveProfileRequestDto("invalid-profile", dto)));
    }

    [Fact]
    public async Task Profiles_SaveInvalidEnum_Returns400AndLeavesExistingProfileUnchanged()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var valid = new ProfileDto(
            SchemaVersion: "1",
            Id: "strict-profile",
            Name: "Strict Profile",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "Pair 1", true,
                    @"C:\Source", @"H:\Dest",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "ReportOnly", "LeaveUnresolved")
            ],
            Endpoints: []);
        await client.SaveProfileAsync(new SaveProfileRequestDto("strict-profile", valid));

        var invalid = valid with
        {
            FolderPairs =
            [
                valid.FolderPairs[0] with { CompareMode = "Checksumm" }
            ]
        };

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.SaveProfileAsync(new SaveProfileRequestDto("strict-profile", invalid)));

        Assert.Contains("invalid-profile-value", ex.Message);
        Assert.Contains("profile.folderPairs[0].compareMode", ex.Message);
        Assert.Contains("Checksumm", ex.Message);

        var loaded = await client.GetProfileAsync("strict-profile");
        Assert.NotNull(loaded);
        Assert.Equal("Checksum", loaded!.FolderPairs[0].CompareMode);
        var fileText = await File.ReadAllTextAsync(Path.Combine(host.ProfilesFolder, "strict-profile.profile.json"));
        Assert.DoesNotContain("Checksumm", fileText);
    }

    [Fact]
    public async Task Setup_ClearAll_RemovesJobsProfilesAndRunData()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        await File.WriteAllTextAsync(Path.Combine(host.SubmitFolder, "queued.submit.json"), "{}");
        var aegisJobsRoot = host.EndpointJobRoots["aegis"];
        Directory.CreateDirectory(Path.Combine(aegisJobsRoot, "incoming"));
        await File.WriteAllTextAsync(Path.Combine(aegisJobsRoot, "incoming", "job.endpoint-work.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(host.ProfilesFolder, "photos.profile.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(host.ScratchFolder, "left.manifest.jsonl"), "{}");
        await File.WriteAllTextAsync(Path.Combine(host.ScratchFolder, "plan.plan.json"), "{}");
        var deepRun = Path.Combine(host.DeepVerificationRoot, "deep-run");
        Directory.CreateDirectory(deepRun);
        await File.WriteAllTextAsync(Path.Combine(deepRun, "deep-verification.json"), "{}");

        var job = await host.JobStore.CreateJobAsync(new SyncPlan
        {
            RunIdCandidate = "run-to-clear",
            LeftRoot = "L",
            RightRoot = "R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        });
        await host.JobStore.UpdateStatusAsync(job, JobStatus.Completed);

        var result = await client.ClearAllDataAsync();

        Assert.Contains(result.Paths, p => p.Name == "Jobs" && p.DeletedEntries > 0);
        Assert.Empty(Directory.EnumerateFileSystemEntries(host.SubmitFolder));
        Assert.Empty(Directory.EnumerateFileSystemEntries(host.JobsRoot));
        Assert.Empty(Directory.EnumerateFiles(aegisJobsRoot, "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFileSystemEntries(host.ProfilesFolder));
        Assert.Empty(Directory.EnumerateFileSystemEntries(host.ScratchFolder));
        Assert.Empty(Directory.EnumerateFileSystemEntries(host.DeepVerificationRoot));
    }

    [Fact]
    public async Task Setup_ClearAllPreview_ReturnsConcreteEntriesWithoutDeleting()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var queued = Path.Combine(host.SubmitFolder, "queued.submit.json");
        var profile = Path.Combine(host.ProfilesFolder, "photos.profile.json");
        var firebirdIncoming = Path.Combine(host.EndpointJobRoots["firebird"], "incoming", "source.endpoint-work.json");
        await File.WriteAllTextAsync(queued, "{}");
        await File.WriteAllTextAsync(profile, "{}");
        Directory.CreateDirectory(Path.GetDirectoryName(firebirdIncoming)!);
        await File.WriteAllTextAsync(firebirdIncoming, "{}");

        var preview = await client.PreviewClearAllDataAsync();

        var entries = preview.Paths.SelectMany(p => p.Entries).Select(e => e.Path).ToArray();
        Assert.Contains(queued, entries);
        Assert.Contains(profile, entries);
        Assert.Contains(firebirdIncoming, entries);
        Assert.Contains(preview.Paths, p => p.Name == "Endpoint work (firebird)" && p.Kind == "EndpointJobsRoot");
        Assert.Contains(preview.Paths, p => p.Name == "Endpoint work (aegis)" && p.Kind == "EndpointJobsRoot");
        Assert.True(File.Exists(queued));
        Assert.True(File.Exists(profile));
        Assert.True(File.Exists(firebirdIncoming));
    }

    [Fact]
    public async Task Setup_ClearSelected_RemovesOnlyRequestedResetAreas()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        var queued = Path.Combine(host.SubmitFolder, "queued.submit.json");
        var profile = Path.Combine(host.ProfilesFolder, "photos.profile.json");
        await File.WriteAllTextAsync(queued, "{}");
        await File.WriteAllTextAsync(profile, "{}");

        var preview = await client.PreviewClearAllDataAsync(["Profiles"]);

        var previewPath = Assert.Single(preview.Paths);
        Assert.Equal("Profiles", previewPath.Kind);
        Assert.Equal(profile, Assert.Single(previewPath.Entries).Path);
        Assert.True(File.Exists(queued));

        var result = await client.ClearAllDataAsync(["Profiles"]);

        Assert.Contains(result.Paths, p => p.Name == "Profiles" && p.DeletedEntries == 1);
        Assert.True(File.Exists(queued));
        Assert.False(File.Exists(profile));
    }

    [Fact]
    public async Task Setup_ClearAll_RejectsActiveJobs()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        await host.JobStore.CreateJobAsync(new SyncPlan
        {
            RunIdCandidate = "active-job",
            LeftRoot = "L",
            RightRoot = "R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        });

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.ClearAllDataAsync());

        Assert.Contains("active-jobs-present", ex.Message);
        Assert.True(Directory.Exists(Path.Combine(host.JobsRoot, "active-job")));
    }

    [Fact]
    public async Task Setup_ClearAll_RejectsActiveWizardTasks()
    {
        await using var host = await OrchestratorHttpHostFixture.StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);

        host.WizardTaskStore.Save(new WizardTaskDto(
            TaskId: "wiz-running",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: DateTimeOffset.UtcNow,
            StartedAt: DateTimeOffset.UtcNow,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto("Preparing run...", 0, 0, 0, null),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.ClearAllDataAsync());

        Assert.Contains("active-wizard-tasks-present", ex.Message);
        Assert.NotNull(host.WizardTaskStore.Read("wiz-running"));
    }

    private static async Task<WizardTaskDto> WaitForWizardTaskAsync(
        HttpOrchestratorControlClient client,
        string taskId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            var task = await client.GetWizardTaskAsync(taskId, timeout.Token);
            Assert.NotNull(task);
            if (task!.Status is "Succeeded" or "Failed" or "Cancelled")
                return task;
            await Task.Delay(100, timeout.Token);
        }
    }

    private static async Task<string> WriteManifestAsync(
        string path,
        string root,
        params (string RelativePath, string Contents)[] files)
    {
        await using var session = new JsonlManifestWriter().Open(path);
        await session.WriteHeaderAsync(new ManifestHeader
        {
            RunId = Guid.NewGuid().ToString("N"),
            FolderPairId = "pair-1",
            RootPath = root,
            ScannedAt = DateTimeOffset.UtcNow
        });

        foreach (var file in files)
        {
            var bytes = Encoding.UTF8.GetBytes(file.Contents);
            await session.WriteFileEntryAsync(new ManifestFileEntry
            {
                RelativePath = RelativeFilePath.Parse(file.RelativePath),
                SizeBytes = bytes.Length,
                LastModifiedUtc = DateTimeOffset.UtcNow,
                ChecksumAlgorithm = "SHA-256",
                Checksum = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
            });
        }

        await session.WriteFooterAsync(new ManifestFooter
        {
            TotalFiles = files.Length,
            TotalErrors = 0,
            CompletedAt = DateTimeOffset.UtcNow
        });
        return path;
    }

    private static Task WriteCopyPlanAsync(
        string path,
        string runId,
        string rightRoot,
        long bytes) =>
        new JsonSyncPlanWriter().WriteAsync(new SyncPlan
        {
            RunIdCandidate = runId,
            LeftRoot = @"C:\L",
            RightRoot = rightRoot,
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
                    Reason = ActionReason.MissingRight,
                    ExpectedSizeBytes = bytes
                }
            ]
        }, path);

    private static Task SaveProfileAsync(
        HttpOrchestratorControlClient client,
        string name,
        string displayName,
        string left,
        string right) =>
        client.SaveProfileAsync(new SaveProfileRequestDto(
            name,
            new ProfileDto(
                SchemaVersion: "1",
                Id: name,
                Name: displayName,
                FolderPairs:
                [
                    new FolderPairDto(
                        "pair-1", "Pair 1", true,
                        left, right,
                        null, null,
                        "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                        "ReportOnly", "LeaveUnresolved")
                ],
                Endpoints: [])));
}
