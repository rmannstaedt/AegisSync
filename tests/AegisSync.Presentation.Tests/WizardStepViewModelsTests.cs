namespace AegisSync.Presentation.Tests;

public sealed class WizardStepViewModelsTests
{
    [Fact]
    public void PreparationProgressScope_Project_AddsCompletedAndCurrentScanWork()
    {
        var scope = new PreparationProgressScope(DateTimeOffset.UtcNow);
        scope.CompleteScan(new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "Scan",
            Status: "Succeeded",
            CreatedAt: DateTimeOffset.UtcNow,
            StartedAt: DateTimeOffset.UtcNow,
            CompletedAt: DateTimeOffset.UtcNow,
            Progress: new WizardTaskProgressDto(
                "Scan complete.",
                FilesProcessed: 1,
                ErrorCount: 0,
                BytesProcessed: 1024,
                CurrentPath: null,
                TotalBytesExpected: 1024,
                TotalFilesExpected: 1),
            ScanResult: new ScanResultDto("one.manifest.jsonl", 1, 0, 1024),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null));

        var projected = scope.Project(new WizardTaskDto(
            TaskId: "scan-2",
            Kind: "Scan",
            Status: "Running",
            CreatedAt: DateTimeOffset.UtcNow,
            StartedAt: DateTimeOffset.UtcNow,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning...",
                FilesProcessed: 1,
                ErrorCount: 0,
                BytesProcessed: 512,
                CurrentPath: "two.bin",
                TotalBytesExpected: 2048,
                TotalFilesExpected: 2),
            ScanResult: null,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null));

        Assert.Equal(2, projected.FilesProcessed);
        Assert.Equal(1536, projected.BytesProcessed);
        Assert.Equal(3072, projected.TotalBytesExpected);
        Assert.Equal(3, projected.TotalFilesExpected);
    }

    [Fact]
    public void PreparationProgressScope_Project_AddsOtherActiveScanWork()
    {
        var scope = new PreparationProgressScope(DateTimeOffset.UtcNow);
        var leftTask = new WizardTaskDto(
            TaskId: "scan-left",
            Kind: "Scan",
            Status: "Running",
            CreatedAt: DateTimeOffset.UtcNow,
            StartedAt: DateTimeOffset.UtcNow,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning left side...",
                FilesProcessed: 10,
                ErrorCount: 0,
                BytesProcessed: 4_000,
                CurrentPath: "left.bin",
                TotalBytesExpected: 10_000,
                TotalFilesExpected: 20),
            ScanResult: null,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);
        var rightTask = new WizardTaskDto(
            TaskId: "scan-right",
            Kind: "Scan",
            Status: "Running",
            CreatedAt: DateTimeOffset.UtcNow,
            StartedAt: DateTimeOffset.UtcNow,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning right side...",
                FilesProcessed: 5,
                ErrorCount: 0,
                BytesProcessed: 3_000,
                CurrentPath: "right.bin",
                TotalBytesExpected: 10_000,
                TotalFilesExpected: 20),
            ScanResult: null,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        scope.UpdateScan(leftTask);
        var projected = scope.Project(rightTask);

        Assert.Equal(15, projected.FilesProcessed);
        Assert.Equal(7_000, projected.BytesProcessed);
        Assert.Equal(20_000, projected.TotalBytesExpected);
        Assert.Equal(40, projected.TotalFilesExpected);
    }

    [Fact]
    public void PreparationProgressScope_Project_UsesWholeJobEstimateWhenProvided()
    {
        var scope = new PreparationProgressScope(
            DateTimeOffset.UtcNow,
            totalFilesExpected: 207,
            totalBytesExpected: 15_032_164_426);
        scope.CompleteScan(new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "Scan",
            Status: "Succeeded",
            CreatedAt: DateTimeOffset.UtcNow,
            StartedAt: DateTimeOffset.UtcNow,
            CompletedAt: DateTimeOffset.UtcNow,
            Progress: new WizardTaskProgressDto(
                "Scan complete.",
                FilesProcessed: 2,
                ErrorCount: 0,
                BytesProcessed: 13_877_258_365,
                CurrentPath: null,
                TotalBytesExpected: 13_877_258_365,
                TotalFilesExpected: 2),
            ScanResult: new ScanResultDto("large.manifest.jsonl", 2, 0, 13_877_258_365),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null));

        var projected = scope.Project(new WizardTaskDto(
            TaskId: "scan-2",
            Kind: "Scan",
            Status: "Running",
            CreatedAt: DateTimeOffset.UtcNow,
            StartedAt: DateTimeOffset.UtcNow,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning...",
                FilesProcessed: 3,
                ErrorCount: 0,
                BytesProcessed: 20_707_000,
                CurrentPath: "photos/a.jpg",
                TotalBytesExpected: 1_154_906_061,
                TotalFilesExpected: 205),
            ScanResult: null,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null));

        Assert.Equal(5, projected.FilesProcessed);
        Assert.Equal(13_897_965_365, projected.BytesProcessed);
        Assert.Equal(15_032_164_426, projected.TotalBytesExpected);
        Assert.Equal(207, projected.TotalFilesExpected);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_ShowsEtaWhenDiscoveredBytesRemain()
    {
        var vm = new CompareStepViewModel(new FakeMasterControlClient());
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "Scan",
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
            ScanResult: null,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeRecordScanProgressSample(
            vm,
            task,
            task.Progress with { BytesProcessed = 10 * 1024 * 1024 },
            startedAt,
            DateTimeOffset.UtcNow - TimeSpan.FromSeconds(2));
        InvokeUpdateFromTask(vm, task, "Scanning right side...");

        Assert.Contains("Scan speed:", vm.ActivitySummaryText);
        Assert.DoesNotContain("ETA for discovered scan work", vm.ActivitySummaryText);
        Assert.StartsWith("Read:", vm.StatusMessage);
        Assert.Contains($"{Environment.NewLine}Errors: 0", vm.StatusMessage);
        Assert.Contains($"{Environment.NewLine}ETA: ~", vm.StatusMessage);
        Assert.DoesNotContain("files finished", vm.StatusMessage);
        Assert.Null(vm.CurrentItemText);
        Assert.Null(vm.CurrentItemProgressText);
        Assert.DoesNotContain("The discovered total comes from", vm.ActivitySummaryText);
        Assert.DoesNotContain("ETA for discovered scan work: estimating", vm.ActivitySummaryText);
        Assert.DoesNotContain("Read/hash work completed", vm.ActivitySummaryText);
        Assert.DoesNotContain("Read/hash progress", vm.ActivitySummaryText);
        Assert.DoesNotContain("No scan errors so far", vm.ActivitySummaryText);
        Assert.False(vm.IsLiveProgressIndeterminate);
        Assert.True(vm.LiveProgressValue > 0);
        Assert.False(vm.ShowScanWorkloadGrowthHint);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_SpeedUsesRecentDeltaNotStartupAverage()
    {
        var vm = new CompareStepViewModel(new FakeMasterControlClient());
        var startedAt = DateTimeOffset.Parse("2026-06-03T12:00:00Z");
        var firstSampleAt = startedAt + TimeSpan.FromSeconds(10);
        var secondSampleAt = firstSampleAt + TimeSpan.FromSeconds(2);
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "Scan",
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
                CurrentItemBytesProcessed: 100 * 1024 * 1024,
                CurrentItemTotalBytes: 500 * 1024 * 1024,
                TotalBytesExpected: 1_000 * 1024 * 1024,
                TotalFilesExpected: 2),
            ScanResult: null,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        var firstSpeed = InvokeRecordScanProgressSample(vm, task, task.Progress, startedAt, firstSampleAt);
        var secondProgress = task.Progress with { BytesProcessed = 300 * 1024 * 1024 };
        var secondSpeed = InvokeRecordScanProgressSample(vm, task, secondProgress, startedAt, secondSampleAt);

        Assert.Null(firstSpeed);
        Assert.Equal(100 * 1024 * 1024, secondSpeed!.Value, precision: 0);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_SpeedDoesNotRampFromOldSlowSamples()
    {
        var vm = new CompareStepViewModel(new FakeMasterControlClient());
        var startedAt = DateTimeOffset.Parse("2026-06-03T12:00:00Z");
        var firstSampleAt = startedAt + TimeSpan.FromSeconds(10);
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "Scan",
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
                CurrentItemBytesProcessed: 100 * 1024 * 1024,
                CurrentItemTotalBytes: 2_000 * 1024 * 1024,
                TotalBytesExpected: 4_000L * 1024 * 1024,
                TotalFilesExpected: 2),
            ScanResult: null,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        _ = InvokeRecordScanProgressSample(vm, task, task.Progress, startedAt, firstSampleAt);
        _ = InvokeRecordScanProgressSample(
            vm,
            task,
            task.Progress with { BytesProcessed = 500 * 1024 * 1024 },
            startedAt,
            firstSampleAt + TimeSpan.FromSeconds(2));
        var recoveredSpeed = InvokeRecordScanProgressSample(
            vm,
            task,
            task.Progress with { BytesProcessed = 1_300 * 1024 * 1024 },
            startedAt,
            firstSampleAt + TimeSpan.FromSeconds(4));

        Assert.Equal(400 * 1024 * 1024, recoveredSpeed!.Value, precision: 0);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_WithKnownTotalUsesIndeterminateUntilRecentSample()
    {
        var vm = new CompareStepViewModel(new FakeMasterControlClient()) { IsRunning = true };
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "Scan",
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
            ScanResult: null,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeUpdateFromTask(vm, task, "Scanning files...");

        Assert.True(vm.IsLiveProgressIndeterminate);
        Assert.Equal(0, vm.LiveProgressValue);
        Assert.True(vm.ShowLiveProgressDetails);
        Assert.StartsWith("Read:", vm.StatusMessage);

        InvokeRecordScanProgressSample(
            vm,
            task,
            task.Progress,
            startedAt,
            DateTimeOffset.UtcNow - TimeSpan.FromSeconds(2));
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
        var vm = new CompareStepViewModel(new FakeMasterControlClient()) { IsRunning = true };
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "Scan",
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
            ScanResult: null,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeUpdateFromTask(vm, task, "Scanning files...");

        Assert.True(vm.IsLiveProgressIndeterminate);
        Assert.Equal(0, vm.LiveProgressValue);
        Assert.StartsWith("Read:", vm.StatusMessage);
        Assert.Null(vm.CurrentItemText);

        InvokeRecordScanProgressSample(
            vm,
            task,
            task.Progress,
            startedAt,
            DateTimeOffset.UtcNow - TimeSpan.FromSeconds(2));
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
        var vm = new CompareStepViewModel(new FakeMasterControlClient())
        {
            IsRunning = true,
            StatusMessage = "Scanning files..."
        };
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        SetPrivateField(vm, "_lastProgressRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(1));
        SetPrivateField(vm, "_lastTextRenderAt", DateTimeOffset.UtcNow);
        var firstTask = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "Scan",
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
            ScanResult: null,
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

        InvokeRecordScanProgressSample(
            vm,
            secondTask,
            secondTask.Progress with
            {
                BytesProcessed = 10 * 1024 * 1024,
                CurrentItemBytesProcessed = 10 * 1024 * 1024
            },
            startedAt,
            DateTimeOffset.UtcNow - TimeSpan.FromSeconds(2));
        SetPrivateField(vm, "_lastProgressRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(1));
        SetPrivateField(vm, "_lastTextRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(3));
        InvokeUpdateFromTask(vm, secondTask, "Scanning files...");

        Assert.True(vm.ShowLiveProgressDetails);
        Assert.InRange(vm.LiveProgressValue, 0.1, 1.0);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_RetainsVisibleFrameWhenSiblingScanUpdateIsIncomplete()
    {
        var vm = new CompareStepViewModel(new FakeMasterControlClient()) { IsRunning = true };
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var stableTask = new WizardTaskDto(
            TaskId: "scan-left",
            Kind: "Scan",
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
            ScanResult: null,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeUpdateFromTask(vm, stableTask, "Scanning files...");

        var status = vm.StatusMessage;
        var currentItem = vm.CurrentItemText;
        var progressValue = vm.LiveProgressValue;
        Assert.True(vm.ShowLiveProgressDetails);
        Assert.StartsWith("Read:", status);

        SetPrivateField(vm, "_lastProgressRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(1));
        SetPrivateField(vm, "_lastTextRenderAt", DateTimeOffset.UtcNow - TimeSpan.FromSeconds(3));
        var incompleteSiblingTask = new WizardTaskDto(
            TaskId: "scan-right",
            Kind: "Scan",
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
            ScanResult: null,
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
    public void CompareStep_LiveScanProgress_RemainsVisibleAfterProgressFrameWhenStatusChanges()
    {
        var vm = new CompareStepViewModel(new FakeMasterControlClient()) { IsRunning = true };
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "Scan",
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
            ScanResult: null,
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
        var vm = new CompareStepViewModel(new FakeMasterControlClient())
        {
            IsRunning = true,
            StatusMessage = "Scanning right side...",
            LiveProgressValue = 67,
            ActivitySummaryText = "Scan speed: 3.35 GB/s recent average"
        };

        Assert.False(vm.IsLiveProgressIndeterminate);
        Assert.False(vm.ShowLiveProgressDetails);
    }

    [Fact]
    public void CompareStep_LiveScanProgress_ShowsDetailsForIndeterminateBridge()
    {
        var vm = new CompareStepViewModel(new FakeMasterControlClient())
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
        var vm = new CompareStepViewModel(new FakeMasterControlClient()) { IsRunning = true };
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "Scan",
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
            ScanResult: null,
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
        var vm = new CompareStepViewModel(new FakeMasterControlClient());
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "Scan",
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
            ScanResult: null,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeUpdateFromTask(vm, task, "Scanning files...");

        Assert.Contains("Read: 12 GB", vm.StatusMessage);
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
        var vm = new CompareStepViewModel(new FakeMasterControlClient());
        var startedAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(10);
        var task = new WizardTaskDto(
            TaskId: "scan-1",
            Kind: "Scan",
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
            ScanResult: null,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);

        InvokeUpdateFromTask(vm, task, "Scanning left side...");

        Assert.StartsWith("Read:", vm.StatusMessage);
        Assert.True(vm.ShowScanWorkloadGrowthHint);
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

    private static double? InvokeRecordScanProgressSample(
        CompareStepViewModel vm,
        WizardTaskDto task,
        WizardTaskProgressDto progress,
        DateTimeOffset startedAt,
        DateTimeOffset now)
    {
        var method = typeof(CompareStepViewModel).GetMethod(
            "RecordScanProgressSample",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        return (double?)method.Invoke(vm, [task, progress, startedAt, now]);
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
        var client = new FakeMasterControlClient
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
        var client = new FakeMasterControlClient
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
    public async Task CompareStep_Run_EmptyDestinationReusesSourceSizeScanForPlan()
    {
        var client = new FakeMasterControlClient
        {
            ScanResultFactory = request => request.Folder == @"C:\R"
                ? new ScanResultDto("scratch/right-empty.manifest.jsonl", 0, 0, 0)
                : new ScanResultDto("scratch/left-size.manifest.jsonl", 1, 0, 10),
            PlanResultFactory = req => new PlanResultDto(
                PlanPath: "/tmp/out.plan.json",
                LeftRoot: "L", RightRoot: "R",
                SyncMode: req.SyncMode, CompareMode: req.CompareMode,
                TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
                TotalCopyBytes: 10,
                Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "OnlyInLeft", 10)])
        };
        var vm = new CompareStepViewModel(client);
        await vm.RunAsync(new WizardPair
        {
            LeftPath = @"C:\L", RightPath = @"C:\R",
            SyncMode = SyncMode.OneWayLeftToRight, CompareMode = CompareMode.Checksum
        });

        Assert.Equal(2, client.ScanCalls.Count);
        Assert.False(client.ScanCalls[0].Hash);
        Assert.Equal(@"C:\R", client.ScanCalls[0].Folder);
        Assert.True(client.ScanCalls[0].AllowMissingAsEmpty);
        Assert.False(client.ScanCalls[1].Hash);
        Assert.Equal(@"C:\L", client.ScanCalls[1].Folder);
        Assert.False(client.ScanCalls[1].AllowMissingAsEmpty);
        Assert.Single(client.PlanCalls);
        Assert.Equal("scratch/left-size.manifest.jsonl", client.PlanCalls[0].LeftManifestPath);
        Assert.Equal("scratch/right-empty.manifest.jsonl", client.PlanCalls[0].RightManifestPath);
        Assert.Equal("OneWayLeftToRight", client.PlanCalls[0].SyncMode);
        Assert.True(vm.HasResult);
        Assert.Equal("/tmp/out.plan.json", vm.PlanResult!.PlanPath);
        Assert.True(vm.HasPlannedActions);
        Assert.False(vm.HasNoActions);
        Assert.Contains("1 action", vm.PlanStatusText);
    }

    [Fact]
    public async Task CompareStep_Run_ZeroActionPlan_ShowsNoChangesMessage()
    {
        var client = new FakeMasterControlClient();
        var vm = new CompareStepViewModel(client);

        await vm.RunAsync(new WizardPair
        {
            LeftPath = @"C:\L", RightPath = @"C:\R",
            SyncMode = SyncMode.OneWayLeftToRight, CompareMode = CompareMode.Checksum
        });

        Assert.True(vm.HasResult);
        Assert.True(vm.HasNoActions);
        Assert.False(vm.HasPlannedActions);
        Assert.Equal("No changes found.", vm.PlanStatusText);
        Assert.Contains("no plan review needed", vm.PlanGuidanceText);
    }

    [Fact]
    public async Task CompareStep_FastCompareMode_RunsScansWithoutHash()
    {
        var client = new FakeMasterControlClient();
        var vm = new CompareStepViewModel(client);
        await vm.RunAsync(new WizardPair
        {
            LeftPath = "L", RightPath = "R",
            SyncMode = SyncMode.OneWayLeftToRight, CompareMode = CompareMode.Fast
        });
        Assert.All(client.ScanCalls, c => Assert.False(c.Hash));
    }

    [Fact]
    public async Task CompareStep_ChecksumEmptyDestinationStopsBeforeHashingWhenCapacityCannotFit()
    {
        var client = new FakeMasterControlClient
        {
            ScanResultFactory = request =>
            {
                if (request.Hash)
                    throw new InvalidOperationException("Hash scan should not run.");

                return request.Folder == @"C:\R"
                    ? new ScanResultDto("right-empty.manifest.jsonl", 0, 0, 0)
                    : new ScanResultDto("left-size.manifest.jsonl", 33, 0, 98L * 1024 * 1024 * 1024);
            },
            PreflightResultFactory = request => request.EstimatedDestinationBytes is not null
                ? new PreflightResultDto(
                    [new PreflightIssueDto(
                        "Error",
                        "PREFLIGHT_INSUFFICIENT_FREE_SPACE",
                        "Destination volume has 7.7 GB free, but the destination is empty, so the source file set requires 98 GB plus a 1 MB buffer.",
                        @"C:\R")])
                : new PreflightResultDto([])
        };
        var vm = new CompareStepViewModel(client);

        await vm.RunAsync(new WizardPair
        {
            LeftPath = @"C:\L",
            RightPath = @"C:\R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum
        });

        Assert.False(vm.HasResult);
        Assert.NotNull(vm.ErrorMessage);
        Assert.Contains("Destination capacity check failed", vm.ErrorMessage);
        Assert.Contains("PREFLIGHT_INSUFFICIENT_FREE_SPACE", vm.ErrorMessage);
        Assert.Equal(2, client.ScanCalls.Count);
        Assert.All(client.ScanCalls, c => Assert.False(c.Hash));
        Assert.Empty(client.PlanCalls);
    }

    [Fact]
    public async Task CompareStep_ChecksumNonEmptyDestinationContinuesToFullCompare()
    {
        var client = new FakeMasterControlClient
        {
            ScanResultFactory = request => request.Folder == @"C:\R" && !request.Hash
                ? new ScanResultDto("right-sizing.manifest.jsonl", 1, 0, 10)
                : new ScanResultDto($"{request.Folder}-{request.Hash}.manifest.jsonl", 1, 0, 10)
        };
        var vm = new CompareStepViewModel(client);

        await vm.RunAsync(new WizardPair
        {
            LeftPath = @"C:\L",
            RightPath = @"C:\R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum
        });

        Assert.True(vm.HasResult);
        Assert.Equal(3, client.ScanCalls.Count);
        Assert.False(client.ScanCalls[0].Hash);
        Assert.Equal(@"C:\R", client.ScanCalls[0].Folder);
        Assert.True(client.ScanCalls[1].Hash);
        Assert.Equal(@"C:\L", client.ScanCalls[1].Folder);
        Assert.True(client.ScanCalls[2].Hash);
        Assert.Equal(@"C:\R", client.ScanCalls[2].Folder);
        Assert.Empty(client.PreflightCalls);
        Assert.Single(client.PlanCalls);
    }

    [Fact]
    public async Task CompareStep_ChecksumNonEmptyDestination_StartsSourceAndDestinationHashScansInParallel()
    {
        var hashScanStartCount = 0;
        var bothHashScansStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new FakeMasterControlClient();
        client.StartScanTaskFactory = request =>
        {
            if (!request.Hash)
            {
                return Task.FromResult(SucceededScanTask(
                    "capacity-scan",
                    new ScanResultDto("right-sizing.manifest.jsonl", 1, 0, 10)));
            }

            var task = RunningScanTask(request.Folder == @"C:\L" ? "left-hash" : "right-hash", request.Folder);
            client.WizardTasks.Insert(0, task);
            if (Interlocked.Increment(ref hashScanStartCount) == 2)
                bothHashScansStarted.SetResult();
            return Task.FromResult(task);
        };

        var vm = new CompareStepViewModel(client);
        var runTask = vm.RunAsync(new WizardPair
        {
            LeftPath = @"C:\L",
            RightPath = @"C:\R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum
        });

        await bothHashScansStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(3, client.ScanCalls.Count);
        Assert.Collection(
            client.ScanCalls.Skip(1),
            call =>
            {
                Assert.True(call.Hash);
                Assert.Equal(@"C:\L", call.Folder);
            },
            call =>
            {
                Assert.True(call.Hash);
                Assert.Equal(@"C:\R", call.Folder);
            });

        CompleteScanTask(client, "left-hash", new ScanResultDto("left.manifest.jsonl", 207, 0, 13_900_000_000));
        CompleteScanTask(client, "right-hash", new ScanResultDto("right.manifest.jsonl", 207, 0, 13_900_000_000));
        await runTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(vm.HasResult);
        Assert.Single(client.PlanCalls);
        Assert.Equal("left.manifest.jsonl", client.PlanCalls[0].LeftManifestPath);
        Assert.Equal("right.manifest.jsonl", client.PlanCalls[0].RightManifestPath);
    }

    private static WizardTaskDto RunningScanTask(string taskId, string currentPath)
    {
        var now = DateTimeOffset.UtcNow;
        return new WizardTaskDto(
            TaskId: taskId,
            Kind: "Scan",
            Status: "Running",
            CreatedAt: now,
            StartedAt: now,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Scanning...",
                FilesProcessed: 0,
                ErrorCount: 0,
                BytesProcessed: 0,
                CurrentPath: currentPath),
            ScanResult: null,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);
    }

    private static WizardTaskDto SucceededScanTask(string taskId, ScanResultDto result)
    {
        var now = DateTimeOffset.UtcNow;
        return new WizardTaskDto(
            TaskId: taskId,
            Kind: "Scan",
            Status: "Succeeded",
            CreatedAt: now,
            StartedAt: now,
            CompletedAt: now,
            Progress: new WizardTaskProgressDto(
                "Scan complete.",
                result.FileCount,
                result.ErrorCount,
                result.TotalBytes,
                CurrentPath: null,
                TotalBytesExpected: result.TotalBytes,
                TotalFilesExpected: result.FileCount),
            ScanResult: result,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null);
    }

    private static void CompleteScanTask(
        FakeMasterControlClient client,
        string taskId,
        ScanResultDto result)
    {
        client.WizardTasks.RemoveAll(task => task.TaskId == taskId);
        client.WizardTasks.Insert(0, SucceededScanTask(taskId, result));
    }

    [Fact]
    public async Task CompareStep_Run_SourceScanFailure_SurfacesOperationAndPath()
    {
        var client = new FakeMasterControlClient
        {
            ScanResultFactory = _ => throw new UnauthorizedAccessException("Access to the path is denied.")
        };
        var vm = new CompareStepViewModel(client);

        await vm.RunAsync(new WizardPair
        {
            LeftPath = @"C:\L",
            RightPath = @"D:\R",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum
        });

        Assert.False(vm.HasResult);
        Assert.NotNull(vm.ErrorMessage);
        Assert.Contains("Source scan failed", vm.ErrorMessage);
        Assert.Contains(@"C:\L", vm.ErrorMessage);
        Assert.Contains("Access to the path is denied.", vm.ErrorMessage);
        Assert.Equal("Scan and build plan stopped.", vm.DisplayStatusText);
        Assert.Contains("Source scan failed", vm.ErrorSummaryText);
        Assert.Contains("Reason: Access to the path is denied.", vm.ErrorSummaryText);
        Assert.DoesNotContain("UnauthorizedAccessException", vm.ErrorSummaryText);
    }

    [Fact]
    public void PlanReviewStep_Load_PopulatesActionsAndSummary()
    {
        var vm = new PlanReviewStepViewModel();
        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 2, CopyNew: 1, CopyOverwrite: 1, Verify: 0, Report: 0,
            TotalCopyBytes: 12345,
            Actions:
            [
                new PlanActionDto("act-0001", "a.bin", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "b.bin", "CopyOverwrite", "Different", 12245)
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
        Assert.Contains(vm.DecisionFilters, d => d.Value == "Process" && d.Label.Contains("Include"));
        Assert.False(vm.HasSafetyWarning);
        Assert.True(vm.HasActions);
        Assert.False(vm.HasNoActions);
        Assert.True(vm.CanAdvance);
        Assert.Contains("left to right", vm.RunDirectionText);
        Assert.Contains("not a two-way", vm.RunDirectionText);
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
            Verify: 0,
            Report: 0,
            TotalCopyBytes: 100,
            Actions: [new PlanActionDto("act-0001", "same-name.bin", "CopyNew", "OnlyInLeft", 100)]);
        var second = new PlanResultDto(
            PlanPath: @"C:\scratch\docs.plan.json",
            LeftRoot: @"D:\Docs",
            RightRoot: @"H:\Docs",
            SyncMode: "OneWayLeftToRight",
            CompareMode: "Checksum",
            TotalActions: 1,
            CopyNew: 0,
            CopyOverwrite: 1,
            Verify: 0,
            Report: 0,
            TotalCopyBytes: 200,
            Actions: [new PlanActionDto("act-0001", "same-name.bin", "CopyOverwrite", "Different", 200)]);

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
            Verify: 0,
            Report: 0,
            TotalCopyBytes: 2 * oneGiB,
            Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "OnlyInLeft", 2 * oneGiB)]);
        var second = new PlanResultDto(
            PlanPath: @"C:\scratch\movies.plan.json",
            LeftRoot: @"D:\Movies",
            RightRoot: @"G:\Movies",
            SyncMode: "OneWayLeftToRight",
            CompareMode: "Checksum",
            TotalActions: 1,
            CopyNew: 1,
            CopyOverwrite: 0,
            Verify: 0,
            Report: 0,
            TotalCopyBytes: oneGiB,
            Actions: [new PlanActionDto("act-0002", "b.bin", "CopyNew", "OnlyInLeft", oneGiB)]);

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
            TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 600,
            Actions:
            [
                new PlanActionDto("act-0001", "root.txt", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "docs/a.bin", "CopyNew", "OnlyInLeft", 200),
                new PlanActionDto("act-0003", "docs/b.bin", "CopyNew", "OnlyInLeft", 300)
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
    public void PlanReviewStep_ApprovalChanges_RebuildFolderTreeRows()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 100,
            Actions: [new PlanActionDto("act-0001", "docs/a.bin", "CopyNew", "OnlyInLeft", 100)]));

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
            TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 600,
            Actions:
            [
                new PlanActionDto("act-0001", "docs/a.bin", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "docs/b.bin", "CopyNew", "OnlyInLeft", 200, "Ignore"),
                new PlanActionDto("act-0003", "docs/c.bin", "CopyNew", "OnlyInLeft", 300)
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
    public void PlanReviewStep_TreeMode_BuildsFolderHeadersAndFileRows()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Photos", RightRoot: @"H:\Photos",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 600,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/root.jpg", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "Brugge/upload/direct.jpg", "CopyNew", "OnlyInLeft", 200),
                new PlanActionDto("act-0003", "Brugge/upload/org/nested.jpg", "CopyNew", "OnlyInLeft", 300)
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
    public void PlanReviewStep_TreeWithFilePathMode_TracksViewportFolderPath()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Pictures\!TEST! 2016 Fantastiske Billeder 2016", RightRoot: @"H:\Backup",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 2, CopyNew: 2, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 300,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/a.jpg", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "Brugge/upload/b.jpg", "CopyNew", "OnlyInLeft", 200)
            ]));

        var firstFile = vm.ReviewRows
            .OfType<FileSyncRowViewModel>()
            .Single(row => row.RelativePath == "Brugge/a.jpg");

        vm.SetViewportReviewRow(firstFile);

        Assert.Equal(
            Path.Combine("!TEST! 2016 Fantastiske Billeder 2016", "Brugge"),
            vm.CurrentReviewContextText);
        Assert.Equal(
            Path.Combine("!TEST! 2016 Fantastiske Billeder 2016", "Brugge"),
            vm.LeftReviewHeaderText);
        Assert.Equal(Path.Combine("Backup", "Brugge"), vm.RightReviewHeaderText);
        Assert.True(firstFile.UseCompactPathRow);
    }

    [Fact]
    public void PlanReviewStep_TreeWithFilePathMode_ListsDirectFilesBeforeChildFolders()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Photos", RightRoot: @"H:\Photos",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 600,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/root.jpg", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "Brugge/upload/direct.jpg", "CopyNew", "OnlyInLeft", 200),
                new PlanActionDto("act-0003", "Brugge/upload/org/nested.jpg", "CopyNew", "OnlyInLeft", 300)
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
            new(new PlanActionDto(id, path, "CopyNew", "OnlyInLeft", 100));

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
            TotalActions: 2, CopyNew: 2, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 200,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/a.jpg", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "Brugge/b.jpg", "CopyNew", "OnlyInLeft", 100)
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
            TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 300,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/root.jpg", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "Brugge/upload/direct.jpg", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0003", "Brugge/upload/org/nested.jpg", "CopyNew", "OnlyInLeft", 100)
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
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 1_048_576,
            Actions: [new PlanActionDto("act-0001", "docs/manual.pdf", "CopyNew", "OnlyInLeft", 1_048_576)]));

        var file = vm.ReviewRows.OfType<FileSyncRowViewModel>().Single();
        vm.SelectedReviewRow = file;

        Assert.NotNull(vm.SelectedDetails);
        Assert.Equal("manual.pdf", vm.SelectedDetails.Title);
        vm.SetViewportReviewRow(file);
        Assert.Equal(Path.Combine("Source", "docs"), vm.CurrentReviewContextText);
        Assert.Equal("Included in this run", vm.SelectedDetails.DecisionText);
        Assert.Equal("Copy left to right", vm.SelectedDetails.PlannedActionText);
        Assert.Equal("Only on left", vm.SelectedDetails.ReasonText);
        Assert.Contains(@"D:\Source", vm.SelectedDetails.SourceText);
        Assert.Equal(@"H:\Target\docs\manual.pdf (not present)", vm.SelectedDetails.TargetText);

        file.IsSkipped = true;

        Assert.Same(vm.ReviewRows.OfType<FileSyncRowViewModel>().Single(), vm.SelectedReviewRow);
        Assert.Equal("Skipped for this run", vm.SelectedDetails!.DecisionText);
        Assert.Contains("0 included action", vm.ExecutionSummary);
    }

    [Fact]
    public void PlanReviewStep_Load_ZeroActionPlan_AllowsAdvanceWithoutApproval()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 0, CopyNew: 0, CopyOverwrite: 0, Verify: 0, Report: 0,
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
            TotalActions: 50, CopyNew: 50, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 5000,
            Actions: Enumerable.Range(1, 50)
                .Select(i => new PlanActionDto(
                    $"act-{i:0000}",
                    $"photos/photo-{i:0000}.jpg",
                    "CopyNew",
                    "OnlyInLeft",
                    100))
                .ToArray());
        var quiet = new PlanResultDto(
            PlanPath: "p2", LeftRoot: @"D:\Docs", RightRoot: @"H:\Docs",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 100,
            Actions: [new PlanActionDto("act-quiet", "docs/readme.txt", "CopyNew", "OnlyInLeft", 100)]);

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
            new PlanActionDto("act-0001", "photos/a.bin", "CopyNew", "OnlyInLeft", 100));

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
        Assert.Equal("Only on left", row.ReasonLabel);
        Assert.Contains("exists on the left/source side", row.ReasonHoverInfoText);
        Assert.Contains("no matching file was found on the right/destination side", row.ReasonHoverInfoText);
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
    public void PlanActionReview_RightOnlyReport_ShowsMissingLeftSide()
    {
        var row = new PlanActionReviewViewModel(
            new PlanActionDto("act-0001", "orphan.txt", "Report", "OnlyInRight", 100));

        Assert.False(row.LeftFileExists);
        Assert.True(row.RightFileExists);
        Assert.Equal("", row.LeftFileName);
        Assert.Equal("orphan.txt", row.RightFileName);
        Assert.Equal("<not present>", row.LeftDetail);
        Assert.Equal("", row.RightDetail);
        Assert.Equal("<not present>", row.LeftSubtext);
        Assert.Equal("<1 KB", row.RightSubtext);
        Assert.Equal("TXT", row.FileKindLabel);
        Assert.Equal("!", row.OperationGlyph);
        Assert.Equal("Report only", row.OperationLabel);
        Assert.Equal("Only on right", row.ReasonLabel);
        Assert.Contains("does not delete destination-only files by default", row.ReasonHoverInfoText);
    }

    [Fact]
    public void PlanActionReview_NameConflict_ShowsIgnoredSafetyReason()
    {
        var row = new PlanActionReviewViewModel(
            new PlanActionDto(
                "act-0001",
                "photos/Photo.jpg",
                "Report",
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
                "Different",
                ExpectedSizeBytes: 15_728_640,
                ExpectedDestinationSizeBytes: 10_485_760));

        Assert.Equal("docs - 15 MB", row.LeftSubtext);
        Assert.Equal("docs - 10 MB", row.RightSubtext);
        Assert.Equal("Files differ", row.ReasonLabel);
        Assert.Contains("exists on both sides", row.ReasonHoverInfoText);
        Assert.Contains("two versions are different", row.ReasonHoverInfoText);
    }

    [Fact]
    public void PlanReviewStep_FiltersActionsByPathTypeReasonAndApproval()
    {
        var vm = new PlanReviewStepViewModel();
        Assert.Equal(
            ["All", "Copy new", "Overwrite", "Verify", "Report only"],
            vm.TypeFilters.Select(f => f.Label).ToArray());

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 2, CopyNew: 1, CopyOverwrite: 1, Verify: 0, Report: 0,
            TotalCopyBytes: 12345,
            Actions:
            [
                new PlanActionDto("act-0001", "photos/a.bin", "CopyNew", "OnlyInLeft", 100, "Process"),
                new PlanActionDto("act-0002", "docs/b.bin", "CopyOverwrite", "Different", 12245, "Ignore")
            ]));

        vm.FilterText = "docs";
        Assert.Equal("act-0002", Assert.Single(vm.FilteredActions).ActionId);
        Assert.Equal(3, vm.ReviewRows.Count);
        Assert.IsType<FolderTreeHeaderRowViewModel>(vm.ReviewRows[0]);
        Assert.IsType<FolderTreeHeaderRowViewModel>(vm.ReviewRows[1]);
        Assert.IsType<FileSyncRowViewModel>(vm.ReviewRows[2]);

        vm.ClearFilterCommand.Execute(null);
        Assert.Null(vm.FilterText);
        Assert.Equal(2, vm.FilteredActions.Count);

        vm.FilterText = null;
        vm.TypeFilter = "CopyNew";
        Assert.Equal("act-0001", Assert.Single(vm.FilteredActions).ActionId);

        vm.TypeFilter = "All";
        vm.ReasonFilter = "Different";
        Assert.Equal("act-0002", Assert.Single(vm.FilteredActions).ActionId);

        vm.ReasonFilter = "All";
        vm.ApprovalFilter = "Ignore";
        Assert.Equal("act-0002", Assert.Single(vm.FilteredActions).ActionId);
    }

    [Fact]
    public void PlanReviewStep_Load_ProjectsDistinctReasonFilterOptionsInStableOrder()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 4, CopyNew: 2, CopyOverwrite: 1, Verify: 0, Report: 1,
            TotalCopyBytes: 300,
            Actions:
            [
                new PlanActionDto("act-0001", "photos/a.bin", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "docs/b.bin", "CopyOverwrite", "Different", 100),
                new PlanActionDto("act-0003", "orphan.txt", "Report", "OnlyInRight", 0),
                new PlanActionDto("act-0004", "photos/c.bin", "CopyNew", "onlyinleft", 100)
            ]));

        Assert.Equal(
            ["All", "Different", "OnlyInLeft", "OnlyInRight"],
            vm.ReasonFilters.Select(f => f.Value).ToArray());
        Assert.Equal(
            ["All reasons", "Files differ", "Only on left", "Only on right"],
            vm.ReasonFilters.Select(f => f.Label).ToArray());
    }

    [Fact]
    public void PlanReviewStep_FilterRebuild_PreservesSelectedVisibleFileRow()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Source", RightRoot: @"H:\Target",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 2, CopyNew: 1, CopyOverwrite: 1, Verify: 0, Report: 0,
            TotalCopyBytes: 200,
            Actions:
            [
                new PlanActionDto("act-0001", "photos/a.bin", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "docs/b.bin", "CopyOverwrite", "Different", 100)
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
            TotalActions: 2, CopyNew: 2, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 200,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/root.jpg", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "Brugge/upload/direct.jpg", "CopyNew", "OnlyInLeft", 100)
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
    public void PlanReviewStep_SetTypeFilterCommand_UpdatesFilteredActions()
    {
        var vm = new PlanReviewStepViewModel();
        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 2, CopyNew: 1, CopyOverwrite: 1, Verify: 0, Report: 0,
            TotalCopyBytes: 12345,
            Actions:
            [
                new PlanActionDto("act-0001", "photos/a.bin", "CopyNew", "OnlyInLeft", 100, "Process"),
                new PlanActionDto("act-0002", "docs/b.bin", "CopyOverwrite", "Different", 12245, "Process")
            ]));

        vm.SetTypeFilterCommand.Execute("CopyOverwrite");

        Assert.Equal("CopyOverwrite", vm.TypeFilter);
        Assert.Equal("act-0002", Assert.Single(vm.FilteredActions).ActionId);
        Assert.Contains("Showing 1", vm.Statistics);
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
        Assert.NotNull(vm.ToPair());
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
            "ReportOnly", "LeaveUnresolved");
        vm.ApplyProfilePair(summary, pair);

        Assert.Equal(@"D:\Photos", vm.LeftPath);
        Assert.Equal(@"H:\Backup\Photos", vm.RightPath);
        Assert.Equal(SyncMode.OneWayLeftToRight, vm.SyncMode);
        Assert.Equal(CompareMode.Checksum, vm.CompareMode);
        Assert.NotNull(vm.SelectedProfile);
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
            "ReportOnly", "LeaveUnresolved");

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
