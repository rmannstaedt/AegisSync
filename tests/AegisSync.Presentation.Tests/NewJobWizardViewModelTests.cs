namespace AegisSync.Presentation.Tests;

public sealed class NewJobWizardViewModelTests
{
    [Fact]
    public void CanGoNext_FromPairs_IsFalseUntilNameLeftAndRightProvided()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient());
        Assert.Equal(WizardStep.Pairs, vm.CurrentStep);
        Assert.False(vm.CanGoNext);

        vm.JobName = "Photos";
        Assert.False(vm.CanGoNext);

        vm.PairsStep.LeftPath = @"C:\Source";
        Assert.False(vm.CanGoNext);

        vm.PairsStep.RightPath = @"H:\Dest";
        Assert.True(vm.CanGoNext);
    }

    [Fact]
    public void UseFocusedRunShell_IsEnabledOnlyAfterLeavingTheJobSetupStep()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient());

        Assert.False(vm.UseFocusedRunShell);

        vm.CurrentStep = WizardStep.Preflight;
        Assert.True(vm.UseFocusedRunShell);

        vm.CurrentStep = WizardStep.PlanReview;
        Assert.True(vm.UseFocusedRunShell);

        vm.CurrentStep = WizardStep.Submit;
        Assert.True(vm.UseFocusedRunShell);

        vm.CurrentStep = WizardStep.Pairs;
        Assert.False(vm.UseFocusedRunShell);
    }

    [Fact]
    public void BuildReviewPlanPanel_ShowsInitialPreflightPlaceholderOnlyBeforeAnyPlanIsPrepared()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient());

        vm.CurrentStep = WizardStep.Preflight;

        Assert.True(vm.ShowBuildReviewPlanPanel);
    }

    [Fact]
    public void BuildReviewPlanPanel_StaysVisibleDuringLaterPairPreflight()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient())
        {
            CurrentStep = WizardStep.Preflight
        };
        var reviewedPlans = (List<PlanResultDto>)typeof(NewJobWizardViewModel)
            .GetField("_reviewedPlans", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(vm)!;
        reviewedPlans.Add(new PlanResultDto(
            "scratch/first.plan.json",
            @"C:\Source",
            @"H:\Dest",
            "OneWayLeftToRight",
            "Checksum",
            0,
            0,
            0,
            0,
            0,
            0,
            []));
        vm.CompareStep.Reset();
        vm.CompareStep.StatusMessage = "Preparing next folder pair...";

        Assert.True(vm.ShowBuildReviewPlanPanel);
        Assert.Equal("Preparing next folder pair...", vm.CompareStep.DisplayStatusText);
    }

    [Fact]
    public async Task NextAsync_FromPairs_RunsPreflightAndStaysOnPreflightUntilNoErrors()
    {
        var client = new FakeMasterControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto(
                [new PreflightIssueDto("Error", "TEST", "boom", null)])
        };
        var vm = new NewJobWizardViewModel(client);
        vm.JobName = "Photos";
        vm.PairsStep.LeftPath = @"C:\Source";
        vm.PairsStep.RightPath = @"H:\Dest";

        await vm.NextAsync();

        Assert.Equal(WizardStep.Preflight, vm.CurrentStep);
        Assert.Equal("Prepare", vm.CurrentStepLabel);
        Assert.Single(client.PreflightCalls);
        Assert.Empty(client.ScanCalls);
        Assert.Empty(client.PlanCalls);
        Assert.False(vm.CanGoNext);   // gated by Error
        Assert.Equal(1, vm.PreflightStep.ErrorCount);
    }

    [Fact]
    public async Task NextAsync_FirstCompareStartup_KeepsBuildReviewPanelVisibleWhileProgressDetailsWait()
    {
        NewJobWizardViewModel? vm = null;
        var scanStartObserved = false;
        var client = new FakeMasterControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto([]),
            StartScanTaskFactory = request =>
            {
                Assert.NotNull(vm);
                Assert.Equal(WizardStep.Compare, vm.CurrentStep);
                Assert.True(vm.ShowBuildReviewPlanPanel);
                Assert.False(vm.CompareStep.ShowLiveProgressDetails);
                scanStartObserved = true;
                return Task.FromResult(new WizardTaskDto(
                    TaskId: $"scan-{Guid.NewGuid():N}",
                    Kind: "Scan",
                    Status: "Succeeded",
                    CreatedAt: DateTimeOffset.UtcNow,
                    StartedAt: DateTimeOffset.UtcNow,
                    CompletedAt: DateTimeOffset.UtcNow,
                    Progress: new WizardTaskProgressDto(
                        "Scan complete.",
                        FilesProcessed: 1,
                        ErrorCount: 0,
                        BytesProcessed: 1,
                        CurrentPath: null,
                        TotalBytesExpected: 1,
                        TotalFilesExpected: 1),
                    ScanResult: new ScanResultDto(
                        $"{request.Folder}.manifest.jsonl",
                        FileCount: 1,
                        ErrorCount: 0,
                        TotalBytes: 1),
                    PlanResult: null,
                    PreflightResult: null,
                    ErrorMessage: null));
            }
        };
        vm = new NewJobWizardViewModel(client)
        {
            JobName = "Photos",
            PairsStep =
            {
                LeftPath = @"C:\Source",
                RightPath = @"H:\Dest"
            }
        };

        await vm.NextAsync();

        Assert.True(scanStartObserved);
    }

    [Fact]
    public void BuildReviewPlanPanel_StaysVisibleWhileLiveProgressDetailsWaitUntilReady()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient())
        {
            CurrentStep = WizardStep.Compare
        };
        vm.CompareStep.IsRunning = true;
        vm.CompareStep.StatusMessage = "Scanning files...";

        Assert.True(vm.ShowBuildReviewPlanPanel);
        Assert.False(vm.CompareStep.ShowLiveProgressDetails);

        vm.CompareStep.StatusMessage =
            $"Read: 10 MB{Environment.NewLine}Errors: 0{Environment.NewLine}ETA: ~10 sec";

        Assert.True(vm.ShowBuildReviewPlanPanel);
        Assert.True(vm.CompareStep.ShowLiveProgressDetails);

        typeof(CompareStepViewModel)
            .GetMethod("SetHasShownLiveProgressDetails", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(vm.CompareStep, [true]);
        vm.CompareStep.StatusMessage = "Scanning files...";

        Assert.False(vm.CompareStep.ShowLiveProgressDetails);
        Assert.True(vm.ShowBuildReviewPlanPanel);
    }

    [Fact]
    public async Task NextAsync_FromPairs_NormalizesManualPathInputsBeforePreflight()
    {
        var client = new FakeMasterControlClient();
        var vm = new NewJobWizardViewModel(client)
        {
            JobName = "Source Folder",
            PairsStep =
            {
                LeftPath = "\tC:\\Source Folder  ",
                RightPath = "  H:\\Destination Folder\t"
            }
        };

        await vm.NextAsync();

        Assert.Equal(@"C:\Source Folder", vm.PairsStep.LeftPath);
        Assert.Equal(@"H:\Destination Folder", vm.PairsStep.RightPath);
        var request = Assert.Single(client.PreflightCalls);
        Assert.Equal(@"C:\Source Folder", request.LeftPath);
        Assert.Equal(@"H:\Destination Folder", request.RightPath);
        var saved = Assert.Single(client.SaveProfileCalls);
        Assert.Equal("source-folder", saved.Name);
        Assert.Equal("Source Folder", saved.Profile.Name);
        Assert.Equal(@"C:\Source Folder", Assert.Single(saved.Profile.FolderPairs).LeftPath);
    }

    [Fact]
    public async Task NextAsync_FromPairs_RaisesJobDefinitionSaved()
    {
        var client = new FakeMasterControlClient();
        var vm = new NewJobWizardViewModel(client)
        {
            JobName = "Photos Backup",
            PairsStep =
            {
                LeftPath = @"C:\Source",
                RightPath = @"H:\Dest"
            }
        };
        string? savedDefinitionName = null;
        vm.JobDefinitionSaved += (_, name) => savedDefinitionName = name;

        await vm.NextAsync();

        Assert.Equal("photos-backup", savedDefinitionName);
    }

    [Fact]
    public async Task NextAsync_FromPairs_RunsPreflightThenCompare_AndWaitsBeforePlanReview()
    {
        var client = new FakeMasterControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto([]),
            PlanResultFactory = req => new PlanResultDto(
                PlanPath: @"C:\scratch\out.plan.json",
                LeftRoot: "L", RightRoot: "R",
                SyncMode: req.SyncMode, CompareMode: req.CompareMode,
                TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Verify: 0, Report: 0,
                TotalCopyBytes: 1024,
                Actions:
                [
                    new PlanActionDto("act-0001", "a.bin", "CopyNew", "OnlyInLeft", 100),
                    new PlanActionDto("act-0002", "b.bin", "CopyNew", "OnlyInLeft", 200),
                    new PlanActionDto("act-0003", "c.bin", "CopyNew", "OnlyInLeft", 724)
                ])
        };
        var vm = new NewJobWizardViewModel(client);
        vm.JobName = "Photos";
        vm.PairsStep.LeftPath = @"C:\Source";
        vm.PairsStep.RightPath = @"H:\Dest";

        await vm.NextAsync();   // prepare run: preflight, compare, then wait before combined review
        Assert.Equal(WizardStep.Compare, vm.CurrentStep);
        Assert.Equal("Prepare", vm.CurrentStepLabel);
        Assert.True(vm.CanGoNext);
        Assert.Equal("Review plan", vm.NextButtonText);
        Assert.True(vm.HasWizardStatus);
        Assert.Contains("Preflight complete", vm.WizardStatusText);
        Assert.Equal(2, client.ScanCalls.Count);
        Assert.Single(client.PlanCalls);
        Assert.Equal(@"C:\scratch\out.plan.json", vm.PlanPath);
        Assert.Equal(3, vm.PlanReviewStep.Actions.Count);
        Assert.Equal(3, vm.PlanReviewStep.Review.Summary.TotalActions);
        Assert.Contains("Plan ready", vm.WizardStatusText);
        Assert.Contains("Preparation complete", vm.WizardStatusText);

        await vm.NextAsync();

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.Equal("Plan review", vm.CurrentStepLabel);
        Assert.False(vm.CanGoNext);
    }

    [Fact]
    public void FinalPlanReview_RunIsEnabledWithoutSeparateApproval()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient())
        {
            CurrentStep = WizardStep.PlanReview,
            JobName = "Photos",
            EndpointJobsFolder = @"H:\AegisSyncJobs"
        };
        vm.PlanReviewStep.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 10,
            Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "OnlyInLeft", 10)]));

        Assert.False(vm.CanGoNext);
        Assert.True(vm.CanSubmit);
        Assert.True(vm.ShowRunButton);
    }

    [Fact]
    public void FinalPlanReview_ZeroActionPlanDoesNotEnableRun()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient())
        {
            CurrentStep = WizardStep.PlanReview,
            JobName = "Photos",
            EndpointJobsFolder = @"H:\AegisSyncJobs"
        };
        vm.PlanReviewStep.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 0, CopyNew: 0, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 0,
            Actions: []));

        Assert.False(vm.CanGoNext);
        Assert.False(vm.CanSubmit);
        Assert.False(vm.ShowRunButton);
    }

    [Fact]
    public async Task NextAsync_FromPairs_PreparesAllPairsThenWaitsBeforeCombinedReview()
    {
        NewJobWizardViewModel? vm = null;
        var client = new FakeMasterControlClient();
        client.PreflightResultFactory = _ =>
        {
            if (client.PreflightCalls.Count == 2)
            {
                Assert.NotNull(vm);
                Assert.True(vm.ShowBuildReviewPlanPanel);
                Assert.True(vm.ShowPreflightChecksPanel);
                Assert.True(vm.ShowPrepareWizardStatusPanel);
                Assert.Equal("Preflight passed.", vm.PreflightStep.PreflightStatusText);
                Assert.StartsWith("Plan ready:", vm.CompareStep.DisplayStatusText);
            }

            return new PreflightResultDto([]);
        };
        client.PlanResultFactory = _ =>
        {
            var index = client.PlanCalls.Count;
            return index == 1
                ? new PlanResultDto(
                    PlanPath: @"C:\scratch\pair-1.plan.json",
                    LeftRoot: "L", RightRoot: "R",
                    SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
                    TotalActions: 0, CopyNew: 0, CopyOverwrite: 0, Verify: 0, Report: 0,
                    TotalCopyBytes: 0,
                    Actions: [])
                : new PlanResultDto(
                    PlanPath: @"C:\scratch\pair-2.plan.json",
                    LeftRoot: "L", RightRoot: "R",
                    SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
                    TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
                    TotalCopyBytes: 10,
                    Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "OnlyInLeft", 10)]);
        };
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                Pair("photos", "Photos", @"D:\Photos", @"H:\Photos"),
                Pair("docs", "Docs", @"D:\Docs", @"H:\Docs")
            ],
            Endpoints: []);

        vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(summary);

        await vm.NextAsync();

        Assert.Equal(WizardStep.Compare, vm.CurrentStep);
        Assert.True(vm.CanGoNext);
        Assert.True(vm.ShowNextButton);
        Assert.False(vm.ShowRunButton);
        Assert.Equal("Review plan", vm.NextButtonText);
        Assert.Equal(2, client.PreflightCalls.Count);
        Assert.Collection(
            client.ScanEstimateCalls,
            call =>
            {
                Assert.Equal(@"D:\Photos", call.Folder);
                Assert.False(call.AllowMissingAsEmpty);
            },
            call =>
            {
                Assert.Equal(@"H:\Photos", call.Folder);
                Assert.True(call.AllowMissingAsEmpty);
            },
            call =>
            {
                Assert.Equal(@"D:\Docs", call.Folder);
                Assert.False(call.AllowMissingAsEmpty);
            },
            call =>
            {
                Assert.Equal(@"H:\Docs", call.Folder);
                Assert.True(call.AllowMissingAsEmpty);
            });
        Assert.Equal(4, client.ScanCalls.Count);
        Assert.Equal(2, client.PlanCalls.Count);
        Assert.Equal("2 folder pairs prepared", vm.CurrentPairLabel);
        Assert.DoesNotContain("plan review skipped", vm.WizardStatusText);
        Assert.Contains("Preparation complete", vm.WizardStatusText);
        Assert.Equal("2 plan artifacts prepared", vm.PlanPath);
        Assert.Single(vm.PlanReviewStep.Actions);
        Assert.Equal("docs", Assert.Single(vm.PlanReviewStep.Actions).FolderPairId);
        Assert.Equal(1, vm.PlanReviewStep.Review.Summary.TotalActions);

        await vm.NextAsync();

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.False(vm.ShowNextButton);
        Assert.True(vm.ShowRunButton);
    }

    [Fact]
    public async Task NextAsync_FromPairs_CurrentlyDrivesPairPreparationSeriallyFromPresentation()
    {
        var calls = new List<string>();
        var client = new FakeMasterControlClient();
        client.PreflightResultFactory = request =>
        {
            calls.Add($"preflight:{request.FolderPairId}");
            return new PreflightResultDto([]);
        };
        client.StartScanTaskFactory = request =>
        {
            calls.Add($"scan:{request.Folder}");
            var result = new ScanResultDto(
                $"{request.Folder}.manifest.jsonl",
                FileCount: 1,
                ErrorCount: 0,
                TotalBytes: 10);
            return Task.FromResult(new WizardTaskDto(
                TaskId: $"scan-{Guid.NewGuid():N}",
                Kind: "Scan",
                Status: "Succeeded",
                CreatedAt: DateTimeOffset.UtcNow,
                StartedAt: DateTimeOffset.UtcNow,
                CompletedAt: DateTimeOffset.UtcNow,
                Progress: new WizardTaskProgressDto(
                    "Scan complete.",
                    FilesProcessed: 1,
                    ErrorCount: 0,
                    BytesProcessed: 10,
                    CurrentPath: null,
                    TotalBytesExpected: 10,
                    TotalFilesExpected: 1),
                ScanResult: result,
                PlanResult: null,
                PreflightResult: null,
                ErrorMessage: null));
        };
        client.PlanResultFactory = request =>
        {
            calls.Add($"plan:{request.LeftManifestPath}->{request.RightManifestPath}");
            return new PlanResultDto(
                PlanPath: $@"C:\scratch\pair-{client.PlanCalls.Count}.plan.json",
                LeftRoot: request.LeftManifestPath,
                RightRoot: request.RightManifestPath,
                SyncMode: request.SyncMode,
                CompareMode: request.CompareMode,
                TotalActions: 0,
                CopyNew: 0,
                CopyOverwrite: 0,
                Verify: 0,
                Report: 0,
                TotalCopyBytes: 0,
                Actions: []);
        };
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                FastPair("photos", "Photos", @"D:\Photos", @"H:\Photos"),
                FastPair("docs", "Docs", @"D:\Docs", @"H:\Docs")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(summary);

        await vm.NextAsync();

        Assert.Equal(
            [
                "preflight:photos",
                @"scan:D:\Photos",
                @"scan:H:\Photos",
                @"plan:D:\Photos.manifest.jsonl->H:\Photos.manifest.jsonl",
                "preflight:docs",
                @"scan:D:\Docs",
                @"scan:H:\Docs",
                @"plan:D:\Docs.manifest.jsonl->H:\Docs.manifest.jsonl"
            ],
            calls);
    }

    [Fact]
    public async Task NextAsync_FromPairs_KeepsPreviousScanProgressVisibleUntilLaterPairHasUsefulProgress()
    {
        NewJobWizardViewModel? vm = null;
        var statusFrames = new List<string>();
        var progressFrames = new List<double>();
        var client = new FakeMasterControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto([])
        };
        client.ScanEstimateResultFactory = request => request.Folder.Contains("Large Files", StringComparison.Ordinal)
            ? new ScanEstimateDto(1, 0, 20L * 1024 * 1024 * 1024)
            : new ScanEstimateDto(1, 0, 2L * 1024 * 1024 * 1024);
        client.StartScanTaskFactory = request =>
        {
            Assert.NotNull(vm);
            if (request.Folder.Contains("2016 Fantastiske Billeder", StringComparison.Ordinal))
            {
                Assert.StartsWith("Read:", vm.CompareStep.StatusMessage);
                Assert.True(vm.CompareStep.ShowLiveProgressDetails);
                Assert.True(vm.CompareStep.LiveProgressValue > 0);
            }

            var totalBytes = request.Folder.Contains("Large Files", StringComparison.Ordinal)
                ? 20L * 1024 * 1024 * 1024
                : 2L * 1024 * 1024 * 1024;
            var bytesProcessed = request.Folder.Contains("Large Files", StringComparison.Ordinal)
                ? 9L * 1024 * 1024 * 1024
                : 1L * 1024 * 1024 * 1024;
            var result = new ScanResultDto(
                $"{request.Folder}.manifest.jsonl",
                FileCount: 1,
                ErrorCount: 0,
                TotalBytes: bytesProcessed);

            return Task.FromResult(new WizardTaskDto(
                TaskId: $"scan-{Guid.NewGuid():N}",
                Kind: "Scan",
                Status: "Succeeded",
                CreatedAt: DateTimeOffset.UtcNow,
                StartedAt: DateTimeOffset.UtcNow,
                CompletedAt: DateTimeOffset.UtcNow,
                Progress: new WizardTaskProgressDto(
                    "Scan complete.",
                    FilesProcessed: result.FileCount,
                    ErrorCount: result.ErrorCount,
                    BytesProcessed: result.TotalBytes,
                    CurrentPath: null,
                    TotalBytesExpected: totalBytes,
                    TotalFilesExpected: 1),
                ScanResult: result,
                PlanResult: null,
                PreflightResult: null,
                ErrorMessage: null));
        };
        client.PlanResultFactory = request => new PlanResultDto(
            PlanPath: $@"C:\scratch\{client.PlanCalls.Count}.plan.json",
            LeftRoot: request.LeftManifestPath,
            RightRoot: request.RightManifestPath,
            SyncMode: request.SyncMode,
            CompareMode: request.CompareMode,
            TotalActions: client.PlanCalls.Count == 1 ? 1 : 0,
            CopyNew: client.PlanCalls.Count == 1 ? 1 : 0,
            CopyOverwrite: 0,
            Verify: 0,
            Report: 0,
            TotalCopyBytes: 0,
            Actions: client.PlanCalls.Count == 1
                ? [new PlanActionDto("act-0001", "large.bin", "CopyNew", "OnlyInLeft", 0)]
                : []);
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                Pair("large", "Large Files", @"D:\Tmp\TestData - Source\Large Files", @"E:\tmp\My Test Destination\Large Files"),
                Pair("photos", "2016 Fantastiske Billeder", @"D:\Tmp\TestData - Source\2016 Fantastiske Billeder 2016", @"E:\tmp\My Test Destination\2016 Fantastiske Billeder 2016")
            ],
            Endpoints: []);

        vm = new NewJobWizardViewModel(client);
        vm.CompareStep.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(CompareStepViewModel.DisplayStatusText) or nameof(CompareStepViewModel.StatusMessage))
                statusFrames.Add(vm.CompareStep.DisplayStatusText);

            if (e.PropertyName == nameof(CompareStepViewModel.LiveProgressValue))
                progressFrames.Add(vm.CompareStep.LiveProgressValue);
        };
        await vm.ApplyProfileAsync(summary);

        await vm.NextAsync();

        Assert.Equal(WizardStep.Compare, vm.CurrentStep);
        Assert.True(vm.ShowBuildReviewPlanPanel);
        Assert.DoesNotContain(statusFrames, frame => frame == "Plan ready: 1 action.");
        Assert.DoesNotContain(statusFrames, frame => frame == "Plan ready: 0 actions.");
        Assert.NotEqual("Scanning files...", vm.CompareStep.DisplayStatusText);
        Assert.NotEqual("Preparing next folder pair...", vm.CompareStep.DisplayStatusText);
        for (var i = 1; i < progressFrames.Count; i++)
            Assert.True(
                progressFrames[i] + 0.01 >= progressFrames[i - 1],
                $"Progress moved backwards from {progressFrames[i - 1]:0.##} to {progressFrames[i]:0.##}. Frames: {string.Join(", ", progressFrames.Select(frame => frame.ToString("0.##")))}");
    }

    [Fact]
    public async Task NextAsync_FromPairs_KeepsEarlierWarningsVisibleWhilePreparingLaterPairs()
    {
        NewJobWizardViewModel? vm = null;
        var client = new FakeMasterControlClient();
        client.PreflightResultFactory = _ =>
        {
            if (client.PreflightCalls.Count == 2)
            {
                Assert.NotNull(vm);
                Assert.Contains(vm.PreflightStep.Issues, i => i.Message == "first warning");
                Assert.True(vm.ShowBuildReviewPlanPanel);
            }

            var message = client.PreflightCalls.Count == 1
                ? "first warning"
                : "second warning";
            return new PreflightResultDto(
                [new PreflightIssueDto("Warning", "PREFLIGHT_RIGHT_MISSING", message, null)]);
        };
        client.PlanResultFactory = request => new PlanResultDto(
            PlanPath: $@"C:\scratch\{client.PlanCalls.Count}.plan.json",
            LeftRoot: request.LeftManifestPath,
            RightRoot: request.RightManifestPath,
            SyncMode: request.SyncMode,
            CompareMode: request.CompareMode,
            TotalActions: 0,
            CopyNew: 0,
            CopyOverwrite: 0,
            Verify: 0,
            Report: 0,
            TotalCopyBytes: 0,
            Actions: []);
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1",
            "p1",
            "Backup",
            FolderPairs:
            [
                Pair("photos", "Photos", @"D:\Photos", @"H:\Photos"),
                Pair("docs", "Docs", @"D:\Docs", @"H:\Docs")
            ],
            Endpoints: []);

        vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(summary);

        await vm.NextAsync();

        Assert.Equal(2, vm.PreflightStep.WarningCount);
        Assert.Contains(vm.PreflightStep.Issues, i => i.Message == "first warning");
        Assert.Contains(vm.PreflightStep.Issues, i => i.Message == "second warning");
    }

    [Fact]
    public void Back_FromCompare_ClearsPlanPath_AndResetsCompareStep()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient())
        {
            CurrentStep = WizardStep.Compare,
            PlanPath = @"C:\scratch\out.plan.json"
        };
        vm.Back();
        Assert.Equal(WizardStep.Pairs, vm.CurrentStep);
        Assert.Null(vm.PlanPath);
        Assert.False(vm.CompareStep.HasResult);
    }

    [Fact]
    public void ShouldConfirmBackFromRunningPreparation_IsTrueOnlyWhileCompareIsRunning()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient())
        {
            CurrentStep = WizardStep.Compare
        };

        Assert.False(vm.ShouldConfirmBackFromRunningPreparation);

        vm.CompareStep.IsRunning = true;

        Assert.True(vm.ShouldConfirmBackFromRunningPreparation);

        vm.CurrentStep = WizardStep.PlanReview;

        Assert.False(vm.ShouldConfirmBackFromRunningPreparation);
    }

    [Fact]
    public async Task Submit_RequiresPlanAndEndpointJobsFolder()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient())
        {
            CurrentStep = WizardStep.Submit
        };
        Assert.False(vm.CanSubmit);

        vm.PlanPath = @"C:\plan.json";
        Assert.False(vm.CanSubmit);

        vm.EndpointJobsFolder = @"H:\AegisSyncJobs";
        Assert.False(vm.CanSubmit);

        vm.JobName = "Photos";
        Assert.True(vm.CanSubmit);

        await vm.SubmitAsync();
        Assert.NotNull(vm.LastSubmittedRunId);
    }

    [Fact]
    public async Task Submit_PostsSubmitDtoToClient()
    {
        var client = new FakeMasterControlClient();
        var vm = new NewJobWizardViewModel(client)
        {
            CurrentStep = WizardStep.Submit,
            JobName = "Photos",
            PlanPath = @"C:\plan.json",
            EndpointJobsFolder = @"H:\AegisSyncJobs"
        };
        await vm.SubmitAsync();
        var sent = Assert.Single(client.Submissions);
        Assert.Equal(@"C:\plan.json", sent.PlanPath);
        Assert.Equal(@"H:\AegisSyncJobs", sent.EndpointJobsFolder);
        Assert.False(sent.SafetyOverrideApproved);
        Assert.Equal("Photos", sent.JobName);
        Assert.Null(sent.JobDefinitionName);
    }

    [Fact]
    public async Task Submit_ReviewedPlan_SendsSafetyOverrideApproval()
    {
        var client = new FakeMasterControlClient();
        var vm = new NewJobWizardViewModel(client)
        {
            CurrentStep = WizardStep.PlanReview,
            JobName = "Photos",
            EndpointJobsFolder = @"H:\AegisSyncJobs"
        };
        vm.PlanReviewStep.Load(new PlanResultDto(
            PlanPath: @"C:\scratch\reviewed.plan.json",
            LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 10,
            Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "OnlyInLeft", 10)]));
        SubmittedRunEventArgs? submitted = null;
        vm.RunSubmitted += (_, run) => submitted = run;

        await vm.SubmitAsync();

        var sent = Assert.Single(client.Submissions);
        Assert.Equal(@"C:\scratch\reviewed.plan.json", sent.PlanPath);
        Assert.True(sent.SafetyOverrideApproved);
        Assert.Equal(WizardStep.Submit, vm.CurrentStep);
        Assert.NotNull(submitted);
        Assert.False(submitted.IsGroup);
        Assert.Equal(vm.LastSubmittedRunId, submitted.RunId);
    }

    [Fact]
    public async Task Submit_NormalizesManualSubmitPaths()
    {
        var client = new FakeMasterControlClient();
        var vm = new NewJobWizardViewModel(client)
        {
            CurrentStep = WizardStep.Submit,
            JobName = "\tPhotos  ",
            PlanPath = "\tC:\\plan.json  ",
            EndpointJobsFolder = "  H:\\AegisSyncJobs\t"
        };

        await vm.SubmitAsync();

        Assert.Equal("Photos", vm.JobName);
        Assert.Equal(@"C:\plan.json", vm.PlanPath);
        Assert.Equal(@"H:\AegisSyncJobs", vm.EndpointJobsFolder);
        var sent = Assert.Single(client.Submissions);
        Assert.Equal(@"C:\plan.json", sent.PlanPath);
        Assert.Equal(@"H:\AegisSyncJobs", sent.EndpointJobsFolder);
    }

    [Fact]
    public async Task RefreshProfiles_PopulatesAvailableProfiles()
    {
        var client = new FakeMasterControlClient();
        client.Profiles.Add(new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2));
        client.Profiles.Add(new ProfileSummaryDto("photos", @"C:\profiles\photos.profile.json", "p2", "Photos", 1));

        var vm = new NewJobWizardViewModel(client);
        await vm.RefreshProfilesAsync();

        Assert.Equal(2, vm.PairsStep.AvailableProfiles.Count);
        Assert.Equal(0, client.ClearCompletedWizardTaskCalls);
    }

    [Fact]
    public async Task RefreshProfiles_LoadsEndpointJobsFolderFromMasterHealth()
    {
        var client = new FakeMasterControlClient
        {
            Health = new MasterHealth(
                "ok",
                "master",
                "8.0.0",
                EndpointJobsFolder: @"D:\AegisSync\EndpointJobs")
        };

        var vm = new NewJobWizardViewModel(client);
        await vm.RefreshProfilesAsync();

        Assert.Equal(@"D:\AegisSync\EndpointJobs", vm.EndpointJobsFolder);
        Assert.True(vm.CanSubmit is false);
    }

    [Fact]
    public async Task RefreshProfiles_AppliesPlanSafetyConfigurationFromMasterHealth()
    {
        var client = new FakeMasterControlClient
        {
            Health = new MasterHealth(
                "ok",
                "master",
                "8.0.0",
                Configuration: new RuntimeConfigurationDto
                {
                    PlanSafety = new PlanSafetyGuardOptions
                    {
                        MinimumActionCountForNewExtensionWave = 100
                    },
                    UserInterface = new UserInterfaceOptions
                    {
                        PlayCompletionSounds = false
                    }
                })
        };

        var vm = new NewJobWizardViewModel(client);
        await vm.RefreshProfilesAsync();
        vm.PlanReviewStep.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 50, CopyNew: 50, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 5000,
            Actions: Enumerable.Range(1, 50)
                .Select(i => new PlanActionDto(
                    $"act-{i:0000}",
                    $"photos/photo-{i:0000}.jpg",
                    "CopyNew",
                    "OnlyInLeft",
                    100))
                .ToArray()));

        Assert.False(vm.PlanReviewStep.HasSafetyWarning);
        Assert.False(vm.PlayCompletionSounds);
        Assert.False(vm.RunDetails.PlayCompletionSounds);
    }

    [Fact]
    public async Task InitializeFreshDefinition_ClearsAllWizardTasksAndLocalDefinition()
    {
        var client = new FakeMasterControlClient();
        client.WizardTasks.Add(new WizardTaskDto(
            "old-completed", "Scan", "Succeeded",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            new WizardTaskProgressDto("Scan complete.", 1, 0, 1, null),
            new ScanResultDto("manifest.jsonl", 1, 0, 1),
            null, null, null));
        client.WizardTasks.Add(new WizardTaskDto(
            "still-running", "Scan", "Running",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null,
            new WizardTaskProgressDto("Scanning...", 0, 0, 0, null),
            null, null, null, null));

        var vm = new NewJobWizardViewModel(client);
        vm.JobName = "Photos";
        vm.PairsStep.LeftPath = @"C:\Source";
        vm.PairsStep.RightPath = @"H:\Dest";
        Assert.True(vm.IsDefinitionInProgress);

        await vm.InitializeFreshDefinitionAsync();

        Assert.Equal(1, client.ClearWizardTaskCalls);
        Assert.Empty(client.WizardTasks);
        Assert.Equal(WizardStep.Pairs, vm.CurrentStep);
        Assert.Null(vm.JobName);
        Assert.Null(vm.PairsStep.LeftPath);
        Assert.Null(vm.PairsStep.RightPath);
        Assert.False(vm.IsDefinitionInProgress);
        Assert.Equal("Run job", vm.NavigationLabel);
    }

    [Fact]
    public void DefinitionNavigationLabel_SwitchesBetweenNewAndCurrentDefinition()
    {
        var vm = new NewJobWizardViewModel(new FakeMasterControlClient());

        Assert.Equal("Run job", vm.NavigationLabel);
        vm.PairsStep.LeftPath = @"C:\Source";
        vm.JobName = "Photos";

        Assert.True(vm.IsDefinitionInProgress);
        Assert.Equal("Run", vm.NavigationLabel);

        vm.BeginFreshDefinition();

        Assert.False(vm.IsDefinitionInProgress);
        Assert.Equal("Run job", vm.NavigationLabel);
    }

    [Fact]
    public async Task ApplyProfile_LoadsFirstPairIntoPairsStep()
    {
        var client = new FakeMasterControlClient();
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "First", true,
                    @"D:\Photos", @"H:\Backup\Photos",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "ReportOnly", "LeaveUnresolved")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(new ProfileSummaryDto("backup", "p", "p1", "Backup", 1));

        Assert.Equal(@"D:\Photos", vm.PairsStep.LeftPath);
        Assert.Equal(@"H:\Backup\Photos", vm.PairsStep.RightPath);
        Assert.Equal(SyncMode.OneWayLeftToRight, vm.PairsStep.SyncMode);
        Assert.Equal(CompareMode.Checksum, vm.PairsStep.CompareMode);
        Assert.Equal("Backup", vm.JobName);
        Assert.True(vm.CanGoNext);
    }

    [Fact]
    public async Task StartRunFromProfile_PreparesRunWithoutSavingDuplicateDefinition()
    {
        var client = new FakeMasterControlClient();
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 1);
        client.Profiles.Add(summary);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "First", true,
                    @"D:\Photos", @"H:\Backup\Photos",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "ReportOnly", "LeaveUnresolved")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        await vm.StartRunFromProfileAsync(summary);

        Assert.Equal(WizardStep.Compare, vm.CurrentStep);
        Assert.Single(client.PreflightCalls);
        Assert.Equal(2, client.ScanCalls.Count);
        Assert.Single(client.PlanCalls);
        Assert.Equal(1, client.ClearCompletedWizardTaskCalls);
        Assert.Empty(client.SaveProfileCalls);
        Assert.Equal("Backup", vm.JobName);
        Assert.Equal("Run: Backup", vm.PageTitle);
        Assert.Equal("Step 2 - Plan review: Backup", vm.PlanReviewTitle);
        Assert.Contains("Preflight complete", vm.WizardStatusText);
        Assert.Contains("Plan ready", vm.WizardStatusText);
    }

    [Fact]
    public async Task NextAfterApplyProfile_PreparesRunWithoutSavingDuplicateDefinition()
    {
        var client = new FakeMasterControlClient();
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 1);
        client.Profiles.Add(summary);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "First", true,
                    @"D:\Photos", @"H:\Backup\Photos",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "ReportOnly", "LeaveUnresolved")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(summary);
        await vm.NextAsync();

        Assert.Equal(WizardStep.Compare, vm.CurrentStep);
        Assert.Single(client.PreflightCalls);
        Assert.Equal(2, client.ScanCalls.Count);
        Assert.Single(client.PlanCalls);
        Assert.Empty(client.SaveProfileCalls);
        Assert.Contains("Preflight complete", vm.WizardStatusText);
        Assert.Contains("Plan ready", vm.WizardStatusText);
    }

    [Fact]
    public async Task BackFromProfileRunPrepare_ReturnsToJobsInsteadOfPairsForm()
    {
        var client = new FakeMasterControlClient();
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 1);
        client.Profiles.Add(summary);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "First", true,
                    @"D:\Photos", @"H:\Backup\Photos",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "ReportOnly", "LeaveUnresolved")
            ],
            Endpoints: []);
        var returnedToJobs = false;
        var vm = new NewJobWizardViewModel(client);
        vm.ReturnToJobsRequested += (_, _) => returnedToJobs = true;
        await vm.StartRunFromProfileAsync(summary);

        vm.Back();

        Assert.True(returnedToJobs);
        Assert.Equal(WizardStep.Pairs, vm.CurrentStep);
        Assert.Null(vm.JobName);
        Assert.Null(vm.WizardStatusText);
    }

    [Fact]
    public async Task SelectingProfile_LoadsItsFirstPairIntoPairsStep()
    {
        var client = new FakeMasterControlClient();
        var summary = new ProfileSummaryDto("backup", "p", "p1", "Backup", 1);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "First", true,
                    @"D:\Photos", @"H:\Backup\Photos",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "ReportOnly", "LeaveUnresolved")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        vm.PairsStep.SelectedProfile = summary;
        await Task.Delay(50);

        Assert.Equal(@"D:\Photos", vm.PairsStep.LeftPath);
        Assert.Equal(@"H:\Backup\Photos", vm.PairsStep.RightPath);
        Assert.True(vm.CanGoNext);
    }

    [Fact]
    public async Task MultiPairProfile_ReviewsCombinedPlan_AndSubmitsAllPlans()
    {
        var client = new FakeMasterControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto([])
        };
        client.PlanResultFactory = req =>
        {
            var index = client.PlanCalls.Count;
            return new PlanResultDto(
                PlanPath: $@"C:\scratch\pair-{index}.plan.json",
                LeftRoot: "L", RightRoot: "R",
                SyncMode: req.SyncMode, CompareMode: req.CompareMode,
                TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
                TotalCopyBytes: 100,
                Actions:
                [
                    new PlanActionDto($"act-{index:0000}", "a.bin", "CopyNew", "OnlyInLeft", 100)
                ]);
        };
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                Pair("photos", "Photos", @"D:\Photos", @"H:\Photos"),
                Pair("docs", "Docs", @"D:\Docs", @"H:\Docs")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(summary);

        Assert.Equal(2, vm.PairsStep.JobPairs.Count);

        await vm.NextAsync(); // prepare both pairs, then wait before showing the combined review

        Assert.Equal(WizardStep.Compare, vm.CurrentStep);
        Assert.True(vm.CanGoNext);
        Assert.Equal("Review plan", vm.NextButtonText);
        Assert.Equal("2 folder pairs prepared", vm.CurrentPairLabel);

        await vm.NextAsync();

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.False(vm.ShowNextButton);
        Assert.True(vm.ShowRunButton);
        Assert.Equal(2, vm.PlanReviewStep.Actions.Count);
        Assert.Equal(2, client.PreflightCalls.Count);
        Assert.Equal(4, client.ScanCalls.Count);
        Assert.Equal(2, client.PlanCalls.Count);
        Assert.Equal("2 folder pairs prepared", vm.CurrentPairLabel);
        Assert.Contains("2 action", vm.PlanReviewStep.Summary);

        var firstAction = vm.PlanReviewStep.Actions.First(a => a.FolderPairId == "photos");
        firstAction.Approval = "Ignore";
        vm.EndpointJobsFolder = @"H:\AegisSyncJobs";
        SubmittedRunEventArgs? submitted = null;
        vm.RunSubmitted += (_, run) => submitted = run;

        await vm.SubmitAsync();

        Assert.Equal(2, client.PlanApprovalCalls.Count);
        Assert.Equal("Ignore", client.PlanApprovalCalls[0].Actions.Single().Approval);
        Assert.Empty(client.Submissions);
        var group = Assert.Single(client.GroupSubmissions);
        Assert.Equal(2, group.Plans.Count);
        Assert.Equal("photos", group.Plans[0].FolderPairId);
        Assert.Equal("Docs", group.Plans[1].DisplayName);
        Assert.All(group.Plans, plan => Assert.True(plan.SafetyOverrideApproved));
        Assert.All(group.Plans, plan => Assert.Equal("backup", plan.JobDefinitionName));
        Assert.All(group.Plans, plan => Assert.Equal("Backup", plan.JobName));
        Assert.StartsWith("group-", vm.LastSubmittedRunId);
        Assert.Contains("Run group started", vm.SubmitMessage);
        Assert.NotNull(submitted);
        Assert.True(submitted.IsGroup);
        Assert.Equal("backup", submitted.JobDefinitionName);
        Assert.Equal("Backup", submitted.DisplayName);
    }

    [Fact]
    public async Task MultiPairProfile_DestinationSpaceBlockDisablesRun()
    {
        var client = new FakeMasterControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto([]),
            DestinationSpaceCheckResultFactory = _ => new PreflightResultDto(
            [
                new PreflightIssueDto(
                    "Error",
                    "PREFLIGHT_INSUFFICIENT_FREE_SPACE",
                    "Destination-space safety could not be proved for this grouped run.",
                    @"G:\")
            ])
        };
        client.PlanResultFactory = req =>
        {
            var index = client.PlanCalls.Count;
            return new PlanResultDto(
                PlanPath: $@"C:\scratch\pair-{index}.plan.json",
                LeftRoot: "L",
                RightRoot: @"G:\Dest",
                SyncMode: req.SyncMode,
                CompareMode: req.CompareMode,
                TotalActions: 1,
                CopyNew: 1,
                CopyOverwrite: 0,
                Verify: 0,
                Report: 0,
                TotalCopyBytes: 100,
                Actions:
                [
                    new PlanActionDto($"act-{index:0000}", "a.bin", "CopyNew", "OnlyInLeft", 100)
                ]);
        };
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                Pair("photos", "Photos", @"D:\Photos", @"G:\Photos"),
                Pair("docs", "Docs", @"D:\Docs", @"G:\Docs")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client)
        {
            EndpointJobsFolder = @"H:\AegisSyncJobs"
        };
        await vm.ApplyProfileAsync(summary);
        await vm.NextAsync();
        await vm.NextAsync();

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.True(vm.PlanReviewStep.HasExecutionBlock);
        Assert.Contains("Cannot run yet", vm.PlanReviewStep.ExecutionBlockText);
        Assert.False(vm.CanSubmit);
        Assert.Single(client.DestinationSpaceCheckCalls);
        Assert.Equal(2, client.DestinationSpaceCheckCalls[0].Plans.Count);

        await vm.SubmitAsync();

        Assert.Empty(client.Submissions);
        Assert.Empty(client.GroupSubmissions);
        Assert.Contains("Cannot run yet", vm.SubmitMessage);
    }

    [Fact]
    public async Task LoadJobDefinition_PreparesPreviousRunWithoutShowingPairsForm()
    {
        var client = new FakeMasterControlClient();
        client.JobDefinitions["run-1"] = new JobRunDefinitionDto(
            "run-1",
            "Photos",
            "photos",
            [
                Pair("photos", "Photos", @"D:\Photos", @"H:\Photos")
            ]);

        var vm = new NewJobWizardViewModel(client);

        await vm.LoadJobDefinitionAsync("run-1");

        Assert.Equal(WizardStep.Compare, vm.CurrentStep);
        Assert.Equal("Photos", vm.JobName);
        Assert.Single(vm.PairsStep.JobPairs);
        Assert.Single(client.PreflightCalls);
        Assert.Equal(2, client.ScanCalls.Count);
        Assert.Single(client.PlanCalls);
        Assert.Contains("Preflight complete", vm.WizardStatusText);
        Assert.Contains("Plan ready", vm.WizardStatusText);
    }

    [Fact]
    public async Task LoadReviewedRun_LoadsRetainedPlanReviewWithoutEnablingSubmit()
    {
        var client = new FakeMasterControlClient();
        client.ReviewPlans["group-1"] = new JobReviewPlansDto(
            "group-1",
            "Backup",
            "backup",
            [
                new JobReviewPlanDto(
                    0,
                    "photos",
                    "Photos",
                    new PlanResultDto(
                        PlanPath: @"C:\Jobs\child-1\plan.json",
                        LeftRoot: @"D:\Photos",
                        RightRoot: @"H:\Photos",
                        SyncMode: "OneWayLeftToRight",
                        CompareMode: "Checksum",
                        TotalActions: 1,
                        CopyNew: 1,
                        CopyOverwrite: 0,
                        Verify: 0,
                        Report: 0,
                        TotalCopyBytes: 10,
                        Actions:
                        [
                            new PlanActionDto("act-0001", "photo.jpg", "CopyNew", "OnlyInLeft", 10)
                        ]))
            ]);

        var vm = new NewJobWizardViewModel(client);

        await vm.LoadReviewedRunAsync("group-1");

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.Equal("Backup", vm.JobName);
        Assert.Equal("Step 2 - Plan review: Backup", vm.PlanReviewTitle);
        Assert.True(vm.PlanReviewStep.HasPlan);
        Assert.Single(vm.PlanReviewStep.Actions);
        Assert.Equal("Photos", vm.CurrentPairLabel);
        Assert.False(vm.ShowRunButton);
        Assert.False(vm.CanSubmit);
        Assert.Contains("Retained review plan", vm.WizardStatusText);
        Assert.Contains("will not submit another run", vm.SubmitMessage);
    }

    [Fact]
    public async Task LoadReviewedRun_ForRunningGroup_AppliesLiveExecutionStatePerFolderPair()
    {
        var client = new FakeMasterControlClient();
        client.ReviewPlans["group-1"] = new JobReviewPlansDto(
            "group-1",
            "Backup",
            "backup",
            [
                new JobReviewPlanDto(
                    0,
                    "photos",
                    "Photos",
                    new PlanResultDto(
                        PlanPath: @"C:\Jobs\child-1\plan.json",
                        LeftRoot: @"D:\Photos",
                        RightRoot: @"H:\Photos",
                        SyncMode: "OneWayLeftToRight",
                        CompareMode: "Checksum",
                        TotalActions: 1,
                        CopyNew: 1,
                        CopyOverwrite: 0,
                        Verify: 0,
                        Report: 0,
                        TotalCopyBytes: 10,
                        Actions:
                        [
                            new PlanActionDto("act-0001", "photo.jpg", "CopyNew", "OnlyInLeft", 10)
                        ])),
                new JobReviewPlanDto(
                    1,
                    "docs",
                    "Docs",
                    new PlanResultDto(
                        PlanPath: @"C:\Jobs\child-2\plan.json",
                        LeftRoot: @"D:\Docs",
                        RightRoot: @"H:\Docs",
                        SyncMode: "OneWayLeftToRight",
                        CompareMode: "Checksum",
                        TotalActions: 1,
                        CopyNew: 1,
                        CopyOverwrite: 0,
                        Verify: 0,
                        Report: 0,
                        TotalCopyBytes: 10,
                        Actions:
                        [
                            new PlanActionDto("act-0001", "doc.txt", "CopyNew", "OnlyInLeft", 10)
                        ]))
            ]);
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            JobStatus.Running,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto("child-1", @"C:\Jobs\child-1\plan.json", @"H:\Jobs", "photos", "Photos", JobStatus.Running, @"C:\Jobs\child-1", DateTimeOffset.UtcNow),
                new JobGroupChildDto("child-2", @"C:\Jobs\child-2\plan.json", @"H:\Jobs", "docs", "Docs", JobStatus.Running, @"C:\Jobs\child-2", DateTimeOffset.UtcNow)
            ],
            DisplayName: "Backup",
            JobDefinitionName: "backup"));
        client.EventsByRun["child-1"] =
        [
            new ActionEventDto(0, "act-0001", DateTimeOffset.UtcNow, ActionState.Approved, ActionState.CopyingToStaging, "copying", "photo.jpg")
        ];
        client.EventsByRun["child-2"] =
        [
            new ActionEventDto(0, "act-0001", DateTimeOffset.UtcNow, ActionState.DestinationVerifying, ActionState.Finalized, "done", "doc.txt")
        ];

        var vm = new NewJobWizardViewModel(client);

        await vm.LoadReviewedRunAsync("group-1");

        var photoAction = vm.PlanReviewStep.Actions.Single(a => a.PlanIndex == 0);
        var docsAction = vm.PlanReviewStep.Actions.Single(a => a.PlanIndex == 1);
        Assert.Equal(ActionState.CopyingToStaging, photoAction.ExecutionState);
        Assert.Equal("Copying", photoAction.ExecutionStateText);
        Assert.Equal(ActionState.Finalized, docsAction.ExecutionState);
        Assert.Equal("Done", docsAction.ExecutionStateText);
        Assert.Contains(client.EventRequests, r => r.RunId == "child-1" && r.Since == 0);
        Assert.Contains(client.EventRequests, r => r.RunId == "child-2" && r.Since == 0);

        client.EventsByRun["child-1"].Add(
            new ActionEventDto(1, "act-0001", DateTimeOffset.UtcNow, ActionState.CopyingToStaging, ActionState.Finalized, "done", "photo.jpg"));

        await vm.RefreshReviewedRunExecutionAsync();

        Assert.Equal(ActionState.Finalized, photoAction.ExecutionState);
        Assert.Equal("Done", photoAction.ExecutionStateText);
        Assert.Contains(client.EventRequests, r => r.RunId == "child-1" && r.Since == 1);
    }

    [Fact]
    public async Task LoadRunDetails_LoadsExistingGroupRunIntoSubmitStep()
    {
        var now = DateTimeOffset.UtcNow;
        var client = new FakeMasterControlClient();
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            now,
            now,
            JobStatus.Completed,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto(
                    "child-1",
                    @"C:\Jobs\child-1\plan.json",
                    @"H:\Jobs",
                    "photos",
                    "Photos",
                    JobStatus.Completed,
                    @"C:\Jobs\child-1",
                    now)
            ],
            DisplayName: "Backup",
            JobDefinitionName: "backup"));
        client.JobStatuses["child-1"] = new JobStatusDto(
            "child-1",
            JobStatus.Completed,
            now,
            now,
            TotalActions: 1,
            Approved: 0,
            CopyingToStaging: 0,
            DestinationVerifying: 0,
            Finalized: 1,
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false);

        var vm = new NewJobWizardViewModel(client);

        await vm.LoadRunDetailsAsync("group-1");

        Assert.Equal(WizardStep.Submit, vm.CurrentStep);
        Assert.Equal("Backup", vm.JobName);
        Assert.Equal("Step 3 - Run: Backup", vm.RunProgressTitle);
        Assert.Equal("group-1", vm.LastSubmittedRunId);
        Assert.True(vm.RunDetails.IsGroup);
        Assert.Equal("group-1", vm.RunDetails.RunId);
        Assert.Equal(JobStatus.Completed, vm.RunDetails.Status?.Status);
        Assert.False(vm.ShowRunButton);
        Assert.False(vm.CanSubmit);
    }

    private static FolderPairDto Pair(string id, string display, string left, string right) =>
        new(
            id, display, true,
            left, right,
            null, null,
            "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
            "ReportOnly", "LeaveUnresolved");

    private static FolderPairDto FastPair(string id, string display, string left, string right) =>
        new(
            id, display, true,
            left, right,
            null, null,
            "OneWayLeftToRight", "Fast", "ModifiedAndNewFilesOnly",
            "ReportOnly", "LeaveUnresolved");

}
