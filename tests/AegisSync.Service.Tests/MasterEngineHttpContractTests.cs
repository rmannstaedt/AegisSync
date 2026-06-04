using System.Text.Json;
using AegisSync.Infrastructure;

namespace AegisSync.Service.Tests;

// Phase 8.1: HTTP contract tests for the wizard-supporting engine endpoints.
public sealed class MasterEngineHttpContractTests
{
    [Fact]
    public async Task Scan_WritesManifest_AndReturnsCounts()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        // Arrange: a folder with 2 files.
        var source = Path.Combine(host.JobsRoot, "..", "Source");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "a.txt"), "alpha");
        await File.WriteAllTextAsync(Path.Combine(source, "b.txt"), "beta");

        var result = await client.ScanAsync(new ScanRequestDto(source, Hash: true));

        Assert.True(File.Exists(result.ManifestPath));
        Assert.Equal(2, result.FileCount);
        Assert.Equal(0, result.ErrorCount);
        Assert.True(result.TotalBytes > 0);
    }

    [Fact]
    public async Task ScanEstimate_ReturnsCountsWithoutWritingManifest()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        var source = Path.Combine(host.JobsRoot, "..", "EstimateSource");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "a.txt"), "alpha");
        await File.WriteAllTextAsync(Path.Combine(source, "b.txt"), "beta");

        var result = await client.EstimateScanAsync(new ScanEstimateRequestDto(source));

        Assert.Equal(2, result.FileCount);
        Assert.Equal(0, result.ErrorCount);
        Assert.True(result.TotalBytes > 0);
        Assert.Empty(Directory.EnumerateFiles(host.ScratchFolder, "*.manifest.jsonl", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ScanEstimate_MissingFolderAllowed_ReturnsEmptyEstimate()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);
        var missing = Path.Combine(host.JobsRoot, "..", "MissingEstimate-" + Guid.NewGuid().ToString("N"));

        var result = await client.EstimateScanAsync(new ScanEstimateRequestDto(missing, AllowMissingAsEmpty: true));

        Assert.Equal(0, result.FileCount);
        Assert.Equal(0, result.ErrorCount);
        Assert.Equal(0, result.TotalBytes);
    }

    [Fact]
    public async Task WizardTask_Scan_CanBeStartedAndPolledToResult()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        var source = Path.Combine(host.JobsRoot, "..", "TaskSource");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "a.txt"), "alpha");

        var started = await client.StartScanTaskAsync(new ScanRequestDto(source, Hash: true));
        Assert.Equal("Scan", started.Kind);
        Assert.Contains(started.Status, new[] { "Queued", "Running", "Succeeded" });

        var completed = await WaitForWizardTaskAsync(client, started.TaskId);

        Assert.Equal("Succeeded", completed.Status);
        Assert.NotNull(completed.ScanResult);
        Assert.True(File.Exists(completed.ScanResult!.ManifestPath));
        Assert.Equal(1, completed.ScanResult.FileCount);
        Assert.True(File.Exists(Path.Combine(host.ScratchFolder, "Tasks", started.TaskId, "task.json")));

        var listed = await client.ListWizardTasksAsync();
        Assert.Contains(listed, t => t.TaskId == started.TaskId && t.Status == "Succeeded");
    }

    [Fact]
    public async Task WizardTask_ScanMissingFolderAllowed_WritesEmptyManifest()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);
        var missing = Path.Combine(host.JobsRoot, "..", "MissingDestination-" + Guid.NewGuid().ToString("N"));

        var started = await client.StartScanTaskAsync(new ScanRequestDto(
            missing, Hash: true, AllowMissingAsEmpty: true));
        var completed = await WaitForWizardTaskAsync(client, started.TaskId);

        Assert.Equal("Succeeded", completed.Status);
        Assert.NotNull(completed.ScanResult);
        Assert.True(File.Exists(completed.ScanResult!.ManifestPath));
        Assert.Equal(0, completed.ScanResult.FileCount);
        Assert.Equal(0, completed.ScanResult.ErrorCount);

        var manifest = await new JsonlManifestReader().ReadAsync(completed.ScanResult.ManifestPath);
        Assert.Equal(missing, manifest.Header.RootPath);
        Assert.Empty(manifest.Entries);
    }

    [Fact]
    public async Task WizardTask_RunPreparation_PreparesBothEndpointsAndReturnsPlan()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        var left = Path.Combine(host.JobsRoot, "..", "PrepareLeft");
        var right = Path.Combine(host.JobsRoot, "..", "PrepareRight");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        await File.WriteAllTextAsync(Path.Combine(left, "new.txt"), "new file");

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
    public async Task WizardTask_DeepVerification_WritesReportsAndResultPaths()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        var left = Path.Combine(host.JobsRoot, "..", "VerifyLeft");
        var right = Path.Combine(host.JobsRoot, "..", "VerifyRight");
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

        Assert.Equal("Succeeded", completed.Status);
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
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        var source = Path.Combine(host.JobsRoot, "..", "ClearTaskSource");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "a.txt"), "alpha");

        var completed = await client.StartScanTaskAsync(new ScanRequestDto(source, Hash: true));
        completed = await WaitForWizardTaskAsync(client, completed.TaskId);
        Assert.Equal("Succeeded", completed.Status);
        Assert.NotNull(completed.ScanResult);
        Assert.True(File.Exists(completed.ScanResult!.ManifestPath));

        var running = new WizardTaskDto(
            "manual-running",
            "Scan",
            "Running",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            null,
            new WizardTaskProgressDto("Scanning...", 0, 0, 0, null),
            null,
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
        Assert.False(File.Exists(completed.ScanResult.ManifestPath));
    }

    [Fact]
    public async Task WizardTask_ClearAll_RemovesAllPreparationRecords()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        var source = Path.Combine(host.JobsRoot, "..", "ClearAllTaskSource");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "a.txt"), "alpha");

        var completed = await client.StartScanTaskAsync(new ScanRequestDto(source, Hash: true));
        completed = await WaitForWizardTaskAsync(client, completed.TaskId);
        Assert.Equal("Succeeded", completed.Status);
        Assert.NotNull(completed.ScanResult);
        Assert.True(File.Exists(completed.ScanResult!.ManifestPath));

        var manual = new WizardTaskDto(
            "manual-running",
            "Scan",
            "Running",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            null,
            new WizardTaskProgressDto("Scanning...", 0, 0, 0, null),
            null,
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
        Assert.False(File.Exists(completed.ScanResult.ManifestPath));
    }

    [Fact]
    public async Task WizardTask_ClearAll_RemovesOrphanScratchArtifactsButKeepsSubmitReferencedPlans()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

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
                EndpointJobsFolder = host.EndpointJobsFolder,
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
    public async Task Scan_NonexistentFolder_Returns400()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.ScanAsync(new ScanRequestDto(@"C:\does\not\exist\definitely", Hash: false)));
    }

    [Fact]
    public async Task Plan_FromTwoManifests_ProducesExpectedActionCounts()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        // Two folders: left has 2 files, right is empty → 2 CopyNew actions expected.
        var left = Path.Combine(host.JobsRoot, "..", "Left");
        var right = Path.Combine(host.JobsRoot, "..", "Right");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        await File.WriteAllTextAsync(Path.Combine(left, "a.txt"), "alpha");
        await File.WriteAllTextAsync(Path.Combine(left, "b.txt"), "beta");

        var ls = await client.ScanAsync(new ScanRequestDto(left, Hash: true));
        var rs = await client.ScanAsync(new ScanRequestDto(right, Hash: true));

        var planResult = await client.PlanAsync(new PlanRequestDto(
            LeftManifestPath: ls.ManifestPath,
            RightManifestPath: rs.ManifestPath,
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
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        var left = Path.Combine(host.JobsRoot, "..", "ApprovalLeft");
        var right = Path.Combine(host.JobsRoot, "..", "ApprovalRight");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        await File.WriteAllTextAsync(Path.Combine(left, "a.txt"), "alpha");

        var ls = await client.ScanAsync(new ScanRequestDto(left, Hash: true));
        var rs = await client.ScanAsync(new ScanRequestDto(right, Hash: true));
        var plan = await client.PlanAsync(new PlanRequestDto(
            ls.ManifestPath, rs.ManifestPath, "OneWayLeftToRight", "Checksum"));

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
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);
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
    public async Task Preflight_AdHocPair_ReturnsIssuesList()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        var existing = Path.Combine(host.JobsRoot, "..", "PreflightLeft");
        Directory.CreateDirectory(existing);

        var result = await client.PreflightAsync(new PreflightRequestDto(
            ProfilePath: null,
            LeftPath: existing,
            RightPath: @"H:\NeverExisted_" + Guid.NewGuid().ToString("N"),
            PlanPath: null));

        Assert.NotNull(result);
        // Right path doesn't exist → at minimum, a warning is reported.
        Assert.Contains(result.Issues, i => i.Code == "PREFLIGHT_RIGHT_MISSING");
    }

    [Fact]
    public async Task Profiles_SaveListGet_RoundTrips()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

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
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        var loaded = await client.GetProfileAsync("never-saved-" + Guid.NewGuid().ToString("N"));
        Assert.Null(loaded);
    }

    [Fact]
    public async Task Profiles_Delete_RemovesSavedProfile()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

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
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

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
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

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
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        await File.WriteAllTextAsync(Path.Combine(host.SubmitFolder, "queued.submit.json"), "{}");
        Directory.CreateDirectory(Path.Combine(host.EndpointJobsFolder, "incoming"));
        await File.WriteAllTextAsync(Path.Combine(host.EndpointJobsFolder, "incoming", "marker.ready.json"), "{}");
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
        Assert.Empty(Directory.EnumerateFiles(host.EndpointJobsFolder, "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFileSystemEntries(host.ProfilesFolder));
        Assert.Empty(Directory.EnumerateFileSystemEntries(host.ScratchFolder));
        Assert.Empty(Directory.EnumerateFileSystemEntries(host.DeepVerificationRoot));
    }

    [Fact]
    public async Task Setup_ClearAllPreview_ReturnsConcreteEntriesWithoutDeleting()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        var queued = Path.Combine(host.SubmitFolder, "queued.submit.json");
        var profile = Path.Combine(host.ProfilesFolder, "photos.profile.json");
        var firebirdIncoming = Path.Combine(host.EndpointJobRoots["firebird"], "incoming", "source.ready.json");
        await File.WriteAllTextAsync(queued, "{}");
        await File.WriteAllTextAsync(profile, "{}");
        Directory.CreateDirectory(Path.GetDirectoryName(firebirdIncoming)!);
        await File.WriteAllTextAsync(firebirdIncoming, "{}");

        var preview = await client.PreviewClearAllDataAsync();

        var entries = preview.Paths.SelectMany(p => p.Entries).Select(e => e.Path).ToArray();
        Assert.Contains(queued, entries);
        Assert.Contains(profile, entries);
        Assert.Contains(firebirdIncoming, entries);
        Assert.Contains(preview.Paths, p => p.Name == "Endpoint jobs (firebird)" && p.Kind == "EndpointJobsRoot");
        Assert.Contains(preview.Paths, p => p.Name == "Endpoint jobs (aegis)" && p.Kind == "EndpointJobsRoot");
        Assert.True(File.Exists(queued));
        Assert.True(File.Exists(profile));
        Assert.True(File.Exists(firebirdIncoming));
    }

    [Fact]
    public async Task Setup_ClearSelected_RemovesOnlyRequestedResetAreas()
    {
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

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
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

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
        await using var host = await MasterHttpHostFixture.StartAsync();
        using var client = new HttpMasterControlClient(host.BaseAddress);

        host.WizardTaskStore.Save(new WizardTaskDto(
            TaskId: "wiz-running",
            Kind: "Scan",
            Status: "Running",
            CreatedAt: DateTimeOffset.UtcNow,
            StartedAt: DateTimeOffset.UtcNow,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto("Scanning...", 0, 0, 0, null),
            ScanResult: null,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.ClearAllDataAsync());

        Assert.Contains("active-wizard-tasks-present", ex.Message);
        Assert.NotNull(host.WizardTaskStore.Read("wiz-running"));
    }

    private static async Task<WizardTaskDto> WaitForWizardTaskAsync(
        HttpMasterControlClient client,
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
                    Reason = ActionReason.OnlyInLeft,
                    ExpectedSizeBytes = bytes
                }
            ]
        }, path);
}
