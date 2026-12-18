namespace AegisSync.Presentation.Tests;

// Checks preflight, comparison and plan review state across wizard operations.
public sealed class WizardStepViewModelsTests
{
    [Fact]
    public void PlanActionReview_LongCopyProgress_ShowsStateProgressBarAfterFirstSecondSample()
    {
        const long gib = 1024L * 1024 * 1024;
        var started = DateTimeOffset.UtcNow;
        var action = new PlanActionReviewViewModel(new PlanActionDto(
            "act-0001",
            "large.bin",
            "CopyNew",
            "MissingRight",
            30 * gib));

        action.ApplyExecutionEvent(new ActionEventDto(
            0,
            "act-0001",
            started,
            ActionState.Approved,
            ActionState.CopyingToStaging,
            "copying",
            "large.bin",
            BytesProcessed: 0,
            TotalBytes: 30 * gib));
        action.ApplyExecutionEvent(new ActionEventDto(
            1,
            "act-0001",
            started.AddSeconds(1),
            ActionState.CopyingToStaging,
            ActionState.CopyingToStaging,
            "copying",
            "large.bin",
            BytesProcessed: 1 * gib,
            TotalBytes: 30 * gib));

        Assert.Equal("Copying", action.StateLabel);
        Assert.True(action.ShowStateProgressBar);
        Assert.InRange(action.StateProgressPercent, 3.0, 4.0);
    }

    [Fact]
    public void PlanActionReview_ShortCopyProgress_KeepsPlainStateText()
    {
        const long mib = 1024L * 1024;
        var started = DateTimeOffset.UtcNow;
        var action = new PlanActionReviewViewModel(new PlanActionDto(
            "act-0001",
            "small.jpg",
            "CopyNew",
            "MissingRight",
            10 * mib));

        action.ApplyExecutionEvent(new ActionEventDto(
            0,
            "act-0001",
            started,
            ActionState.Approved,
            ActionState.CopyingToStaging,
            "copying",
            "small.jpg",
            BytesProcessed: 0,
            TotalBytes: 10 * mib));
        action.ApplyExecutionEvent(new ActionEventDto(
            1,
            "act-0001",
            started.AddSeconds(1),
            ActionState.CopyingToStaging,
            ActionState.CopyingToStaging,
            "copying",
            "small.jpg",
            BytesProcessed: 6 * mib,
            TotalBytes: 10 * mib));

        Assert.Equal("Copying", action.StateLabel);
        Assert.False(action.ShowStateProgressBar);
        Assert.Equal(60.0, action.StateProgressPercent);
    }

    [Fact]
    public void PlanReviewStep_ApplyExecutionEvent_FallsBackToRelativePathWhenActionIdIsMissing()
    {
        var vm = new PlanReviewStepViewModel();
        vm.Load(new PlanResultDto(
            PlanPath: "p",
            LeftRoot: "L",
            RightRoot: "R",
            SyncMode: "OneWayLeftToRight",
            CompareMode: "Checksum",
            TotalActions: 1,
            CopyNew: 1,
            CopyOverwrite: 0,
            Skipped: 0,
            TotalCopyBytes: 100,
            Actions: [new PlanActionDto("act-0001", "photos/a.jpg", "CopyNew", "MissingRight", 100)]));

        var started = DateTimeOffset.UtcNow;
        Assert.True(vm.ApplyExecutionEvent(
            0,
            new ActionEventDto(
                0,
                "act-0001",
                started,
                ActionState.Approved,
                ActionState.CopyingToStaging,
                "copying",
                "photos/a.jpg")));

        Assert.True(vm.ApplyExecutionEvent(
            0,
            new ActionEventDto(
                1,
                "",
                started.AddSeconds(1),
                ActionState.CopyingToStaging,
                ActionState.Finalized,
                "done",
                "photos/a.jpg")));

        var action = Assert.Single(vm.Actions);
        Assert.Equal(ActionState.Finalized, action.ExecutionState);
        Assert.Equal("Done", action.ExecutionStateText);
        var row = Assert.Single(vm.ReviewRows.OfType<FileSyncRowViewModel>());
        Assert.Equal("Done", row.StateLabel);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_ShowsEtaWhenDiscoveredBytesRemain()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning right side...",
                FilesProcessed: 5,
                ErrorCount: 0,
                BytesProcessed: 50 * 1024 * 1024,
                CurrentPath: "movies.rpa",
                CurrentItemBytesProcessed: 10 * 1024 * 1024,
                CurrentItemTotalBytes: 100 * 1024 * 1024,
                TotalBytesExpected: 200 * 1024 * 1024,
                TotalFilesExpected: 414),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeRecordProgressSample(
            vm,
            task.Progress with { BytesProcessed = 10 * 1024 * 1024 },
            startedAt,
            startedAt);
        InvokeUpdateFromTask(vm, task, "Scanning right side...");

        Assert.Contains("Preparation speed:", vm.ActivitySummaryText);
        Assert.DoesNotContain("ETA for discovered preparation work", vm.ActivitySummaryText);
        Assert.StartsWith("Scanning metadata:", vm.StatusMessage);
        Assert.Contains($"{Environment.NewLine}Errors: 0", vm.StatusMessage);
        Assert.Contains($"{Environment.NewLine}ETA: ~", vm.StatusMessage);
        Assert.DoesNotContain("files finished", vm.StatusMessage);
        Assert.Null(vm.CurrentItemText);
        Assert.Null(vm.CurrentItemProgressText);
        Assert.DoesNotContain("The discovered total comes from", vm.ActivitySummaryText);
        Assert.DoesNotContain("ETA for discovered preparation work: estimating", vm.ActivitySummaryText);
        Assert.DoesNotContain("Read/hash work completed", vm.ActivitySummaryText);
        Assert.DoesNotContain("Read/hash progress", vm.ActivitySummaryText);
        Assert.DoesNotContain("No scan errors so far", vm.ActivitySummaryText);
        Assert.False(vm.IsLiveProgressIndeterminate);
        Assert.True(vm.LiveProgressValue > 0);
        Assert.False(vm.ShowPreparationWorkloadGrowthHint);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 256)]
    [InlineData(1, 256)]
    public void PreparationWaitUpdatesIndependentlyOfCounters(int processed, long expectedBytes)
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        vm.BeginRunPreparationStartup("Scanning");
        var now = DateTimeOffset.UtcNow;
        var snapshot = new RunPreparationSnapshotDto("first", "Running", 1, 0, processed, 0, []);
        var task = new WizardTaskDto("hash", "RunPreparation", "Running", now, now, null,
            new WizardTaskProgressDto("Hashing content...", processed, 0, 0, null,
                TotalBytesExpected: expectedBytes, TotalFilesExpected: 2), null, null, null,
            PreparationSnapshot: snapshot,
            RunPreparationProgress: new RunPreparationProgressDto(2, expectedBytes, 2, expectedBytes, processed, 0, expectedBytes));
        var changes = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.DisplayStatusText)) changes++; };
        void Show(string? wait)
        {
            changes = 0;
            InvokeUpdateFromTask(vm, task with { PreparationSnapshot = snapshot with { FileWait = wait } }, "Preparing run...");
            Assert.True(changes > 0);
        }

        Show("Waiting for first.dat");
        Assert.Contains("first.dat", vm.DisplayStatusText);
        Assert.True(vm.ShowLiveProgressDetails);
        Show("Waiting for first.dat and last.dat");
        Assert.Contains("last.dat", vm.DisplayStatusText);
        Show("Waiting for last.dat");
        Assert.DoesNotContain("first.dat", vm.DisplayStatusText);
        Show(null);
        Assert.DoesNotContain("last.dat", vm.DisplayStatusText);
        Show("Waiting for last.dat");
        InvokeUpdateFromTask(vm, task with
        {
            Status = "Failed", ErrorMessage = "The file lock expired.",
            PreparationSnapshot = snapshot with { FileWait = "Waiting for last.dat" }
        }, "Preparation stopped.");
        Assert.DoesNotContain("Waiting for last.dat", vm.DisplayStatusText);
        Show("Waiting for last.dat");
        vm.Reset();
        Assert.DoesNotContain("last.dat", vm.DisplayStatusText);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_UsesMetadataAndHashLabelsInsteadOfRead()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(30);
        const long gib = 1024L * 1024 * 1024;
        var task = new WizardTaskDto(
            TaskId: "prep-split",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Preparing run...",
                FilesProcessed: 4,
                ErrorCount: 0,
                BytesProcessed: 28 * gib,
                CurrentPath: null,
                TotalBytesExpected: 38 * gib,
                TotalFilesExpected: 5),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            PreparationSnapshot: new RunPreparationSnapshotDto(
                RunId: "run-split",
                Status: "Running",
                TotalPairs: 2,
                PlansPrepared: 0,
                FilesHashed: 1,
                BytesHashed: 4 * gib,
                Endpoints:
                [
                    new RunPreparationEndpointSnapshotDto(
                        EndpointId: "firebird",
                        Side: "Left",
                        Status: "Running",
                        RootCount: 2,
                        ManifestCount: 1,
                        FilesDiscovered: 4,
                        FilesHashed: 1,
                        BytesHashed: 4 * gib,
                        BytesDiscovered: 24 * gib,
                        MetadataFilesScanned: 4,
                        MetadataBytesScanned: 24 * gib,
                        MetadataFilesExpected: 4,
                        MetadataBytesExpected: 24 * gib,
                        ContentFilesHashed: 1,
                        ContentBytesHashed: 4 * gib,
                        ContentBytesExpected: 14 * gib),
                    new RunPreparationEndpointSnapshotDto(
                        EndpointId: "aegis",
                        Side: "Right",
                        Status: "Running",
                        RootCount: 2,
                        ManifestCount: 0,
                        FilesDiscovered: 1,
                        FilesHashed: 0,
                        BytesHashed: 0,
                        BytesDiscovered: 10 * gib,
                        MetadataFilesScanned: 1,
                        MetadataBytesScanned: 10 * gib,
                        MetadataFilesExpected: 1,
                        MetadataBytesExpected: 10 * gib)
                ]),
            RunPreparationProgress: new RunPreparationProgressDto(
                MetadataFilesScanned: 5,
                MetadataBytesScanned: 34 * gib,
                MetadataFilesExpected: 5,
                MetadataBytesExpected: 34 * gib,
                ContentFilesHashed: 1,
                ContentBytesHashed: 4 * gib,
                ContentBytesExpected: 14 * gib));

        InvokeRecordProgressSample(
            vm,
            task.Progress with { BytesProcessed = 24 * gib },
            startedAt,
            startedAt);
        InvokeUpdateFromTask(vm, task, "Preparing run...");

        Assert.Contains("Scanned metadata: 34 GB of 34 GB represented", vm.StatusMessage);
        Assert.Contains("Hashing content: 4 GB of 14 GB", vm.StatusMessage);
        Assert.Contains("- firebird (Left): 4 files, 24 GB represented; hashing content 4 GB of 14 GB", vm.StatusMessage);
        Assert.Contains("- aegis (Right): 1 file, 10 GB represented; metadata scanned", vm.StatusMessage);
        Assert.DoesNotContain("Read:", vm.StatusMessage);
        Assert.DoesNotContain("read ", vm.StatusMessage);
    }

    [Fact]
    public void CompareStep_RunPreparationProgress_EtaUsesSlowestActiveEndpointLane()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(30);
        var sampleAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        const long gib = 1024L * 1024 * 1024;
        var currentSnapshot = new RunPreparationSnapshotDto(
            RunId: "run-lanes",
            Status: "Running",
            TotalPairs: 2,
            PlansPrepared: 0,
            FilesHashed: 2,
            BytesHashed: 110 * gib,
            Endpoints:
            [
                new RunPreparationEndpointSnapshotDto(
                    EndpointId: "firebird",
                    Side: "Left",
                    Status: "Running",
                    RootCount: 1,
                    ManifestCount: 1,
                    FilesDiscovered: 1,
                    FilesHashed: 1,
                    BytesHashed: 90 * gib,
                    MetadataFilesScanned: 1,
                    MetadataBytesScanned: 1 * gib,
                    MetadataFilesExpected: 1,
                    MetadataBytesExpected: 1 * gib,
                    ContentFilesHashed: 1,
                    ContentBytesHashed: 90 * gib,
                    ContentBytesExpected: 100 * gib),
                new RunPreparationEndpointSnapshotDto(
                    EndpointId: "aegis",
                    Side: "Right",
                    Status: "Running",
                    RootCount: 1,
                    ManifestCount: 1,
                    FilesDiscovered: 1,
                    FilesHashed: 1,
                    BytesHashed: 20 * gib,
                    MetadataFilesScanned: 1,
                    MetadataBytesScanned: 1 * gib,
                    MetadataFilesExpected: 1,
                    MetadataBytesExpected: 1 * gib,
                    ContentFilesHashed: 1,
                    ContentBytesHashed: 20 * gib,
                    ContentBytesExpected: 120 * gib)
            ],
            MetadataFilesScanned: 2,
            MetadataBytesScanned: 2 * gib,
            MetadataFilesExpected: 2,
            MetadataBytesExpected: 2 * gib,
            ContentFilesHashed: 2,
            ContentBytesHashed: 110 * gib,
            ContentBytesExpected: 220 * gib);
        var previousSnapshot = currentSnapshot with
        {
            BytesHashed = 90 * gib,
            ContentBytesHashed = 90 * gib,
            Endpoints =
            [
                currentSnapshot.Endpoints[0] with
                {
                    BytesHashed = 80 * gib,
                    ContentBytesHashed = 80 * gib
                },
                currentSnapshot.Endpoints[1] with
                {
                    BytesHashed = 10 * gib,
                    ContentBytesHashed = 10 * gib
                }
            ]
        };
        var task = new WizardTaskDto(
            TaskId: "prep-lanes",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Preparing run...",
                FilesProcessed: 4,
                ErrorCount: 0,
                BytesProcessed: 112 * gib,
                CurrentPath: null,
                TotalBytesExpected: 222 * gib,
                TotalFilesExpected: 4),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            PreparationSnapshot: currentSnapshot,
            RunPreparationProgress: new RunPreparationProgressDto(
                MetadataFilesScanned: 2,
                MetadataBytesScanned: 2 * gib,
                MetadataFilesExpected: 2,
                MetadataBytesExpected: 2 * gib,
                ContentFilesHashed: 2,
                ContentBytesHashed: 110 * gib,
                ContentBytesExpected: 220 * gib));

        InvokeRecordProgressSample(
            vm,
            task.Progress with { BytesProcessed = 92 * gib },
            startedAt,
            sampleAt);
        InvokeRecordPreparationLaneSamples(vm, previousSnapshot, sampleAt);
        InvokeUpdateFromTask(vm, task, "Preparing run...");

        Assert.Contains("ETA: ~2 min", vm.StatusMessage);
        Assert.DoesNotContain("ETA: ~55 sec", vm.StatusMessage);
    }

    [Fact]
    public void CompareStep_RunPreparationProgress_ToleratesSnapshotWithMissingEndpoints()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var task = new WizardTaskDto(
            TaskId: "prep-null-endpoints",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Preparing run...",
                FilesProcessed: 1,
                ErrorCount: 0,
                BytesProcessed: 10 * 1024 * 1024,
                CurrentPath: null,
                TotalBytesExpected: 20 * 1024 * 1024,
                TotalFilesExpected: 1),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            PreparationSnapshot: new RunPreparationSnapshotDto(
                RunId: "run-null-endpoints",
                Status: "Running",
                TotalPairs: 1,
                PlansPrepared: 0,
                FilesHashed: 0,
                BytesHashed: 0,
                Endpoints: null!));

        InvokeUpdateFromTask(vm, task, "Preparing run...");

        Assert.StartsWith("Scanning metadata:", vm.StatusMessage);
        Assert.DoesNotContain("Object reference", vm.StatusMessage);
    }

    [Fact]
    public void CompareStep_RunPreparationProgress_ShowsQueuedEndpointInsteadOfEstimatingEta()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(12);
        var task = new WizardTaskDto(
            TaskId: "prep-1",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Preparing run...",
                FilesProcessed: 207,
                ErrorCount: 0,
                BytesProcessed: 14L * 1024 * 1024 * 1024,
                CurrentPath: null),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            PreparationSnapshot: new RunPreparationSnapshotDto(
                RunId: "run-1",
                Status: "Running",
                TotalPairs: 2,
                PlansPrepared: 0,
                FilesHashed: 207,
                BytesHashed: 14L * 1024 * 1024 * 1024,
                Endpoints:
                [
                    new RunPreparationEndpointSnapshotDto(
                        EndpointId: "firebird",
                        Side: "Left",
                        Status: "Succeeded",
                        RootCount: 2,
                        ManifestCount: 2,
                        FilesDiscovered: 207,
                        FilesHashed: 207,
                        BytesHashed: 14L * 1024 * 1024 * 1024),
                    new RunPreparationEndpointSnapshotDto(
                        EndpointId: "aegis",
                        Side: "Right",
                        Status: "Queued",
                        RootCount: 2,
                        ManifestCount: 0,
                        FilesDiscovered: 0,
                        FilesHashed: 0,
                        BytesHashed: 0)
                ]));

        InvokeUpdateFromTask(vm, task, "Preparing run...");

        Assert.Contains("Endpoints:", vm.StatusMessage);
        Assert.Contains("- firebird (Left): 207 files, 14 GB represented; metadata scanned", vm.StatusMessage);
        Assert.Contains("- aegis (Right): waiting", vm.StatusMessage);
        Assert.DoesNotContain("ETA: estimating", vm.StatusMessage);
    }

    [Fact]
    public void CompareStep_RunPreparationProgress_RunningEndpointWithoutExpectedTotalsDoesNotClaimScannedOrComplete()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(22);
        const long mib = 1024L * 1024L;
        var task = new WizardTaskDto(
            TaskId: "prep-running-partial",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Preparing run...",
                FilesProcessed: 35,
                ErrorCount: 0,
                BytesProcessed: 207 * mib,
                CurrentPath: null,
                TotalBytesExpected: 207 * mib),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            PreparationSnapshot: new RunPreparationSnapshotDto(
                RunId: "run-partial",
                Status: "Running",
                TotalPairs: 2,
                PlansPrepared: 0,
                FilesHashed: 0,
                BytesHashed: 0,
                Endpoints:
                [
                    new RunPreparationEndpointSnapshotDto(
                        EndpointId: "firebird",
                        Side: "Left",
                        Status: "Running",
                        RootCount: 2,
                        ManifestCount: 0,
                        FilesDiscovered: 35,
                        FilesHashed: 0,
                        BytesHashed: 0,
                        BytesDiscovered: 207 * mib,
                        MetadataFilesScanned: 35,
                        MetadataBytesScanned: 207 * mib),
                    new RunPreparationEndpointSnapshotDto(
                        EndpointId: "aegis",
                        Side: "Right",
                        Status: "Queued",
                        RootCount: 2,
                        ManifestCount: 0,
                        FilesDiscovered: 0,
                        FilesHashed: 0,
                        BytesHashed: 0)
                ],
                MetadataFilesScanned: 35,
                MetadataBytesScanned: 207 * mib,
                MetadataBytesExpected: 207 * mib));

        InvokeUpdateFromTask(vm, task, "Preparing run...");

        Assert.Contains("- firebird (Left): 35 files scanned so far, 207 MB represented; scanning metadata", vm.StatusMessage);
        Assert.DoesNotContain("metadata scanned", vm.StatusMessage);
        Assert.DoesNotContain("Endpoint preparation complete", vm.ActivitySummaryText);
    }

    [Fact]
    public void CompareStep_RunPreparationProgress_ShowsRunningEndpointsInsteadOfEstimatingEta()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(30);
        var task = new WizardTaskDto(
            TaskId: "prep-2",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Preparing run...",
                FilesProcessed: 2,
                ErrorCount: 0,
                BytesProcessed: 24L * 1024 * 1024 * 1024,
                CurrentPath: null,
                TotalBytesExpected: 28L * 1024 * 1024 * 1024,
                TotalFilesExpected: 4),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            PreparationSnapshot: new RunPreparationSnapshotDto(
                RunId: "run-2",
                Status: "Running",
                TotalPairs: 2,
                PlansPrepared: 0,
                FilesHashed: 2,
                BytesHashed: 24L * 1024 * 1024 * 1024,
                Endpoints:
                [
                    new RunPreparationEndpointSnapshotDto(
                        EndpointId: "firebird",
                        Side: "Left",
                        Status: "Running",
                        RootCount: 2,
                        ManifestCount: 0,
                        FilesDiscovered: 2,
                        FilesHashed: 1,
                        BytesHashed: 12L * 1024 * 1024 * 1024,
                        BytesDiscovered: 13L * 1024 * 1024 * 1024),
                    new RunPreparationEndpointSnapshotDto(
                        EndpointId: "aegis",
                        Side: "Right",
                        Status: "Running",
                        RootCount: 2,
                        ManifestCount: 0,
                        FilesDiscovered: 2,
                        FilesHashed: 1,
                        BytesHashed: 12L * 1024 * 1024 * 1024,
                        BytesDiscovered: 15L * 1024 * 1024 * 1024)
                ]));

        InvokeRecordProgressSample(
            vm,
            task.Progress with { BytesProcessed = 20L * 1024 * 1024 * 1024 },
            startedAt,
            startedAt);
        InvokeUpdateFromTask(vm, task, "Preparing run...");

        Assert.Contains("Scanning metadata: 24 GB of 28 GB represented", vm.StatusMessage);
        Assert.Contains("Found: 4 files, 28 GB total", vm.StatusMessage);
        Assert.Contains("Endpoints:", vm.StatusMessage);
        Assert.Contains("- firebird (Left): 2 files scanned so far, 13 GB represented; scanning metadata", vm.StatusMessage);
        Assert.Contains("- aegis (Right): 2 files scanned so far, 15 GB represented; scanning metadata", vm.StatusMessage);
        Assert.Contains("ETA: ~", vm.StatusMessage);
        Assert.DoesNotContain("ETA: estimating", vm.StatusMessage);
    }

    [Fact]
    public void CompareStep_RunPreparationProgress_WithoutCountersShowsEndpointDiscoveryStatus()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(3);
        var task = new WizardTaskDto(
            TaskId: "prep-early",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Preparing run...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 0,
                CurrentPath: null),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            PreparationSnapshot: new RunPreparationSnapshotDto(
                RunId: "run-early",
                Status: "Running",
                TotalPairs: 2,
                PlansPrepared: 0,
                FilesHashed: 0,
                BytesHashed: 0,
                Endpoints:
                [
                    new RunPreparationEndpointSnapshotDto(
                        EndpointId: "firebird",
                        Side: "Left",
                        Status: "Running",
                        RootCount: 2,
                        ManifestCount: 0,
                        FilesDiscovered: 0,
                        FilesHashed: 0,
                        BytesHashed: 0),
                    new RunPreparationEndpointSnapshotDto(
                        EndpointId: "aegis",
                        Side: "Right",
                        Status: "Running",
                        RootCount: 2,
                        ManifestCount: 0,
                        FilesDiscovered: 0,
                        FilesHashed: 0,
                        BytesHashed: 0)
                ]));

        InvokeUpdateFromTask(vm, task, "Preparing run...");

        Assert.Contains("Discovering endpoint file totals...", vm.StatusMessage);
        Assert.Contains("Endpoints:", vm.StatusMessage);
        Assert.Contains("- firebird (Left): discovering metadata totals; scanning metadata", vm.StatusMessage);
        Assert.Contains("- aegis (Right): discovering metadata totals; scanning metadata", vm.StatusMessage);
        Assert.DoesNotContain("Preparing run...", vm.StatusMessage);
    }

    [Fact]
    public void CompareStep_BeginRunPreparationStartup_ShowsStableEndpointPreparationStatus()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());

        vm.BeginRunPreparationStartup("Loading job definition...");

        Assert.Equal("Starting endpoint preparation...", vm.DisplayStatusText);
        Assert.Equal("Waiting for first endpoint progress...", vm.ActivitySummaryText);
        Assert.True(vm.IsLiveProgressIndeterminate);
        Assert.True(vm.ShowPreparationWorkloadGrowthHint);
    }

    [Fact]
    public void CompareStep_QueuedRunPreparationTask_DoesNotReplaceStableStartupStatus()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        vm.BeginRunPreparationStartup("Loading job definition...");
        var startedAt = DateTimeOffset.UtcNow;
        var task = new WizardTaskDto(
            TaskId: "prep-queued",
            Kind: "RunPreparation",
            Status: "Queued",
            CreatedAt: startedAt,
            StartedAt: null,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Queued preparation.",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 0,
                CurrentPath: null),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            PreparationSnapshot: null);

        InvokeUpdateFromTask(vm, task, "Preparing run...");

        Assert.Equal("Starting endpoint preparation...", vm.DisplayStatusText);
        Assert.Equal("Waiting for first endpoint progress...", vm.ActivitySummaryText);
        Assert.DoesNotContain("Queued preparation.", vm.StatusMessage);
    }

    [Fact]
    public void CompareStep_EarlyPartialPreparationProgress_DoesNotReplaceStableStartupStatus()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        vm.BeginRunPreparationStartup("Loading job definition...");
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(1);
        var task = new WizardTaskDto(
            TaskId: "prep-partial",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Preparing run...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 32 * 1024 * 1024,
                CurrentPath: null,
                CurrentItemBytesProcessed: 32 * 1024 * 1024,
                CurrentItemTotalBytes: null,
                TotalBytesExpected: 28L * 1024 * 1024 * 1024,
                TotalFilesExpected: 414),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            PreparationSnapshot: null);

        InvokeUpdateFromTask(vm, task, "Preparing run...");

        Assert.Equal("Starting endpoint preparation...", vm.DisplayStatusText);
        Assert.Equal("Waiting for first endpoint progress...", vm.ActivitySummaryText);
        Assert.DoesNotContain("Preparing run...", vm.StatusMessage);
    }

    [Fact]
    public void CompareStep_EarlyPartialPreparationProgress_DoesNotCollapseStartupDetails()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        vm.BeginRunPreparationStartup("Loading job definition...");
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(1);
        var task = new WizardTaskDto(
            TaskId: "prep-partial",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Preparing run...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 32 * 1024 * 1024,
                CurrentPath: null,
                CurrentItemBytesProcessed: 32 * 1024 * 1024,
                CurrentItemTotalBytes: null,
                TotalBytesExpected: 28L * 1024 * 1024 * 1024,
                TotalFilesExpected: 414),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            PreparationSnapshot: null);

        InvokeUpdateFromTask(vm, task, "Preparing run...");
        SetPrivateField(vm, "_lastProgressRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(1));
        SetPrivateField(vm, "_lastTextRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(3));
        InvokeUpdateFromTask(
            vm,
            task with
            {
                Progress = task.Progress with
                {
                    BytesProcessed = 64 * 1024 * 1024,
                    CurrentItemBytesProcessed = 64 * 1024 * 1024
                }
            },
            "Preparing run...");

        Assert.Equal("Starting endpoint preparation...", vm.DisplayStatusText);
        Assert.Equal("Waiting for first endpoint progress...", vm.ActivitySummaryText);
        Assert.True(vm.ShowLiveProgressDetails);
        Assert.True(vm.IsLiveProgressIndeterminate);
        Assert.Equal(0, vm.LiveProgressValue);
    }

    [Fact]
    public void CompareStep_RunPreparationProgress_WithCountersButNoSpeedKeepsSpeedLineReserved()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        var startedAt = DateTimeOffset.UtcNow;
        var task = new WizardTaskDto(
            TaskId: "prep-counts",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Preparing run...",
                FilesProcessed: 1,
                ErrorCount: 0,
                BytesProcessed: 211 * 1024 * 1024,
                CurrentPath: null,
                TotalBytesExpected: 28L * 1024 * 1024 * 1024,
                TotalFilesExpected: 414),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            PreparationSnapshot: new RunPreparationSnapshotDto(
                RunId: "run-early",
                Status: "Running",
                TotalPairs: 2,
                PlansPrepared: 0,
                FilesHashed: 1,
                BytesHashed: 211 * 1024 * 1024,
                Endpoints:
                [
                    new RunPreparationEndpointSnapshotDto(
                        EndpointId: "firebird",
                        Side: "Left",
                        Status: "Running",
                        RootCount: 2,
                        ManifestCount: 0,
                        FilesDiscovered: 207,
                        FilesHashed: 1,
                        BytesHashed: 211 * 1024 * 1024),
                    new RunPreparationEndpointSnapshotDto(
                        EndpointId: "aegis",
                        Side: "Right",
                        Status: "Running",
                        RootCount: 2,
                        ManifestCount: 0,
                        FilesDiscovered: 207,
                        FilesHashed: 0,
                        BytesHashed: 0)
                ]));

        InvokeUpdateFromTask(vm, task, "Preparing run...");

        Assert.Contains("Scanning metadata:", vm.StatusMessage);
        Assert.Equal("Preparation speed: measuring recent average...", vm.ActivitySummaryText);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_SpeedStartsAfterFiveSecondsAndRecalculatesEveryFiveSeconds()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        var startedAt = DateTimeOffset.Parse("2026-06-03T12:00:00Z");
        const long mib = 1024L * 1024;
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 100 * 1024 * 1024,
                CurrentPath: "large.bin",
                CurrentItemBytesProcessed: 100 * mib,
                CurrentItemTotalBytes: 500 * mib,
                TotalBytesExpected: 1_000 * mib,
                TotalFilesExpected: 2),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        var firstSpeed = InvokeRecordProgressSample(vm, task.Progress, startedAt, startedAt);
        var earlySpeed = InvokeRecordProgressSample(
            vm,
            task.Progress with { BytesProcessed = 400 * mib },
            startedAt,
            startedAt + TimeSpan.FromSeconds(4));
        var firstAverage = InvokeRecordProgressSample(
            vm,
            task.Progress with { BytesProcessed = 600 * mib },
            startedAt,
            startedAt + TimeSpan.FromSeconds(5));
        var heldAverage = InvokeRecordProgressSample(
            vm,
            task.Progress with { BytesProcessed = 1_100 * mib },
            startedAt,
            startedAt + TimeSpan.FromSeconds(7));
        var expandedWindowAverage = InvokeRecordProgressSample(
            vm,
            task.Progress with { BytesProcessed = 2_100 * mib },
            startedAt,
            startedAt + TimeSpan.FromSeconds(10));

        Assert.Null(firstSpeed);
        Assert.Null(earlySpeed);
        Assert.Equal(100 * mib, firstAverage!.Value, precision: 0);
        Assert.Equal(firstAverage.Value, heldAverage!.Value, precision: 0);
        Assert.Equal(200 * mib, expandedWindowAverage!.Value, precision: 0);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_SpeedStartsAfterFiveObservedSecondsWhenFirstSampleIsLate()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        var startedAt = DateTimeOffset.Parse("2026-06-03T12:00:00Z");
        const long mib = 1024L * 1024;
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 10_000 * mib,
                CurrentPath: null,
                TotalBytesExpected: 28_000 * mib,
                TotalFilesExpected: 414),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        var firstSpeed = InvokeRecordProgressSample(
            vm,
            task.Progress,
            startedAt,
            startedAt + TimeSpan.FromSeconds(20));
        var observedFiveSecondAverage = InvokeRecordProgressSample(
            vm,
            task.Progress with { BytesProcessed = 15_000 * mib },
            startedAt,
            startedAt + TimeSpan.FromSeconds(25));

        Assert.Null(firstSpeed);
        Assert.Equal(1_000 * mib, observedFiveSecondAverage!.Value, precision: 0);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_ShowsPlanningStateWhenBytesAreCompleteButTaskIsStillRunning()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(20);
        const long gib = 1024L * 1024 * 1024;
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Preparing run...",
                FilesProcessed: 4,
                ErrorCount: 0,
                BytesProcessed: 24 * gib,
                CurrentPath: null,
                TotalBytesExpected: 24 * gib,
                TotalFilesExpected: 4),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeUpdateFromTask(vm, task, "Preparing run...");

        Assert.Contains("Building plan...", vm.ActivitySummaryText);
        Assert.DoesNotContain("measuring recent average", vm.ActivitySummaryText);
        Assert.DoesNotContain("ETA: estimating", vm.StatusMessage);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_SpeedUsesRollingMinuteAfterWarmup()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        var startedAt = DateTimeOffset.Parse("2026-06-03T12:00:00Z");
        const long mib = 1024L * 1024;
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 100 * mib,
                CurrentPath: "large.bin",
                CurrentItemBytesProcessed: 100 * mib,
                CurrentItemTotalBytes: 2_000 * mib,
                TotalBytesExpected: 4_000 * mib,
                TotalFilesExpected: 2),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        _ = InvokeRecordProgressSample(vm, task.Progress, startedAt, startedAt);
        _ = InvokeRecordProgressSample(
            vm,
            task.Progress with { BytesProcessed = 600 * mib },
            startedAt,
            startedAt + TimeSpan.FromSeconds(5));
        var minuteAverage = InvokeRecordProgressSample(
            vm,
            task.Progress with { BytesProcessed = 6_100 * mib },
            startedAt,
            startedAt + TimeSpan.FromSeconds(60));
        var rollingMinuteAverage = InvokeRecordProgressSample(
            vm,
            task.Progress with { BytesProcessed = 12_600 * mib },
            startedAt,
            startedAt + TimeSpan.FromSeconds(65));

        Assert.Equal(100 * mib, minuteAverage!.Value, precision: 0);
        Assert.Equal(200 * mib, rollingMinuteAverage!.Value, precision: 0);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_WithKnownTotalUsesIndeterminateUntilRecentSample()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient()) { IsRunning = true };
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 50 * 1024 * 1024,
                CurrentPath: "large.bin",
                CurrentItemBytesProcessed: 50 * 1024 * 1024,
                CurrentItemTotalBytes: 100 * 1024 * 1024,
                TotalBytesExpected: 200 * 1024 * 1024,
                TotalFilesExpected: 2),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeUpdateFromTask(vm, task, "Scanning files...");

        Assert.True(vm.IsLiveProgressIndeterminate);
        Assert.Equal(0, vm.LiveProgressValue);
        Assert.True(vm.ShowLiveProgressDetails);
        Assert.StartsWith("Scanning metadata:", vm.StatusMessage);

        InvokeRecordProgressSample(
            vm,
            task.Progress,
            startedAt,
            startedAt);
        SetPrivateField(vm, "_lastProgressRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(1));
        SetPrivateField(vm, "_lastTextRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(3));
        var laterTask = task with
        {
            Progress = task.Progress with
            {
                BytesProcessed = 100 * 1024 * 1024,
                CurrentItemBytesProcessed = 100 * 1024 * 1024
            }
        };

        InvokeUpdateFromTask(vm, laterTask, "Scanning files...");

        Assert.False(vm.IsLiveProgressIndeterminate);
        Assert.True(vm.LiveProgressValue > 0);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_UsesCurrentFileLowerBoundWhenTotalIsProvisional()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient()) { IsRunning = true };
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 51 * 1024 * 1024,
                CurrentPath: "Jiburiu 1+2.mp4",
                CurrentItemBytesProcessed: 51 * 1024 * 1024,
                CurrentItemTotalBytes: 7_120L * 1024 * 1024,
                TotalBytesExpected: 113 * 1024 * 1024,
                TotalFilesExpected: 2),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeUpdateFromTask(vm, task, "Scanning files...");

        Assert.True(vm.IsLiveProgressIndeterminate);
        Assert.Equal(0, vm.LiveProgressValue);
        Assert.StartsWith("Scanning metadata:", vm.StatusMessage);
        Assert.Null(vm.CurrentItemText);

        InvokeRecordProgressSample(
            vm,
            task.Progress,
            startedAt,
            startedAt);
        SetPrivateField(vm, "_lastProgressRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(1));
        SetPrivateField(vm, "_lastTextRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(3));
        InvokeUpdateFromTask(
            vm,
            task with { Progress = task.Progress with { BytesProcessed = 102 * 1024 * 1024, CurrentItemBytesProcessed = 102 * 1024 * 1024 } },
            "Scanning files...");

        Assert.False(vm.IsLiveProgressIndeterminate);
        Assert.InRange(vm.LiveProgressValue, 0.1, 2.0);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_DoesNotStoreHiddenProvisionalTargetBeforeReadFrame()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient())
        {
            IsRunning = true,
            StatusMessage = "Scanning files..."
        };
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        SetPrivateField(vm, "_lastProgressRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(1));
        SetPrivateField(vm, "_lastTextRenderAt", DateTimeOffset.UtcNow);
        var firstTask = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 51 * 1024 * 1024,
                CurrentPath: "Jiburiu 1+2.mp4",
                TotalBytesExpected: 113 * 1024 * 1024,
                TotalFilesExpected: 2),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeUpdateFromTask(vm, firstTask, "Scanning files...");

        Assert.Equal(0, vm.LiveProgressValue);
        Assert.False(vm.ShowLiveProgressDetails);

        var secondTask = firstTask with
        {
            Progress = firstTask.Progress with
            {
                CurrentItemBytesProcessed = 51 * 1024 * 1024,
                CurrentItemTotalBytes = 7_120L * 1024 * 1024
            }
        };

        InvokeRecordProgressSample(
            vm,
            secondTask.Progress with
            {
                BytesProcessed = 10 * 1024 * 1024,
                CurrentItemBytesProcessed = 10 * 1024 * 1024
            },
            startedAt,
            startedAt);
        SetPrivateField(vm, "_lastProgressRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(1));
        SetPrivateField(vm, "_lastTextRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(3));
        InvokeUpdateFromTask(vm, secondTask, "Scanning files...");

        Assert.True(vm.ShowLiveProgressDetails);
        Assert.InRange(vm.LiveProgressValue, 0.1, 1.0);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_RetainsVisibleFrameWhenSiblingScanUpdateIsIncomplete()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient()) { IsRunning = true };
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var stableTask = new WizardTaskDto(
            TaskId: "scan-left",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 2_030L * 1024 * 1024,
                CurrentPath: "Jiburiu 1+2.mp4",
                CurrentItemBytesProcessed: 1_030L * 1024 * 1024,
                CurrentItemTotalBytes: 7_120L * 1024 * 1024,
                TotalBytesExpected: 28L * 1024 * 1024 * 1024,
                TotalFilesExpected: 414),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeUpdateFromTask(vm, stableTask, "Scanning files...");

        var status = vm.StatusMessage;
        var currentItem = vm.CurrentItemText;
        var progressValue = vm.LiveProgressValue;
        Assert.True(vm.ShowLiveProgressDetails);
        Assert.StartsWith("Scanning metadata:", status);

        SetPrivateField(vm, "_lastProgressRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(1));
        SetPrivateField(vm, "_lastTextRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(3));
        var incompleteSiblingTask = new WizardTaskDto(
            TaskId: "scan-right",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Starting...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 2_030L * 1024 * 1024,
                CurrentPath: null,
                TotalBytesExpected: 28L * 1024 * 1024 * 1024,
                TotalFilesExpected: 414),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeUpdateFromTask(vm, incompleteSiblingTask, "Scanning files...");

        Assert.Equal(status, vm.StatusMessage);
        Assert.Equal(currentItem, vm.CurrentItemText);
        Assert.Equal(progressValue, vm.LiveProgressValue);
        Assert.True(vm.ShowLiveProgressDetails);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_RecalculatesPercentWhenDiscoveredTotalGrows()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient()) { IsRunning = true };
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        const long gib = 1024L * 1024 * 1024;
        var firstTask = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning...",
                FilesProcessed: 100,
                ErrorCount: 0,
                BytesProcessed: 8 * gib,
                CurrentPath: null,
                TotalBytesExpected: 9 * gib,
                TotalFilesExpected: 200),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeRecordProgressSample(
            vm,
            firstTask.Progress with { BytesProcessed = 7 * gib },
            startedAt,
            startedAt);
        InvokeUpdateFromTask(vm, firstTask, "Scanning files...");

        Assert.InRange(vm.LiveProgressValue, 85, 90);

        SetPrivateField(vm, "_lastProgressRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(1));
        SetPrivateField(vm, "_lastTextRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(3));
        var expandedTotalTask = firstTask with
        {
            Progress = firstTask.Progress with
            {
                BytesProcessed = 8_250L * 1024 * 1024,
                TotalBytesExpected = 28 * gib,
                TotalFilesExpected = 414
            }
        };

        InvokeUpdateFromTask(vm, expandedTotalTask, "Scanning files...");

        Assert.InRange(vm.LiveProgressValue, 28, 31);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_RetainsVisibleFrameWhenLaterSnapshotHasNoProgress()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient()) { IsRunning = true };
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var stableTask = new WizardTaskDto(
            TaskId: "scan-left",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning...",
                FilesProcessed: 1,
                ErrorCount: 0,
                BytesProcessed: 211 * 1024 * 1024,
                CurrentPath: null,
                TotalBytesExpected: 28L * 1024 * 1024 * 1024,
                TotalFilesExpected: 414),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeUpdateFromTask(vm, stableTask, "Scanning files...");

        var status = vm.StatusMessage;
        var activity = vm.ActivitySummaryText;
        var progressValue = vm.LiveProgressValue;
        Assert.True(vm.ShowLiveProgressDetails);
        Assert.StartsWith("Scanning metadata:", status);

        SetPrivateField(vm, "_lastProgressRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(1));
        SetPrivateField(vm, "_lastTextRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(3));
        var noProgressTask = new WizardTaskDto(
            TaskId: "scan-left",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Preparing run...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 0,
                CurrentPath: null),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeUpdateFromTask(vm, noProgressTask, "Scanning files...");

        Assert.Equal(status, vm.StatusMessage);
        Assert.Equal(activity, vm.ActivitySummaryText);
        Assert.Equal(progressValue, vm.LiveProgressValue);
        Assert.True(vm.ShowLiveProgressDetails);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_RemainsVisibleAfterProgressFrameWhenStatusChanges()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient()) { IsRunning = true };
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 2_030L * 1024 * 1024,
                CurrentPath: "Jiburiu 1+2.mp4",
                CurrentItemBytesProcessed: 1_030L * 1024 * 1024,
                CurrentItemTotalBytes: 7_120L * 1024 * 1024,
                TotalBytesExpected: 28L * 1024 * 1024 * 1024,
                TotalFilesExpected: 414),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeUpdateFromTask(vm, task, "Scanning files...");

        Assert.True(vm.ShowLiveProgressDetails);
        Assert.True(vm.HasShownLiveProgressDetails);

        vm.StatusMessage = "Building plan...";

        Assert.False(vm.ShowLiveProgressDetails);
        Assert.True(vm.HasShownLiveProgressDetails);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_HidesDetailsUntilReadHeadlineIsReady()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient())
        {
            IsRunning = true,
            StatusMessage = "Scanning right side...",
            LiveProgressValue = 67,
            ActivitySummaryText = "Preparation speed: 3.35 GB/s recent average"
        };

        Assert.False(vm.IsLiveProgressIndeterminate);
        Assert.False(vm.ShowLiveProgressDetails);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_ShowsDetailsForIndeterminateBridge()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient())
        {
            IsRunning = true,
            StatusMessage = "Scanning files...",
            IsLiveProgressIndeterminate = true
        };

        Assert.True(vm.ShowLiveProgressDetails);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_WithoutKnownTotalUsesIndeterminateWarmup()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient()) { IsRunning = true };
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 50 * 1024 * 1024,
                CurrentPath: "large.bin",
                CurrentItemBytesProcessed: 50 * 1024 * 1024,
                CurrentItemTotalBytes: 100 * 1024 * 1024),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeUpdateFromTask(vm, task, "Scanning files...");

        Assert.True(vm.IsLiveProgressIndeterminate);
        Assert.Equal(0, vm.LiveProgressValue);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_SeparatesBytesReadFromFilesFinished()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 12L * 1024 * 1024 * 1024,
                CurrentPath: "Jiburiu 1+2.mp4",
                CurrentItemBytesProcessed: 6L * 1024 * 1024 * 1024,
                CurrentItemTotalBytes: 7L * 1024 * 1024 * 1024,
                TotalBytesExpected: 28L * 1024 * 1024 * 1024,
                TotalFilesExpected: 414),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeUpdateFromTask(vm, task, "Scanning files...");

        Assert.Contains("Scanning metadata: 12 GB", vm.StatusMessage);
        Assert.Contains("Errors: 0", vm.StatusMessage);
        Assert.Contains("ETA:", vm.StatusMessage);
        Assert.Null(vm.CurrentItemText);
        Assert.DoesNotContain("Processed 0 files", vm.StatusMessage);
        Assert.DoesNotContain("files finished", vm.StatusMessage);
        Assert.DoesNotContain("work completed: 0 files", vm.ActivitySummaryText);
        Assert.DoesNotContain("Read/hash progress", vm.ActivitySummaryText);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_ShowsDiscoveryHintBeforeTotalsAreKnown()
    {
        var vm = new CompareStepViewModel(new FakeOrchestratorControlClient());
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "RunPreparation",
            Status: "Running",
            CreatedAt: startedAt,
            StartedAt: startedAt,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning left side...",
                FilesProcessed: 5,
                ErrorCount: 0,
                BytesProcessed: 50 * 1024 * 1024,
                CurrentPath: "movies.rpa"),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeUpdateFromTask(vm, task, "Scanning left side...");

        Assert.StartsWith("Scanning metadata:", vm.StatusMessage);
        Assert.True(vm.ShowPreparationWorkloadGrowthHint);
    }

    private static void InvokeUpdateFromTask(
        CompareStepViewModel vm,
        WizardTaskDto task,
        string fallbackStage)
    {
        var method = typeof(CompareStepViewModel).GetMethod(
            "UpdateFromTask",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        method.Invoke(vm, [task, fallbackStage]);
    }

    private static double? InvokeRecordProgressSample(
        CompareStepViewModel vm,
        WizardTaskProgressDto progress,
        DateTimeOffset startedAt,
        DateTimeOffset now)
    {
        var method = typeof(CompareStepViewModel).GetMethod(
            "RecordProgressSample",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        return (double?)method.Invoke(vm, [progress, startedAt, now]);
    }

    private static void InvokeRecordPreparationLaneSamples(
        CompareStepViewModel vm,
        RunPreparationSnapshotDto snapshot,
        DateTimeOffset now)
    {
        var method = typeof(CompareStepViewModel).GetMethod(
            "RecordPreparationLaneSamples",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        method.Invoke(vm, [snapshot, now]);
    }

    private static void SetPrivateField<T>(object instance, string fieldName, T value)
    {
        var field = instance.GetType().GetField(
            fieldName,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(field);
        field.SetValue(instance, value);
    }

    [Fact]
    public async Task PreflightStep_RunWithErrors_BlocksAdvance()
    {
        var client = new FakeOrchestratorControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto(
                [new PreflightIssueDto("Error", "MISSING", "left path missing", "L")])
        };
        var vm = new PreflightStepViewModel(client);
        await vm.RunAsync(new WizardPair { LeftPath = "L", RightPath = "R" });

        Assert.Single(vm.Issues);
        Assert.Equal(1, vm.ErrorCount);
        Assert.True(vm.HasRun);
        Assert.False(vm.CanAdvance);
        Assert.True(vm.HasIssues);
        Assert.Contains("error to fix", vm.PreflightStatusText);
        Assert.Contains("Fix the item below", vm.PreflightGuidanceText);
    }

    [Fact]
    public async Task PreflightStep_RunWithoutErrors_AllowsAdvance()
    {
        var client = new FakeOrchestratorControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto(
                [new PreflightIssueDto("Info", "INFO", "informational", null)])
        };
        var vm = new PreflightStepViewModel(client);
        await vm.RunAsync(new WizardPair { LeftPath = "L", RightPath = "R" });

        Assert.True(vm.CanAdvance);
        Assert.Equal(0, vm.ErrorCount);
        Assert.Equal(1, vm.InfoCount);
        Assert.True(vm.HasIssues);
        Assert.Equal("Preflight passed.", vm.PreflightStatusText);
        Assert.Equal("No blocking preflight problems were found.", vm.PreflightGuidanceText);
    }

    [Fact]
    public async Task CompareStep_RunPreparation_CompletesAndExposesSinglePlan()
    {
        var client = new FakeOrchestratorControlClient
        {
            RunPreparationResultFactory = request =>
            {
                var plan = new PlanResultDto(
                    PlanPath: "/tmp/out.plan.json",
                    LeftRoot: request.FolderPairs[0].LeftPath,
                    RightRoot: request.FolderPairs[0].RightPath,
                    SyncMode: "OneWayLeftToRight",
                    CompareMode: "Checksum",
                    TotalActions: 1,
                    CopyNew: 1,
                    CopyOverwrite: 0,
                    Skipped: 0,
                    TotalCopyBytes: 10,
                    Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "MissingRight", 10)]);
                return new RunPreparationResultDto(
                    [plan],
                    new PreflightResultDto([]),
                    new RunPreparationSnapshotDto(
                        "prep-1",
                        "Succeeded",
                        1,
                        1,
                        1,
                        10,
                        []),
                    [
                        new RunPreparationPairResultDto(
                            request.FolderPairs[0].Id,
                            request.FolderPairs[0].DisplayName,
                            request.FolderPairs[0].LeftPath,
                            request.FolderPairs[0].RightPath,
                            "Planned",
                            plan)
                    ]);
            }
        };
        var vm = new CompareStepViewModel(client);

        var result = await vm.RunPreparationAsync(RunPreparationRequest());

        Assert.Same(result, vm.PreparationResult);
        Assert.True(vm.HasResult);
        Assert.Equal("/tmp/out.plan.json", vm.PlanResult!.PlanPath);
        Assert.True(vm.HasPlannedActions);
        Assert.False(vm.HasNoActions);
        Assert.Contains("1 action", vm.PlanStatusText);
        Assert.Single(client.RunPreparationCalls);
    }

    [Fact]
    public async Task CompareStep_RunPreparationPolling_RefreshesTextWhenContentHashWorkStarts()
    {
        var now = DateTimeOffset.UtcNow;
        var taskId = "wiz-hash-start";
        var startedTask = RunPreparationTask(
            taskId,
            "Running",
            now,
            new WizardTaskProgressDto(
                "Preparing run...",
                FilesProcessed: 155,
                ErrorCount: 0,
                BytesProcessed: 871_640_000,
                CurrentPath: null,
                TotalBytesExpected: null,
                TotalFilesExpected: null),
            new RunPreparationProgressDto(
                MetadataFilesScanned: 155,
                MetadataBytesScanned: 871_640_000),
            new RunPreparationSnapshotDto(
                "prep-ui",
                "Running",
                TotalPairs: 2,
                PlansPrepared: 0,
                FilesHashed: 0,
                BytesHashed: 0,
                Endpoints:
                [
                    new RunPreparationEndpointSnapshotDto(
                        "firebird",
                        "Left",
                        "Running",
                        RootCount: 1,
                        ManifestCount: 0,
                        FilesDiscovered: 155,
                        FilesHashed: 0,
                        BytesHashed: 0,
                        BytesDiscovered: 871_640_000,
                        MetadataFilesScanned: 155,
                        MetadataBytesScanned: 871_640_000),
                    new RunPreparationEndpointSnapshotDto(
                        "aegis",
                        "Right",
                        "Queued",
                        RootCount: 1,
                        ManifestCount: 0,
                        FilesDiscovered: 0,
                        FilesHashed: 0,
                        BytesHashed: 0)
                ],
                MetadataFilesScanned: 155,
                MetadataBytesScanned: 871_640_000));
        var hashTask = RunPreparationTask(
            taskId,
            "Running",
            now,
            new WizardTaskProgressDto(
                "Preparing run...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 64L * 1024L * 1024L,
                CurrentPath: null,
                TotalBytesExpected: 13_877_258_365,
                TotalFilesExpected: null),
            new RunPreparationProgressDto(
                MetadataFilesScanned: 207,
                MetadataBytesScanned: 15_032_164_426,
                MetadataFilesExpected: 207,
                MetadataBytesExpected: 15_032_164_426,
                ContentFilesHashed: 0,
                ContentBytesHashed: 64L * 1024L * 1024L,
                ContentBytesExpected: 13_877_258_365),
            new RunPreparationSnapshotDto(
                "prep-ui",
                "Running",
                TotalPairs: 2,
                PlansPrepared: 1,
                FilesHashed: 0,
                BytesHashed: 64L * 1024L * 1024L,
                Endpoints:
                [
                    new RunPreparationEndpointSnapshotDto(
                        "firebird",
                        "Left",
                        "Running",
                        RootCount: 1,
                        ManifestCount: 1,
                        FilesDiscovered: 207,
                        FilesHashed: 0,
                        BytesHashed: 64L * 1024L * 1024L,
                        BytesDiscovered: 15_032_164_426,
                        MetadataFilesScanned: 207,
                        MetadataBytesScanned: 15_032_164_426,
                        MetadataFilesExpected: 207,
                        MetadataBytesExpected: 15_032_164_426,
                        ContentFilesHashed: 0,
                        ContentBytesHashed: 64L * 1024L * 1024L,
                        ContentBytesExpected: 13_877_258_365),
                    new RunPreparationEndpointSnapshotDto(
                        "aegis",
                        "Right",
                        "Succeeded",
                        RootCount: 1,
                        ManifestCount: 1,
                        FilesDiscovered: 0,
                        FilesHashed: 0,
                        BytesHashed: 0,
                        MetadataFilesExpected: 0,
                        MetadataBytesExpected: 0)
                ],
                MetadataFilesScanned: 207,
                MetadataBytesScanned: 15_032_164_426,
                MetadataFilesExpected: 207,
                MetadataBytesExpected: 15_032_164_426,
                ContentFilesHashed: 0,
                ContentBytesHashed: 64L * 1024L * 1024L,
                ContentBytesExpected: 13_877_258_365));
        var releaseCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completedTask = RunPreparationTask(
            taskId,
            "Succeeded",
            now,
            new WizardTaskProgressDto(
                "Preparation complete.",
                FilesProcessed: 2,
                ErrorCount: 0,
                BytesProcessed: 13_877_258_365,
                CurrentPath: null,
                TotalBytesExpected: 13_877_258_365),
            hashTask.RunPreparationProgress!,
            hashTask.PreparationSnapshot!) with
            {
                CompletedAt = now.AddSeconds(2),
                RunPreparationResult = new RunPreparationResultDto(
                    [],
                    new PreflightResultDto([]),
                    hashTask.PreparationSnapshot! with { Status = "Succeeded" },
                    [])
            };

        var pollCount = 0;
        var client = new FakeOrchestratorControlClient
        {
            StartRunPreparationTaskFactory = _ => Task.FromResult(startedTask),
            GetWizardTaskFactory = async (_, ct) =>
            {
                pollCount++;
                if (pollCount == 1)
                    return hashTask;

                await releaseCompletion.Task.WaitAsync(ct);
                return completedTask;
            }
        };
        var vm = new CompareStepViewModel(client);

        var running = vm.RunPreparationAsync(RunPreparationRequest());
        await WaitForAsync(
            () => vm.StatusMessage?.Contains("Hashing content:", StringComparison.OrdinalIgnoreCase) == true,
            CancellationToken.None);

        Assert.Contains("Hashing content:", vm.StatusMessage);
        Assert.DoesNotContain("aegis (Right): waiting", vm.StatusMessage);

        releaseCompletion.SetResult();
        await running;
    }

    [Fact]
    public async Task CompareStep_RunPreparationFailure_SurfacesReason()
    {
        var client = new FakeOrchestratorControlClient
        {
            RunPreparationResultFactory = _ => throw new InvalidOperationException("Endpoint unavailable.")
        };
        var vm = new CompareStepViewModel(client);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            vm.RunPreparationAsync(RunPreparationRequest()));

        Assert.Equal("Endpoint unavailable.", ex.Message);
        Assert.False(vm.HasResult);
        Assert.Equal("Endpoint unavailable.", vm.ErrorMessage);
        Assert.Equal("Preparation stopped.", vm.DisplayStatusText);
        Assert.Contains("Endpoint unavailable.", vm.ErrorSummaryText);
    }

    private static RunPreparationRequestDto RunPreparationRequest() => new(
        JobName: "Photos",
        FolderPairs:
        [
            new RunPreparationFolderPairDto(
                "pair-1",
                "Pair 1",
                IsEnabled: true,
                @"C:\L",
                @"D:\R",
                LeftEndpointId: null,
                RightEndpointId: null,
                "OneWayLeftToRight",
                "Checksum")
        ],
        JobDefinitionName: "photos");

    [Fact]
    public void PlanReviewStep_RightToLeft_ShowsActualDestinationAndApprovesLeftOnlyRemoval()
    {
        var vm = new PlanReviewStepViewModel();
        vm.Load(new PlanResultDto(
            "reverse.json", @"D:\Backup", @"H:\Source", "OneWayRightToLeft", "Checksum",
            TotalActions: 3, CopyNew: 1, CopyOverwrite: 1, Skipped: 0, TotalCopyBytes: 150,
            Actions:
            [
                new("copy", "new.txt", "CopyNew", "MissingLeft", 100),
                new("update", "existing.txt", "CopyOverwrite", "NewerRight", 50,
                    ExpectedDestinationSizeBytes: 25, ExpectedChecksum: "right-hash", ExpectedDestinationChecksum: "left-hash"),
                new("remove", "extra.txt", "Delete", "MissingRight", null, ExpectedDestinationSizeBytes: 10)
            ]));

        var copy = vm.Actions.Single(action => action.ActionId == "copy");
        Assert.False(copy.LeftFileExists);
        Assert.Equal(100, copy.RightSizeBytes);
        Assert.Equal("<-", copy.OperationGlyph);
        Assert.Equal("Copy right to left", copy.OperationLabel);
        var update = vm.Actions.Single(action => action.ActionId == "update");
        Assert.Equal(25, update.LeftSizeBytes);
        Assert.Equal("left-hash", update.LeftChecksum);
        Assert.Equal("right-hash", update.RightChecksum);
        Assert.Contains(@"Source: H:\Source\existing.txt", update.BuildHoverInfoText(""));
        Assert.Contains(@"Target: D:\Backup\existing.txt", update.BuildHoverInfoText(""));
        var removal = vm.Actions.Single(action => action.ActionId == "remove");
        Assert.False(removal.RightFileExists);
        Assert.Equal(10, removal.LeftSizeBytes);
        Assert.Equal("Remove left-only file", removal.OperationLabel);
        Assert.Contains("the left side", vm.RunDirectionText);
        Assert.Contains("FIREBIRD", vm.SafetyWarningText);
        Assert.Contains(@"D:\ - ", vm.SummaryToolTip);
        Assert.True(Assert.Single(vm.ReviewRows.OfType<FolderTreeHeaderRowViewModel>()).IsRightToLeft);

        removal.IsSkipped = true;
        Assert.Contains("right to left", vm.RunDirectionText);
        Assert.DoesNotContain("removals", vm.RunDirectionText);
    }

    [Fact]
    public void PlanReviewStep_Load_PopulatesActionsAndSummary()
    {
        var vm = new PlanReviewStepViewModel();
        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 2, CopyNew: 1, CopyOverwrite: 1, Skipped: 0,
            TotalCopyBytes: 12345,
            Actions:
            [
                new PlanActionDto("act-0001", "a.bin", "CopyNew", "MissingRight", 100),
                new PlanActionDto("act-0002", "b.bin", "CopyOverwrite", "NewerLeft", 12245)
            ]));

        Assert.True(vm.HasPlan);
        Assert.Equal(2, vm.Actions.Count);
        Assert.Equal(2, vm.FilteredActions.Count);
        Assert.Contains("Copy new=1", vm.Summary);
        Assert.Contains("Overwrite=1", vm.Summary);
        Assert.Equal(2, vm.AllCount);
        Assert.Equal(1, vm.CopyNewCount);
        Assert.Equal(1, vm.CopyOverwriteCount);
        Assert.Contains("Showing 2", vm.Statistics);
        Assert.Contains("include=2", vm.Statistics);
        Assert.Contains(vm.TypeFilters, filter => filter.Type == SyncActionType.Skip);
        Assert.False(vm.HasSafetyWarning);
        Assert.True(vm.HasActions);
        Assert.False(vm.HasNoActions);
        Assert.True(vm.CanAdvance);
        Assert.Contains("left to right", vm.RunDirectionText);
        Assert.Contains("one way", vm.RunDirectionText);
    }

    [Fact]
    public void PlanReviewStep_LoadCombined_AggregatesActionsAndPreservesPlanIdentity()
    {
        var vm = new PlanReviewStepViewModel();
        var first = new PlanResultDto(
            PlanPath: @"C:\scratch\photos.plan.json",
            LeftRoot: @"D:\Photos",
            RightRoot: @"H:\Photos",
            SyncMode: "OneWayLeftToRight",
            CompareMode: "Checksum",
            TotalActions: 1,
            CopyNew: 1,
            CopyOverwrite: 0,
            Skipped: 0,
            TotalCopyBytes: 100,
            Actions: [new PlanActionDto("act-0001", "same-name.bin", "CopyNew", "MissingRight", 100)]);
        var second = new PlanResultDto(
            PlanPath: @"C:\scratch\docs.plan.json",
            LeftRoot: @"D:\Docs",
            RightRoot: @"H:\Docs",
            SyncMode: "OneWayLeftToRight",
            CompareMode: "Checksum",
            TotalActions: 1,
            CopyNew: 0,
            CopyOverwrite: 1,
            Skipped: 0,
            TotalCopyBytes: 200,
            Actions: [new PlanActionDto("act-0001", "same-name.bin", "CopyOverwrite", "NewerLeft", 200)]);

        vm.LoadCombined(
        [
            new SyncPlanReviewSource(0, "photos", "Photos", first),
            new SyncPlanReviewSource(1, "docs", "Docs", second)
        ]);

        Assert.True(vm.HasPlan);
        Assert.Null(vm.Plan);
        Assert.Equal(2, vm.Actions.Count);
        Assert.Equal(2, vm.Review.Summary.TotalActions);
        Assert.Equal(300, vm.Review.Summary.TotalCopyBytes);
        Assert.Contains("2 action", vm.Summary);
        Assert.Equal("2 plan artifacts prepared", vm.PlanPath);
        Assert.Equal("photos", vm.Actions[0].FolderPairId);
        Assert.Equal("docs", vm.Actions[1].FolderPairId);
        Assert.Equal(@"C:\scratch\photos.plan.json", vm.Actions[0].PlanPath);
        Assert.Equal(@"C:\scratch\docs.plan.json", vm.Actions[1].PlanPath);

        vm.Actions[0].Approval = "Ignore";

        var approvals = vm.ToApprovalRequests();
        Assert.Equal(2, approvals.Count);
        Assert.Equal(@"C:\scratch\photos.plan.json", approvals[0].PlanPath);
        Assert.Equal("Ignore", approvals[0].Actions.Single().Approval);
        Assert.Equal(@"C:\scratch\docs.plan.json", approvals[1].PlanPath);
        Assert.Equal("Process", approvals[1].Actions.Single().Approval);
    }

    [Fact]
    public void PlanReviewStep_SummaryToolTip_BreaksCopyDataDownByDestinationDrive()
    {
        var vm = new PlanReviewStepViewModel();
        var oneGiB = 1024L * 1024 * 1024;
        var first = new PlanResultDto(
            PlanPath: @"C:\scratch\photos.plan.json",
            LeftRoot: @"D:\Photos",
            RightRoot: @"H:\Photos",
            SyncMode: "OneWayLeftToRight",
            CompareMode: "Checksum",
            TotalActions: 1,
            CopyNew: 1,
            CopyOverwrite: 0,
            Skipped: 0,
            TotalCopyBytes: 2 * oneGiB,
            Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "MissingRight", 2 * oneGiB)]);
        var second = new PlanResultDto(
            PlanPath: @"C:\scratch\movies.plan.json",
            LeftRoot: @"D:\Movies",
            RightRoot: @"G:\Movies",
            SyncMode: "OneWayLeftToRight",
            CompareMode: "Checksum",
            TotalActions: 1,
            CopyNew: 1,
            CopyOverwrite: 0,
            Skipped: 0,
            TotalCopyBytes: oneGiB,
            Actions: [new PlanActionDto("act-0002", "b.bin", "CopyNew", "MissingRight", oneGiB)]);

        vm.LoadCombined(
        [
            new SyncPlanReviewSource(0, "photos", "Photos", first),
            new SyncPlanReviewSource(1, "movies", "Movies", second)
        ]);

        Assert.Contains("3 GB", vm.Summary);
        Assert.Contains("not a single-drive free-space requirement", vm.SummaryToolTip);
        Assert.Contains("1 GB = 1024 MB", vm.SummaryToolTip);
        Assert.Contains(@"H:\ - 2 GB", vm.SummaryToolTip);
        Assert.Contains(@"G:\ - 1 GB", vm.SummaryToolTip);
    }

    [Fact]
    public void PlanReviewStep_Load_BuildsFolderTreeReviewRows()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Source", RightRoot: @"H:\Target",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 600,
            Actions:
            [
                new PlanActionDto("act-0001", "root.txt", "CopyNew", "MissingRight", 100),
                new PlanActionDto("act-0002", "docs/a.bin", "CopyNew", "MissingRight", 200),
                new PlanActionDto("act-0003", "docs/b.bin", "CopyNew", "MissingRight", 300)
            ]));

        Assert.Equal(5, vm.ReviewRows.Count);

        var rootGroup = Assert.IsType<FolderTreeHeaderRowViewModel>(vm.ReviewRows[0]);
        Assert.Equal("Source", rootGroup.FolderDisplayName);
        Assert.Equal(1, rootGroup.Summary.DirectFiles);
        Assert.Equal(3, rootGroup.Summary.TotalFiles);
        Assert.Contains(@"D:\Source", rootGroup.FolderContextText);
        Assert.Contains(@"H:\Target", rootGroup.FolderContextText);

        var rootFile = Assert.IsType<FileSyncRowViewModel>(vm.ReviewRows[1]);
        Assert.Equal("root.txt", rootFile.RelativePath);
        Assert.True(rootFile.IndentWidth >= 28);

        var docsGroup = Assert.IsType<FolderTreeHeaderRowViewModel>(vm.ReviewRows[2]);
        Assert.Equal("docs", docsGroup.FolderDisplayName);
        Assert.Equal(2, docsGroup.Summary.TotalFiles);
        Assert.Equal(2, docsGroup.Summary.IncludedFiles);
        Assert.Equal(0, docsGroup.Summary.SkippedFiles);
        Assert.Contains("<1 KB", docsGroup.GroupSummaryText);
    }

    [Fact]
    public void PlanReviewStep_Load_FolderSummaryCountsAllDescendantFolders()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Source", RightRoot: @"H:\Target",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 600,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/root.jpg", "CopyNew", "MissingRight", 100),
                new PlanActionDto("act-0002", "Brugge/upload/direct.jpg", "CopyNew", "MissingRight", 200),
                new PlanActionDto("act-0003", "Brugge/upload/org/nested.jpg", "CopyNew", "MissingRight", 300)
            ]));

        var root = vm.ReviewRows
            .OfType<FolderTreeHeaderRowViewModel>()
            .Single(row => row.FolderDisplayName == "Source");
        var bruges = vm.ReviewRows
            .OfType<FolderTreeHeaderRowViewModel>()
            .Single(row => row.FolderDisplayName == "Brugge");
        var upload = vm.ReviewRows
            .OfType<FolderTreeHeaderRowViewModel>()
            .Single(row => row.FolderDisplayName == "upload");
        var org = vm.ReviewRows
            .OfType<FolderTreeHeaderRowViewModel>()
            .Single(row => row.FolderDisplayName == "org");

        Assert.Equal(3, root.Summary.ChildFolders);
        Assert.Equal(2, bruges.Summary.ChildFolders);
        Assert.Equal(1, upload.Summary.ChildFolders);
        Assert.Equal(0, org.Summary.ChildFolders);
        Assert.Contains("2 folders", bruges.GroupSummaryText);
    }

    [Fact]
    public void PlanReviewStep_ApprovalChanges_RebuildFolderTreeRows()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 100,
            Actions: [new PlanActionDto("act-0001", "docs/a.bin", "CopyNew", "MissingRight", 100)]));

        var fileRow = vm.ReviewRows.OfType<FileSyncRowViewModel>().Single();
        fileRow.IsSkipped = true;

        var group = vm.ReviewRows
            .OfType<FolderTreeHeaderRowViewModel>()
            .Single(row => row.RelativePath == "docs");
        Assert.Equal(0, group.Summary.IncludedFiles);
        Assert.Equal(1, group.Summary.SkippedFiles);
        Assert.Equal("Ignore", Assert.Single(vm.Actions).Approval);
    }

    [Fact]
    public void PlanReviewStep_ApplyApprovalToRows_UpdatesSelectedFileRowsAsBatch()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 600,
            Actions:
            [
                new PlanActionDto("act-0001", "docs/a.bin", "CopyNew", "MissingRight", 100),
                new PlanActionDto("act-0002", "docs/b.bin", "CopyNew", "MissingRight", 200, "Ignore"),
                new PlanActionDto("act-0003", "docs/c.bin", "CopyNew", "MissingRight", 300)
            ]));

        var selectedRows = vm.ReviewRows
            .OfType<FileSyncRowViewModel>()
            .Where(row => row.RelativePath is "docs/a.bin" or "docs/b.bin")
            .Cast<SyncPlanRowViewModel>()
            .ToArray();

        vm.ApplyApprovalToRows(selectedRows, "Ignore");

        Assert.Equal("Ignore", vm.Actions.Single(action => action.ActionId == "act-0001").Approval);
        Assert.Equal("Ignore", vm.Actions.Single(action => action.ActionId == "act-0002").Approval);
        Assert.Equal("Process", vm.Actions.Single(action => action.ActionId == "act-0003").Approval);
        Assert.Equal(1, vm.IncludedActionCount);
        Assert.Equal(2, vm.SkippedActionCount);
        Assert.Contains("3 actions", vm.Summary);
        Assert.Contains("1 included", vm.Summary);
        Assert.Contains("2 skipped", vm.Summary);
        Assert.Contains("Copy new=1", vm.Summary);

        vm.ApplyApprovalToRows(selectedRows, "Process");

        Assert.Equal("Process", vm.Actions.Single(action => action.ActionId == "act-0001").Approval);
        Assert.Equal("Process", vm.Actions.Single(action => action.ActionId == "act-0002").Approval);
        Assert.Equal("Process", vm.Actions.Single(action => action.ActionId == "act-0003").Approval);
        Assert.DoesNotContain("skipped", vm.Summary);
        Assert.Contains("Copy new=3", vm.Summary);
    }

    [Fact]
    public void PlanReviewStep_ApplyApprovalToRows_UpdatesFolderDescendantRowsAsBatch()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 4, CopyNew: 4, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 1_000,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/root.jpg", "CopyNew", "MissingRight", 100),
                new PlanActionDto("act-0002", "Brugge/upload/direct.jpg", "CopyNew", "MissingRight", 200),
                new PlanActionDto("act-0003", "Brugge/upload/org/nested.jpg", "CopyNew", "MissingRight", 300),
                new PlanActionDto("act-0004", "Other/keep.jpg", "CopyNew", "MissingRight", 400)
            ]));

        var folder = vm.ReviewRows
            .OfType<FolderTreeHeaderRowViewModel>()
            .Single(row => row.RelativePath == "Brugge");

        vm.ApplyApprovalToRows([folder], "Ignore");

        Assert.Equal("Ignore", vm.Actions.Single(action => action.ActionId == "act-0001").Approval);
        Assert.Equal("Ignore", vm.Actions.Single(action => action.ActionId == "act-0002").Approval);
        Assert.Equal("Ignore", vm.Actions.Single(action => action.ActionId == "act-0003").Approval);
        Assert.Equal("Process", vm.Actions.Single(action => action.ActionId == "act-0004").Approval);
        Assert.Equal(1, vm.IncludedActionCount);
        Assert.Equal(3, vm.SkippedActionCount);

        folder = vm.ReviewRows
            .OfType<FolderTreeHeaderRowViewModel>()
            .Single(row => row.RelativePath == "Brugge");
        Assert.True(folder.IsSkipped);
        Assert.False(folder.IsIncluded);

        vm.ApplyApprovalToRows([folder], "Process");

        Assert.All(vm.Actions, action => Assert.Equal("Process", action.Approval));
        folder = vm.ReviewRows
            .OfType<FolderTreeHeaderRowViewModel>()
            .Single(row => row.RelativePath == "Brugge");
        Assert.True(folder.IsIncluded);
        Assert.False(folder.IsSkipped);
    }

    [Theory]
    [InlineData("Text")]
    [InlineData("Type")]
    [InlineData("Reason")]
    [InlineData("Skip")]
    public void PlanReviewStep_SkipsTheEntireFolderRegardlessOfFilter(string filter)
    {
        var vm = new PlanReviewStepViewModel();
        var plan = new PlanResultDto("plan", "L", "R", "OneWayLeftToRight", "Checksum", 3, 0, 0, 0, 0,
            [new("dir", "album", "RemoveEmptyDirectory", "MissingLeft", null),
             new("child", "album/nested/draft.txt", "CopyNew", "MissingRight", 1, Approval: "Ignore"),
             new("sibling", "album-two/keep.txt", "Delete", "MissingLeft", 1)]);
        vm.LoadCombined(
        [
            new(0, "a", "Pair A", plan),
            new(1, "b", "Pair B", plan with { PlanPath = "other", LeftRoot = "L2", RightRoot = "R2" })
        ]);
        switch (filter)
        {
            case "Text": vm.FilterText = "draft"; break;
            case "Type": vm.TypeFilters.Single(item => item.Type == SyncActionType.RemoveEmptyDirectory).IsChecked = true; break;
            case "Reason": vm.ReasonFilter = "Missing: right"; break;
            case "Skip": vm.TypeFilters.Single(item => item.Type == SyncActionType.Skip).IsChecked = true; break;
        }

        var target = Assert.Single(vm.ReviewRows.OfType<FolderTreeHeaderRowViewModel>(),
            row => row.PlanIndex == 0 && row.RelativePath == "album");
        vm.ApplyApprovalToRows([target], "Ignore");

        Assert.All(vm.Actions.Where(action => action.PlanIndex == 0 && action.ActionId is "dir" or "child"),
            action => Assert.True(action.IsSkipped));
        Assert.False(vm.Actions.Single(action => action.PlanIndex == 0 && action.ActionId == "sibling").IsSkipped);
        Assert.False(vm.Actions.Single(action => action.PlanIndex == 1 && action.ActionId == "dir").IsSkipped);
    }

    [Fact]
    public void PlanReviewStep_ReplacedRowsReleaseTheirActionSubscriptions()
    {
        var vm = new PlanReviewStepViewModel();
        vm.Load(new("plan", "L", "R", "OneWayLeftToRight", "Checksum", 1, 1, 0, 0, 1,
            [new("copy", "album/song.txt", "CopyNew", "MissingRight", 1)]));
        var obsolete = new List<FileSyncRowViewModel>();
        var obsoleteNotifications = 0;
        for (var cycle = 0; cycle < 50; cycle++)
        {
            var oldRow = Assert.Single(vm.ReviewRows.OfType<FileSyncRowViewModel>());
            obsolete.Add(oldRow);
            oldRow.PropertyChanged += (_, _) => obsoleteNotifications++;
            vm.FilterText = "hidden";
            vm.FilterText = "";
        }

        var current = Assert.Single(vm.ReviewRows.OfType<FileSyncRowViewModel>());
        var currentNotifications = 0;
        current.PropertyChanged += (_, _) => currentNotifications++;
        var action = current.Action;
        action.ApplyExecutionEvent(new ActionEventDto(0, "copy", DateTimeOffset.UtcNow,
            ActionState.Approved, ActionState.CopyingToStaging, null));
        Assert.True(currentNotifications > 0);
        Assert.Equal(0, obsoleteNotifications);

        vm.Reset();
        var before = currentNotifications;
        action.ApplyExecutionEvent(new ActionEventDto(1, "copy", DateTimeOffset.UtcNow,
            ActionState.CopyingToStaging, ActionState.Finalized, null));
        Assert.Equal(before, currentNotifications);
        Assert.Equal(0, obsoleteNotifications);
        Assert.Equal(50, obsolete.Count);
    }

    [Fact]
    public void PlanReviewStep_ShowsOneFolderRowForCreationAndItsFileCopies()
    {
        const string folderName = "Corelli - Geminiani - Vivaldi - Concerto Grosso";
        var vm = new PlanReviewStepViewModel();
        vm.Load(new(@"C:\Jobs\review.json", @"H:\Sync Test\Left-B", @"H:\Sync Test\Right-B",
            "TwoWay", "Checksum", 3, 2, 0, 0, 30,
            [
                new("directory", folderName, "CreateDirectory", "MissingRight", null,
                    Message: "The receiving side needs this folder.", ReviewedSourceSide: "Left", IsTwoWayDirectory: true),
                new("first", $"{folderName}/01.flac", "CopyNew", "MissingRight", 10, ReviewedSourceSide: "Left"),
                new("second", $"{folderName}/02.flac", "CopyNew", "MissingRight", 20, ReviewedSourceSide: "Left")
            ], AllowsSkip: true));

        var root = Assert.IsType<FolderTreeHeaderRowViewModel>(vm.ReviewRows[0]);
        var folder = Assert.IsType<FolderTreeHeaderRowViewModel>(
            Assert.Single(vm.ReviewRows, row => row.RelativePath == folderName));
        Assert.Equal(root.Depth + 1, folder.Depth);
        Assert.True(folder.CanExpand);
        Assert.Equal(2, folder.Summary.TotalFiles);
        Assert.Equal(2, root.Summary.TotalFiles);
        Assert.Equal("directory", folder.Action?.ActionId);
        Assert.Equal("CreateDirectory", folder.Type);
        Assert.False(folder.IsFolderMissingOnLeft);
        Assert.Equal("<not present>", folder.RightFolderPresenceText);
        Assert.Contains("Create folder on the right", folder.OperationToolTip);
        Assert.Equal("The receiving side needs this folder.", folder.StateLabel);
        Assert.Equal(2, vm.ReviewRows.OfType<FileSyncRowViewModel>().Count());
        Assert.All(vm.ReviewRows.OfType<FileSyncRowViewModel>(), file => Assert.Equal(folder.Depth + 1, file.Depth));
        Assert.Equal(3, Assert.Single(vm.ToPlanResults()).Actions.Count);

        vm.SelectedReviewRow = folder;
        Assert.Equal("Create folder on the right", vm.SelectedDetails?.PlannedActionText);
        Assert.True(vm.CollapseSelectedFolder());
        Assert.Empty(vm.ReviewRows.OfType<FileSyncRowViewModel>());
        var collapsed = Assert.IsType<FolderTreeHeaderRowViewModel>(vm.SelectedReviewRow);
        Assert.Equal("directory", collapsed.Action?.ActionId);
        Assert.True(vm.ApplyExecutionEvent(0, new(1, "directory", DateTimeOffset.UtcNow, ActionState.Approved,
            ActionState.Finalized, "Folder created.")));
        Assert.Equal(ActionState.Finalized, collapsed.ExecutionState);
        Assert.Equal("Done", collapsed.StateLabel);

        vm.TypeFilters.Single(filter => filter.Type == SyncActionType.CopyNew).IsChecked = true;
        var context = Assert.IsType<FolderTreeHeaderRowViewModel>(vm.SelectedReviewRow);
        Assert.Equal(folderName, context.RelativePath);
        Assert.Null(context.Action);
        Assert.Equal(3, vm.Actions.Count);
    }

    [Theory]
    [InlineData(".", "CreateDirectory", "MissingRight", "Left", false)]
    [InlineData("empty", "RemoveEmptyDirectory", "MissingLeft", "Left", false)]
    [InlineData("empty", "Conflict", "MissingLeft", null, true)]
    public void PlanReviewStep_RendersStandaloneDirectoryActionsAsFolders(
        string path, string kind, string reason, string? source, bool needsResolution)
    {
        var vm = new PlanReviewStepViewModel();
        vm.Load(new(@"C:\Jobs\review.json", @"C:\Left", @"D:\Right", "TwoWay", "Checksum",
            1, 0, 0, 0, 0,
            [new("folder", path, kind, reason, null, ReviewedSourceSide: source,
                NeedsResolution: needsResolution, IsTwoWayDirectory: true)]));

        Assert.Empty(vm.ReviewRows.OfType<FileSyncRowViewModel>());
        var directory = Assert.Single(vm.ReviewRows.OfType<FolderTreeHeaderRowViewModel>(), row => row.Action is not null);
        Assert.Same(Assert.Single(vm.Actions), directory.Action);
        Assert.False(directory.CanExpand);
        Assert.Equal(0, directory.Summary.TotalFiles);
        Assert.Equal(path == "." ? 0 : 1, directory.Depth);
        Assert.Equal(needsResolution ? nameof(SyncActionType.Conflict) : kind, directory.Type);
        Assert.Equal(reason == "MissingLeft", directory.IsFolderMissingOnLeft);
        Assert.Equal(reason == "MissingRight" ? "<not present>" : "empty", directory.RightFolderPresenceText);
        vm.SelectedReviewRow = directory;
        Assert.False(vm.CollapseSelectedFolder());
        Assert.False(vm.ExpandSelectedFolderAndDescendants());
    }

    [Fact]
    public void PlanReviewStep_SkipAppliesToTheSelectedFolderActionAndItsContents()
    {
        var vm = new PlanReviewStepViewModel();
        vm.Load(new(@"C:\Jobs\mirror.json", @"C:\Left", @"D:\Right",
            "OneWayLeftToRight", "Checksum", 3, 0, 0, 0, 0,
            [new("folder", "extra", "RemoveEmptyDirectory", "MissingLeft", null),
             new("child", "extra/keep.txt", "Delete", "MissingLeft", null),
             new("other", "other.txt", "Delete", "MissingLeft", null)]));

        var folder = Assert.Single(vm.ReviewRows.OfType<FolderTreeHeaderRowViewModel>(), row => row.RelativePath == "extra");
        Assert.Equal("folder", folder.Action?.ActionId);
        vm.ApplyApprovalToRows([folder], "Ignore");

        var updated = Assert.Single(vm.ReviewRows.OfType<FolderTreeHeaderRowViewModel>(), row => row.RelativePath == "extra");
        Assert.True(updated.IsSkipped);
        Assert.True(vm.Actions.Single(action => action.ActionId == "folder").IsSkipped);
        Assert.True(vm.Actions.Single(action => action.ActionId == "child").IsSkipped);
        Assert.False(vm.Actions.Single(action => action.ActionId == "other").IsSkipped);
        vm.ApplyApprovalToRows([updated], "Process");
        Assert.All(vm.Actions, action => Assert.True(action.IsIncluded));
        Assert.Equal("RemoveEmptyDirectory", vm.Actions.Single(action => action.ActionId == "folder").Type);
        Assert.Equal("Delete", vm.Actions.Single(action => action.ActionId == "child").Type);
    }

    [Fact]
    public void PlanReviewStep_TreeMode_BuildsFolderHeadersAndFileRows()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Photos", RightRoot: @"H:\Photos",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 600,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/root.jpg", "CopyNew", "MissingRight", 100),
                new PlanActionDto("act-0002", "Brugge/upload/direct.jpg", "CopyNew", "MissingRight", 200),
                new PlanActionDto("act-0003", "Brugge/upload/org/nested.jpg", "CopyNew", "MissingRight", 300)
            ]));

        var headers = vm.ReviewRows.OfType<FolderTreeHeaderRowViewModel>().ToArray();
        Assert.Contains(headers, row => row.FolderDisplayName == "Photos" && row.Depth == 0);
        Assert.Contains(headers, row => row.FolderDisplayName == "Brugge" && row.Depth == 1);
        Assert.Contains(headers, row => row.FolderDisplayName == "upload" && row.Depth == 2);
        Assert.Contains(headers, row => row.FolderDisplayName == "org" && row.Depth == 3);

        var brugesHeader = headers.Single(row => row.RelativePath == "Brugge");
        Assert.True(brugesHeader.IsFolderMissingOnRight);
        Assert.Equal("<not present>", brugesHeader.RightFolderPresenceText);
        Assert.Contains("No matching folder or files were found", brugesHeader.RightFolderHoverInfoText);
        Assert.Contains(Path.Combine("Photos", "Brugge"), brugesHeader.RightFolderHoverInfoText);
        Assert.Contains(@"Target folder: H:\Photos\Brugge", brugesHeader.RightFolderHoverInfoText);
        Assert.Contains("Target status: not present", brugesHeader.RightFolderHoverInfoText);

        var rootFile = vm.ReviewRows
            .OfType<FileSyncRowViewModel>()
            .Single(row => row.RelativePath == "Brugge/root.jpg");
        Assert.Equal("Brugge", rootFile.ContainingFolderDisplayName);
        Assert.Equal(2, rootFile.Depth);
        Assert.True(rootFile.IndentWidth > headers.Single(row => row.RelativePath == "Brugge").IndentWidth);
        Assert.Contains("Containing folder: Brugge", rootFile.HoverInfoText);
        Assert.Contains("Decision: Included", rootFile.HoverInfoText);
        Assert.Contains(@"Source: D:\Photos\Brugge\root.jpg", rootFile.HoverInfoText);
        Assert.Contains(@"Target: H:\Photos\Brugge\root.jpg", rootFile.HoverInfoText);
        Assert.Contains("Target status: not present", rootFile.HoverInfoText);
    }

    [Fact]
    public void PlanReviewStep_ListsBothConfiguredRootsForLeftOnlyFileChanges()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Pictures\!TEST! 2016 Fantastiske Billeder 2016", RightRoot: @"H:\Backup",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 2, CopyNew: 2, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 300,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/a.jpg", "CopyNew", "MissingRight", 100),
                new PlanActionDto("act-0002", "Brugge/upload/b.jpg", "CopyNew", "MissingRight", 200)
            ]));

        var root = Assert.Single(vm.ReviewRows.OfType<FolderTreeHeaderRowViewModel>(), row => row.Depth == 0);
        Assert.Equal("!TEST! 2016 Fantastiske Billeder 2016", root.LeftFolderPresenceText);
        Assert.True(root.ShowRightFolderCell);
        Assert.Equal("Backup", root.RightFolderPresenceText);
        Assert.Contains(@"D:\Pictures\!TEST! 2016 Fantastiske Billeder 2016", root.HoverInfoText);
        Assert.Contains(@"H:\Backup", root.RightFolderHoverInfoText);
    }

    [Fact]
    public void PlanReviewStep_TreeWithFilePathMode_ListsDirectFilesBeforeChildFolders()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Photos", RightRoot: @"H:\Photos",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 600,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/root.jpg", "CopyNew", "MissingRight", 100),
                new PlanActionDto("act-0002", "Brugge/upload/direct.jpg", "CopyNew", "MissingRight", 200),
                new PlanActionDto("act-0003", "Brugge/upload/org/nested.jpg", "CopyNew", "MissingRight", 300)
            ]));

        var rows = vm.ReviewRows.Select((row, index) => (row, index)).ToArray();
        int HeaderIndex(string folderName) => rows
            .Single(item => item.row is FolderTreeHeaderRowViewModel header &&
                            header.FolderDisplayName == folderName)
            .index;
        int FileIndex(string relativePath) => rows
            .Single(item => item.row is FileSyncRowViewModel file &&
                            file.RelativePath == relativePath)
            .index;

        Assert.True(HeaderIndex("Brugge") < FileIndex("Brugge/root.jpg"));
        Assert.True(FileIndex("Brugge/root.jpg") < HeaderIndex("upload"));
        Assert.True(HeaderIndex("upload") < FileIndex("Brugge/upload/direct.jpg"));
        Assert.True(FileIndex("Brugge/upload/direct.jpg") < HeaderIndex("org"));
        Assert.True(HeaderIndex("org") < FileIndex("Brugge/upload/org/nested.jpg"));
    }

    [Fact]
    public void FolderSummary_FormatsFileAndFolderCountsWithProperPluralWords()
    {
        static PlanActionReviewViewModel Action(string id, string path) =>
            new(new PlanActionDto(id, path, "CopyNew", "MissingRight", 100));

        var zero = new FolderSummary([], [], childFolderCount: 0);
        Assert.Contains("0 files", zero.ToDisplayText());
        Assert.Contains("0 folders", zero.ToDisplayText());

        var one = new FolderSummary([Action("act-0001", "one.txt")], [Action("act-0001", "one.txt")], childFolderCount: 1);
        Assert.Contains("1 file", one.ToDisplayText());
        Assert.Contains("1 folder", one.ToDisplayText());

        var twoActions = new[]
        {
            Action("act-0001", "one.txt"),
            Action("act-0002", "two.txt")
        };
        var two = new FolderSummary(twoActions, twoActions, childFolderCount: 2);
        var twoText = two.ToDisplayText();
        Assert.Contains("2 files", twoText);
        Assert.Contains("2 folders", twoText);
        Assert.True(twoText.IndexOf("2 files", StringComparison.Ordinal) < twoText.IndexOf("2 folders", StringComparison.Ordinal));
        Assert.True(twoText.IndexOf("2 folders", StringComparison.Ordinal) < twoText.IndexOf("<1 KB", StringComparison.Ordinal));
        Assert.True(twoText.IndexOf("<1 KB", StringComparison.Ordinal) < twoText.IndexOf("2 included", StringComparison.Ordinal));
    }

    [Fact]
    public void PlanReviewStep_TreeMode_CollapsesFolderRowsWithoutLosingApprovals()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Photos", RightRoot: @"H:\Photos",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 2, CopyNew: 2, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 200,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/a.jpg", "CopyNew", "MissingRight", 100),
                new PlanActionDto("act-0002", "Brugge/b.jpg", "CopyNew", "MissingRight", 100)
            ]));

        var bruges = vm.ReviewRows
            .OfType<FolderTreeHeaderRowViewModel>()
            .Single(row => row.RelativePath == "Brugge");

        bruges.ToggleExpandedCommand.Execute(null);

        Assert.DoesNotContain(vm.ReviewRows.OfType<FileSyncRowViewModel>(), row => row.RelativePath.StartsWith("Brugge/", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, vm.FilteredActions.Count);

        var approvals = vm.ToApprovalRequests();
        Assert.Equal(2, Assert.Single(approvals).Actions.Count);
    }

    [Fact]
    public void PlanReviewStep_TreeMode_CollapsesAndExpandsSelectedFolder()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Photos", RightRoot: @"H:\Photos",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 300,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/root.jpg", "CopyNew", "MissingRight", 100),
                new PlanActionDto("act-0002", "Brugge/upload/direct.jpg", "CopyNew", "MissingRight", 100),
                new PlanActionDto("act-0003", "Brugge/upload/org/nested.jpg", "CopyNew", "MissingRight", 100)
            ]));

        var upload = vm.ReviewRows
            .OfType<FolderTreeHeaderRowViewModel>()
            .Single(row => row.FolderDisplayName == "upload");

        vm.SelectedReviewRow = upload;
        Assert.True(vm.CollapseSelectedFolder());
        Assert.DoesNotContain(vm.ReviewRows.OfType<FileSyncRowViewModel>(), row => row.RelativePath == "Brugge/upload/direct.jpg");

        vm.SelectedReviewRow = vm.ReviewRows
            .OfType<FolderTreeHeaderRowViewModel>()
            .Single(row => row.FolderDisplayName == "Brugge");
        Assert.True(vm.CollapseSelectedFolder());
        Assert.DoesNotContain(vm.ReviewRows.OfType<FileSyncRowViewModel>(), row => row.RelativePath == "Brugge/root.jpg");

        Assert.True(vm.ExpandSelectedFolderAndDescendants());
        Assert.Contains(vm.ReviewRows.OfType<FileSyncRowViewModel>(), row => row.RelativePath == "Brugge/root.jpg");
        Assert.Contains(vm.ReviewRows.OfType<FileSyncRowViewModel>(), row => row.RelativePath == "Brugge/upload/direct.jpg");
        Assert.Contains(vm.ReviewRows.OfType<FileSyncRowViewModel>(), row => row.RelativePath == "Brugge/upload/org/nested.jpg");
    }

    [Fact]
    public void PlanReviewStep_SelectedFileRow_BuildsStableDecisionDetails()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Source", RightRoot: @"H:\Target",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 1_048_576,
            Actions: [new PlanActionDto("act-0001", "docs/manual.pdf", "CopyNew", "MissingRight", 1_048_576)]));

        var file = vm.ReviewRows.OfType<FileSyncRowViewModel>().Single();
        vm.SelectedReviewRow = file;

        Assert.NotNull(vm.SelectedDetails);
        Assert.Equal("manual.pdf", vm.SelectedDetails.Title);
        Assert.Equal("Included in this run", vm.SelectedDetails.DecisionText);
        Assert.Equal("Copy left to right", vm.SelectedDetails.PlannedActionText);
        Assert.Equal("Missing: right", vm.SelectedDetails.ReasonText);
        Assert.Contains(@"D:\Source", vm.SelectedDetails.SourceText);
        Assert.Equal(@"H:\Target\docs\manual.pdf (not present)", vm.SelectedDetails.TargetText);

        file.IsSkipped = true;

        Assert.Same(vm.ReviewRows.OfType<FileSyncRowViewModel>().Single(), vm.SelectedReviewRow);
        Assert.Equal("Skipped for this run", vm.SelectedDetails!.DecisionText);
        Assert.Contains("0 included action", vm.ExecutionSummary);
    }

    [Fact]
    public void PlanReviewStep_SelectedFolderRow_DoesNotDuplicateFolderLevelReviewText()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Source", RightRoot: @"H:\Target",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 1_048_576,
            Actions: [new PlanActionDto("act-0001", "docs/manual.pdf", "CopyNew", "MissingRight", 1_048_576)]));

        var folder = vm.ReviewRows.OfType<FolderTreeHeaderRowViewModel>().Single(row => row.FolderDisplayName == "docs");
        vm.SelectedReviewRow = folder;

        Assert.NotNull(vm.SelectedDetails);
        Assert.Equal("Folder-level review", vm.SelectedDetails.DecisionText);
        Assert.Equal("", vm.SelectedDetails.PlannedActionText);
        Assert.Equal("1 file · 0 folders · 1 MB · 1 included", vm.SelectedDetails.ReasonText);
    }

    [Fact]
    public void PlanReviewStep_CloseDetailsPane_DismissesDetailsWithoutClearingSelection()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Source", RightRoot: @"H:\Target",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 1_048_576,
            Actions: [new PlanActionDto("act-0001", "docs/manual.pdf", "CopyNew", "MissingRight", 1_048_576)]));

        var file = vm.ReviewRows.OfType<FileSyncRowViewModel>().Single();
        vm.SelectedReviewRow = file;

        Assert.True(vm.IsDetailsPaneVisible);

        vm.CloseDetailsPane();

        Assert.Same(file, vm.SelectedReviewRow);
        Assert.NotNull(vm.SelectedDetails);
        Assert.False(vm.IsDetailsPaneVisible);

        vm.ShowDetailsPane();

        Assert.True(vm.IsDetailsPaneVisible);
        Assert.Same(file, vm.SelectedReviewRow);
    }

    [Fact]
    public void PlanReviewStep_DifferentFileRow_ExplainsMetadataDifferences()
    {
        var vm = new PlanReviewStepViewModel();
        var leftModified = new DateTimeOffset(2025, 1, 15, 12, 30, 0, TimeSpan.Zero);
        var rightModified = new DateTimeOffset(2025, 1, 10, 8, 0, 0, TimeSpan.Zero);

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Source", RightRoot: @"H:\Target",
            SyncMode: "OneWayLeftToRight", CompareMode: "Fast",
            TotalActions: 1, CopyNew: 0, CopyOverwrite: 1, Skipped: 0,
            TotalCopyBytes: 1_048_576,
            Actions:
            [
                new PlanActionDto(
                    "act-0001",
                    "docs/manual.pdf",
                    "CopyOverwrite",
                    "NewerLeft",
                    1_048_576,
                    ExpectedDestinationSizeBytes: 1_048_576,
                    ExpectedLastModifiedUtc: leftModified,
                    ExpectedDestinationLastModifiedUtc: rightModified)
            ]));

        var file = vm.ReviewRows.OfType<FileSyncRowViewModel>().Single();
        vm.SelectedReviewRow = file;

        Assert.Contains("Modified time differs", file.Action.ReasonHoverInfoText);
        Assert.Contains("2025-01-15 12:30:00 UTC", file.Action.ReasonHoverInfoText);
        Assert.Contains("2025-01-10 08:00:00 UTC", file.Action.ReasonHoverInfoText);
        Assert.Contains("Hash: not calculated", vm.SelectedDetails!.LeftMetadataText);
        Assert.Contains("Modified: 2025-01-15 12:30:00 UTC", vm.SelectedDetails.LeftMetadataText);
        Assert.Contains("Modified: 2025-01-10 08:00:00 UTC", vm.SelectedDetails.RightMetadataText);
        Assert.Equal("Modified time differs.", vm.SelectedDetails.DifferenceText);
    }

    [Theory]
    [InlineData("OneWayRightToLeft", "Fast", false)]
    [InlineData("TwoWay", "Fast", false)]
    [InlineData("TwoWay", "Checksum", true)]
    public void PlanReviewStep_ShowsHashDifferencesOnlyForContentComparison(string mode, string comparison, bool showHashes)
    {
        var vm = new PlanReviewStepViewModel();
        var modified = new DateTimeOffset(2026, 12, 17, 8, 0, 0, TimeSpan.Zero);
        vm.Load(new PlanResultDto("p", @"D:\Left", @"E:\Right", mode, comparison, 1, 0, 1, 0, 10,
            [new("row", "test.txt", "CopyOverwrite", showHashes ? "HashDiffers" : "NewerRight", 10,
                ExpectedDestinationSizeBytes: 10, ExpectedLastModifiedUtc: modified,
                ExpectedDestinationLastModifiedUtc: modified.AddHours(-1), ReviewedSourceSide: "Right",
                ExpectedChecksum: new string('a', 64), ExpectedChecksumAlgorithm: "SHA-256",
                ExpectedDestinationChecksum: new string('b', 64), ExpectedDestinationChecksumAlgorithm: "SHA-256")]));
        var row = Assert.Single(vm.ReviewRows.OfType<FileSyncRowViewModel>());
        vm.SelectedReviewRow = row;
        Assert.Contains("Modified time differs", vm.SelectedDetails!.DifferenceText);
        Assert.Equal(showHashes, vm.SelectedDetails.DifferenceText.Contains("Hash differs", StringComparison.Ordinal));
        Assert.Equal(showHashes, row.Action.ReasonHoverInfoText.Contains("Hash differs", StringComparison.Ordinal));
    }

    [Fact]
    public void PlanReviewStep_Load_ZeroActionPlan_AllowsAdvanceWithoutApproval()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 0, CopyNew: 0, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 0,
            Actions: []));

        Assert.True(vm.HasPlan);
        Assert.False(vm.HasActions);
        Assert.True(vm.HasNoActions);
        Assert.True(vm.CanAdvance);
        Assert.Equal("No changes found.", vm.ReviewStatusText);
        Assert.Contains("nothing to change", vm.ReviewGuidanceText);
    }

    [Fact]
    public void PlanReviewStep_Load_SurfacesSuspiciousBatchWarning()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 50, CopyNew: 50, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 5000,
            Actions: Enumerable.Range(1, 50)
                .Select(i => new PlanActionDto(
                    $"act-{i:0000}",
                    $"photos/photo-{i:0000}.jpg",
                    "CopyNew",
                    "MissingRight",
                    100))
                .ToArray()));

        Assert.True(vm.HasSafetyWarning);
        Assert.Contains("SUSPICIOUS_NEW_EXTENSION_WAVE", vm.SafetyWarningText);
    }

    [Fact]
    public void PlanReviewStep_ConfigurePlanSafety_UsesConfiguredThreshold()
    {
        var vm = new PlanReviewStepViewModel();

        vm.ConfigurePlanSafety(new PlanSafetyGuardOptions
        {
            MinimumActionCountForNewExtensionWave = 100
        });
        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 50, CopyNew: 50, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 5000,
            Actions: Enumerable.Range(1, 50)
                .Select(i => new PlanActionDto(
                    $"act-{i:0000}",
                    $"photos/photo-{i:0000}.jpg",
                    "CopyNew",
                    "MissingRight",
                    100))
                .ToArray()));

        Assert.False(vm.HasSafetyWarning);
        Assert.Null(vm.SafetyWarningText);
    }

    [Fact]
    public void PlanReviewStep_LoadCombined_UsesPathsForGenericPairWarningLabels()
    {
        var vm = new PlanReviewStepViewModel();
        var suspicious = new PlanResultDto(
            PlanPath: "p1", LeftRoot: @"D:\Photos", RightRoot: @"H:\Photos",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 50, CopyNew: 50, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 5000,
            Actions: Enumerable.Range(1, 50)
                .Select(i => new PlanActionDto(
                    $"act-{i:0000}",
                    $"photos/photo-{i:0000}.jpg",
                    "CopyNew",
                    "MissingRight",
                    100))
                .ToArray());
        var quiet = new PlanResultDto(
            PlanPath: "p2", LeftRoot: @"D:\Docs", RightRoot: @"H:\Docs",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 100,
            Actions: [new PlanActionDto("act-quiet", "docs/readme.txt", "CopyNew", "MissingRight", 100)]);

        vm.LoadCombined(
        [
            SyncPlanReviewSource.FromPair(0, new WizardPair
            {
                Id = "pair-1",
                DisplayName = "Pair 1",
                LeftPath = @"D:\Photos",
                RightPath = @"H:\Photos"
            }, suspicious),
            SyncPlanReviewSource.FromPair(1, new WizardPair
            {
                Id = "docs",
                DisplayName = "Documents",
                LeftPath = @"D:\Docs",
                RightPath = @"H:\Docs"
            }, quiet)
        ]);

        Assert.True(vm.HasSafetyWarning);
        Assert.Contains(@"D:\Photos -> H:\Photos", vm.SafetyWarningText);
        Assert.DoesNotContain("Pair 1:", vm.SafetyWarningText);
    }

    [Fact]
    public void PlanActionReview_OperationButtons_UpdatePersistedApproval()
    {
        var row = new PlanActionReviewViewModel(
            new PlanActionDto("act-0001", "photos/a.bin", "CopyNew", "MissingRight", 100));

        Assert.True(row.IsIncluded);
        Assert.False(row.IsSkipped);
        Assert.Equal("Process", row.Approval);
        Assert.True(row.LeftFileExists);
        Assert.False(row.RightFileExists);
        Assert.Equal("a.bin", row.LeftFileName);
        Assert.Equal("", row.RightFileName);
        Assert.Equal("photos", row.LeftDetail);
        Assert.Equal("<not present>", row.RightDetail);
        Assert.Equal("photos - <1 KB", row.LeftSubtext);
        Assert.Equal("<not present>", row.RightSubtext);
        Assert.Equal("BIN", row.FileKindLabel);
        Assert.Equal("->", row.OperationGlyph);
        Assert.Equal("Missing: right", row.ReasonLabel);
        Assert.Contains("exists on the left/source side", row.ReasonHoverInfoText);
        Assert.Contains("No matching item was found on the right/destination side", row.ReasonHoverInfoText);
        Assert.Contains("Planned action: Copy left to right.", row.ReasonHoverInfoText);

        row.IsSkipped = true;

        Assert.False(row.IsIncluded);
        Assert.True(row.IsSkipped);
        Assert.Equal("Ignore", row.Approval);

        row.IsIncluded = true;

        Assert.True(row.IsIncluded);
        Assert.False(row.IsSkipped);
        Assert.Equal("Process", row.Approval);
    }

    [Fact]
    public void PlanActionReview_SkippedDiagnosticExtra_ShowsMissingLeftSide()
    {
        var row = new PlanActionReviewViewModel(
            new PlanActionDto("act-0001", "orphan.txt", "Skip", "MissingLeft", 100, "Ignore"));

        Assert.False(row.LeftFileExists);
        Assert.True(row.RightFileExists);
        Assert.Equal("", row.LeftFileName);
        Assert.Equal("orphan.txt", row.RightFileName);
        Assert.Equal("<not present>", row.LeftDetail);
        Assert.Equal("", row.RightDetail);
        Assert.Equal("<not present>", row.LeftSubtext);
        Assert.Equal("<1 KB", row.RightSubtext);
        Assert.Equal("TXT", row.FileKindLabel);
        Assert.Equal("—", row.OperationGlyph);
        Assert.Equal("Skip", row.OperationLabel);
        Assert.Equal("Missing: left", row.ReasonLabel);
        Assert.Contains("This item is skipped", row.ReasonHoverInfoText);
    }

    [Fact]
    public void PlanActionReview_NameConflict_ShowsIgnoredSafetyReason()
    {
        var row = new PlanActionReviewViewModel(
            new PlanActionDto(
                "act-0001",
                "photos/Photo.jpg",
                "Skip",
                "NameConflict",
                100,
                "Ignore",
                Message: ManifestNameConflictClassifier.MessageForSide("left")));

        Assert.True(row.IsSkipped);
        Assert.True(row.LeftFileExists);
        Assert.False(row.RightFileExists);
        Assert.Equal("Name conflict", row.ReasonLabel);
        Assert.Contains("differs only by letter case", row.ReasonHoverInfoText);
        Assert.Contains("Windows-style destinations", row.ReasonHoverInfoText);
        Assert.Contains("Resolve the name conflict", row.ReasonHoverInfoText);
    }

    [Fact]
    public void PlanActionReview_FormatsLargeSizesOnOwningSide()
    {
        var row = new PlanActionReviewViewModel(
            new PlanActionDto(
                "act-0001",
                "docs/manual.pdf",
                "CopyOverwrite",
                "NewerLeft",
                ExpectedSizeBytes: 15_728_640,
                ExpectedDestinationSizeBytes: 10_485_760));

        Assert.Equal("docs - 15 MB", row.LeftSubtext);
        Assert.Equal("docs - 10 MB", row.RightSubtext);
        Assert.Equal("Newer: left", row.ReasonLabel);
        Assert.Contains("exists on both sides", row.ReasonHoverInfoText);
        Assert.Contains("left/source side has the newer modified timestamp", row.ReasonHoverInfoText);
    }

    [Fact]
    public void PlanReviewStep_CombinesTypeCheckboxesWithTextAndReasonAndClearsAllFilters()
    {
        var vm = new PlanReviewStepViewModel();
        Assert.Equal(
            ["Copy new", "Overwrite", "Conflict", "Remove file", "Create folder", "Remove folder", "Skip"],
            vm.TypeFilters.Select(f => f.Label).ToArray());
        Assert.All(vm.TypeFilters, filter => Assert.False(string.IsNullOrWhiteSpace(filter.Description)));

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 3, CopyNew: 1, CopyOverwrite: 1, Skipped: 1,
            TotalCopyBytes: 12345,
            Actions:
            [
                new PlanActionDto("act-0001", "photos/a.bin", "CopyNew", "MissingRight", 100, "Process"),
                new PlanActionDto("act-0002", "docs/b.bin", "CopyOverwrite", "NewerLeft", 12245, "Ignore"),
                new PlanActionDto("act-0003", "photos/c.bin", "Delete", "MissingLeft", null, "Process")
            ]));

        vm.FilterText = "docs";
        Assert.Equal("act-0002", Assert.Single(vm.FilteredActions).ActionId);
        Assert.Equal(3, vm.ReviewRows.Count);
        Assert.IsType<FolderTreeHeaderRowViewModel>(vm.ReviewRows[0]);
        Assert.IsType<FolderTreeHeaderRowViewModel>(vm.ReviewRows[1]);
        Assert.IsType<FileSyncRowViewModel>(vm.ReviewRows[2]);

        vm.TypeFilters.Single(filter => filter.Type == SyncActionType.CopyNew).IsChecked = true;
        Assert.Empty(vm.FilteredActions);
        vm.TypeFilters.Single(filter => filter.Type == SyncActionType.Skip).IsChecked = true;
        Assert.Equal("act-0002", Assert.Single(vm.FilteredActions).ActionId);

        vm.FilterText = null;
        Assert.Equal(["act-0001", "act-0002"], vm.FilteredActions.Select(action => action.ActionId).ToArray());

        vm.ReasonFilter = "Newer: left";
        vm.FilterText = "docs";
        var skipped = Assert.Single(vm.FilteredActions);

        vm.ClearFiltersCommand.Execute(null);
        Assert.Null(vm.FilterText);
        Assert.Equal("All reasons", vm.ReasonFilter);
        Assert.All(vm.TypeFilters, filter => Assert.False(filter.IsChecked));
        Assert.Equal(3, vm.FilteredActions.Count);
        Assert.True(skipped.IsSkipped);
        Assert.DoesNotContain("Verify=", vm.Summary);
    }

    [Fact]
    public void PlanReviewStep_Load_ProjectsDistinctReasonFilterOptionsInStableOrder()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 4, CopyNew: 2, CopyOverwrite: 1, Skipped: 1,
            TotalCopyBytes: 300,
            Actions:
            [
                new PlanActionDto("act-0001", "photos/a.bin", "CopyNew", "MissingRight", 100),
                new PlanActionDto("act-0002", "docs/b.bin", "CopyOverwrite", "NewerLeft", 100),
                new PlanActionDto("act-0003", "orphan.txt", "Skip", "MissingLeft", 0, "Ignore"),
                new PlanActionDto("act-0004", "photos/c.bin", "CopyNew", "missingright", 100)
            ]));

        var reasons = new[] { "All reasons", "Missing: left", "Missing: right", "Newer: left" };
        Assert.Equal(reasons, vm.ReasonFilters.ToArray());
        vm.FilterText = "docs";
        Assert.Single(vm.FilteredActions);
        Assert.Equal(reasons, vm.ReasonFilters.ToArray());
    }

    [Fact]
    public void PlanReviewStep_FiltersTwoWayActionsByTheirDisplayedReasons()
    {
        var vm = new PlanReviewStepViewModel();
        const string leftChanged = "Only the left side changed.";
        const string rightChanged = "Only the right side changed.";
        vm.Load(new("plan", "L", "R", "TwoWay", "Checksum", 2, 0, 2, 0, 2,
            [new("left", "a.txt", "CopyOverwrite", "HashDiffers", 1, Message: leftChanged, ReviewedSourceSide: "Left"),
             new("right", "b.txt", "CopyOverwrite", "HashDiffers", 1, Message: rightChanged, ReviewedSourceSide: "Right")]));

        Assert.Equal(["All reasons", leftChanged, rightChanged], vm.ReasonFilters.ToArray());
        vm.ReasonFilter = rightChanged;
        Assert.Equal("right", Assert.Single(vm.FilteredActions).ActionId);
    }

    [Fact]
    public void PlanReviewStep_FilterRebuild_PreservesSelectedVisibleFileRow()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Source", RightRoot: @"H:\Target",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 2, CopyNew: 1, CopyOverwrite: 1, Skipped: 0,
            TotalCopyBytes: 200,
            Actions:
            [
                new PlanActionDto("act-0001", "photos/a.bin", "CopyNew", "MissingRight", 100),
                new PlanActionDto("act-0002", "docs/b.bin", "CopyOverwrite", "NewerLeft", 100)
            ]));
        vm.SelectedReviewRow = vm.ReviewRows
            .OfType<FileSyncRowViewModel>()
            .Single(row => row.RelativePath == "docs/b.bin");

        vm.FilterText = "docs";

        var selected = Assert.IsType<FileSyncRowViewModel>(vm.SelectedReviewRow);
        Assert.Equal("docs/b.bin", selected.RelativePath);
        Assert.Equal("act-0002", selected.Action!.ActionId);
        Assert.Equal("b.bin", vm.SelectedDetails!.Title);
    }

    [Fact]
    public void PlanReviewStep_CollapsedFolder_RemainsCollapsedAfterApprovalRefresh()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Photos", RightRoot: @"H:\Photos",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 2, CopyNew: 2, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 200,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/root.jpg", "CopyNew", "MissingRight", 100),
                new PlanActionDto("act-0002", "Brugge/upload/direct.jpg", "CopyNew", "MissingRight", 100)
            ]));

        var bruges = vm.ReviewRows
            .OfType<FolderTreeHeaderRowViewModel>()
            .Single(row => row.RelativePath == "Brugge");
        bruges.ToggleExpandedCommand.Execute(null);

        vm.Actions.Single(action => action.ActionId == "act-0001").Approval = "Ignore";

        var rebuiltBruges = vm.ReviewRows
            .OfType<FolderTreeHeaderRowViewModel>()
            .Single(row => row.RelativePath == "Brugge");
        Assert.False(rebuiltBruges.IsExpanded);
        Assert.DoesNotContain(
            vm.ReviewRows.OfType<FileSyncRowViewModel>(),
            row => row.RelativePath.StartsWith("Brugge/", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, rebuiltBruges.Summary.SkippedFiles);
    }

    [Fact]
    public void PlanReviewStep_SkipFilterUpdatesWhenTheActionDecisionChanges()
    {
        var vm = new PlanReviewStepViewModel();
        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 2, CopyNew: 1, CopyOverwrite: 1, Skipped: 0,
            TotalCopyBytes: 12345,
            Actions:
            [
                new PlanActionDto("act-0001", "photos/a.bin", "CopyNew", "MissingRight", 100, "Process"),
                new PlanActionDto("act-0002", "docs/b.bin", "CopyOverwrite", "NewerLeft", 12245, "Process")
            ]));

        vm.TypeFilters.Single(filter => filter.Type == SyncActionType.Skip).IsChecked = true;
        Assert.Empty(vm.FilteredActions);

        var action = vm.Actions.Single(item => item.ActionId == "act-0002");
        action.IsSkipped = true;
        Assert.Same(action, Assert.Single(vm.FilteredActions));
        Assert.Contains("Showing 1", vm.Statistics);

        action.IsIncluded = true;
        Assert.Empty(vm.FilteredActions);
    }

    [Fact]
    public void FolderPairsStep_IsReady_RequiresBothPaths()
    {
        var vm = new FolderPairsStepViewModel();
        Assert.False(vm.IsReady);
        vm.LeftPath = "L";
        Assert.False(vm.IsReady);
        vm.RightPath = "R";
        Assert.True(vm.IsReady);
        Assert.Equal(DeletePolicy.Delete, Assert.IsType<WizardPair>(vm.ToPair()).DeletePolicy);
    }

    [Fact]
    public void FolderPairsStep_ToPair_TrimsOuterWhitespaceFromManualPaths()
    {
        var vm = new FolderPairsStepViewModel
        {
            LeftPath = "\tC:\\Source Folder  ",
            RightPath = "  D:\\Target Folder\t"
        };

        var pair = Assert.IsType<WizardPair>(vm.ToPair());

        Assert.Equal(@"C:\Source Folder", pair.LeftPath);
        Assert.Equal(@"D:\Target Folder", pair.RightPath);
    }

    [Fact]
    public void FolderPairsStep_WhitespaceOnlyPath_IsNotReady()
    {
        var vm = new FolderPairsStepViewModel
        {
            LeftPath = "\t  ",
            RightPath = @"D:\Target"
        };

        Assert.False(vm.IsReady);
        Assert.Null(vm.ToPair());
    }

    [Fact]
    public void FolderPairsStep_ApplyProfilePair_PopulatesFields()
    {
        var vm = new FolderPairsStepViewModel();
        var summary = new ProfileSummaryDto("backup", "p", "p1", "Backup", 1);
        var pair = new FolderPairDto(
            "pair-1", "First", true,
            @"D:\Photos", @"H:\Backup\Photos",
            null, null,
            "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
            "Ignore", "LeaveUnresolved");
        vm.ApplyProfilePair(summary, pair);

        Assert.Equal(@"D:\Photos", vm.LeftPath);
        Assert.Equal(@"H:\Backup\Photos", vm.RightPath);
        Assert.Equal(SyncMode.OneWayLeftToRight, vm.SyncMode);
        Assert.Equal(CompareMode.Checksum, vm.CompareMode);
        Assert.NotNull(vm.SelectedProfile);
        Assert.Equal(DeletePolicy.Delete, Assert.IsType<WizardPair>(vm.ToPair()).DeletePolicy);
    }

    [Fact]
    public void FolderPairsStep_ApplyProfilePair_TrimsOuterWhitespaceFromProfilePaths()
    {
        var vm = new FolderPairsStepViewModel();
        var summary = new ProfileSummaryDto("backup", "p", "p1", "Backup", 1);
        var pair = new FolderPairDto(
            "pair-1", "First", true,
            "  D:\\Photos\t", "\tH:\\Backup\\Photos  ",
            null, null,
            "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
            "Ignore", "LeaveUnresolved");

        vm.ApplyProfilePair(summary, pair);

        Assert.Equal(@"D:\Photos", vm.LeftPath);
        Assert.Equal(@"H:\Backup\Photos", vm.RightPath);
        Assert.Equal(@"D:\Photos", Assert.Single(vm.JobPairs).LeftPath);
    }

    [Fact]
    public async Task FolderPairsStep_PickRightParent_UsesLeftFolderNameAsNewDestination()
    {
        var picker = new FakeFolderPicker(@"D:\Backups");
        var vm = new FolderPairsStepViewModel(picker)
        {
            LeftPath = @"C:\Photos\Holiday 2026"
        };

        await vm.PickRightParentAsync();

        Assert.Equal(@"D:\Backups\Holiday 2026", vm.RightPath);
        Assert.Equal("Pick the parent folder where the RIGHT destination folder should be created", picker.LastTitle);
    }

    [Fact]
    public async Task FolderPairsStep_PickRightParent_TrimsPickedParentAndLeftPath()
    {
        var picker = new FakeFolderPicker("\tD:\\Backups  ");
        var vm = new FolderPairsStepViewModel(picker)
        {
            LeftPath = "  C:\\Photos\\Holiday 2026\t"
        };

        await vm.PickRightParentAsync();

        Assert.Equal(@"D:\Backups\Holiday 2026", vm.RightPath);
    }

    private static WizardTaskDto RunPreparationTask(
        string taskId,
        string status,
        DateTimeOffset now,
        WizardTaskProgressDto progress,
        RunPreparationProgressDto? runPreparationProgress,
        RunPreparationSnapshotDto? preparationSnapshot) =>
        new(
            taskId,
            "RunPreparation",
            status,
            CreatedAt: now,
            StartedAt: now,
            CompletedAt: status is "Succeeded" or "Failed" or "Cancelled" ? now : null,
            progress,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            RunPreparationResult: null,
            PreparationSnapshot: preparationSnapshot,
            RunPreparationProgress: runPreparationProgress);

    private static async Task WaitForAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        while (!condition())
        {
            linked.Token.ThrowIfCancellationRequested();
            await Task.Delay(10, linked.Token);
        }
    }

    // Provides a controllable folder picker so the test can exercise its caller in isolation.
    private sealed class FakeFolderPicker(string? pickedPath) : IFolderPicker
    {
        public string? LastTitle { get; private set; }

        public Task<string?> PickFolderAsync(string? title = null, string? initialPath = null)
        {
            LastTitle = title;
            return Task.FromResult(pickedPath);
        }
    }
}
