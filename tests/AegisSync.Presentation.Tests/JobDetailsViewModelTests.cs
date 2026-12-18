namespace AegisSync.Presentation.Tests;

// Verifies job details view model behavior against its callers' expectations.
public sealed class JobDetailsViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task DesktopJournalUsesOpaqueBytePositionsAndResetsAfterTruncation()
    {
        var client = new FakeOrchestratorControlClient();
        client.EventsByRun["run-1"] = Enumerable.Range(0, 7).Select(i =>
            new ActionEventDto(i, "act-0001", Now, ActionState.Approved, ActionState.Approved, $"sidecar æøå {i}")).ToList();
        await AegisSync.Tests.JournalPageContract.VerifyAsync(async (position, limit) =>
        {
            var page = await ((IOrchestratorControlClient)client).GetEventPageAsync("run-1", position, limit);
            return new(page.Events.Select(e => e.Message).ToArray(), page.NextPosition, page.HasMore, page.ResetRequired);
        }, () =>
        {
            client.EventsByRun["run-1"].Clear();
            return Task.CompletedTask;
        });
    }

    private static JobStatusDto Status(JobStatus s, bool paused = false, bool cancelRequested = false) =>
        new("run-1", s, Now, Now, 1, 0, 0, 0, 1, 0, 0, 0, paused, cancelRequested);

    [Fact]
    public async Task Load_FetchesStatusEventsAndReport_WhenTerminal()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = Status(JobStatus.Completed);
        client.EventsByRun["run-1"] =
        [
            new ActionEventDto(0, "act-0001", Now, ActionState.Approved, ActionState.Finalized, "done")
        ];
        client.ReportsByRun["run-1"] = MakeReport();

        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");

        Assert.Equal(JobStatus.Completed, vm.Status?.Status);
        Assert.Single(vm.Events);
        Assert.Single(vm.LiveFileEvents);
        Assert.NotNull(vm.Report);
    }

    [Fact]
    public async Task TerminalRunPollsUntilItsFinalFailurePageIsVisible()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = Status(JobStatus.Failed);
        client.EventsByRun["run-1"] = Enumerable.Range(0, 129).Select(index => new ActionEventDto(
            index, $"action-{index}", Now, ActionState.Approved,
            index == 128 ? ActionState.Failed : ActionState.Finalized, $"message-{index}", $"file-{index}.bin")).ToList();
        var vm = new JobDetailsViewModel(client);

        await vm.LoadAsync("run-1");

        Assert.False(vm.IsRunning);
        Assert.True(vm.NeedsActivityPolling);
        Assert.DoesNotContain(vm.Events, row => row.ToState == ActionState.Failed);

        await vm.RefreshAsync();

        Assert.False(vm.NeedsActivityPolling);
        Assert.Contains(vm.Events, row => row.ToState == ActionState.Failed);
    }

    [Fact]
    public async Task FailedSubmissionShowsTheReasonWithoutOfferingANonexistentReport()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = Status(JobStatus.Failed) with { SubmissionFailure = "Sealed plan unavailable." };
        client.JobStatuses["run-2"] = Status(JobStatus.Running) with { RunId = "run-2" };
        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");
        Assert.Equal("Sealed plan unavailable.", vm.ErrorMessage);
        Assert.False(vm.HasReportFile);
        Assert.False(vm.CanCancel);
        await vm.LoadAsync("run-2");
        Assert.Null(vm.ErrorMessage);
        Assert.True(vm.CanCancel);
    }

    [Fact]
    public async Task SelectionChangeDiscardsAStatusResponseThatArrivesAfterCancellation()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = Status(JobStatus.Completed);
        client.JobStatuses["run-2"] = Status(JobStatus.Running) with { RunId = "run-2" };
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.JobStatusRequestedSignals["run-1"] = requested;
        client.JobStatusDelayGates["run-1"] = gate;
        client.JobStatusRequestsIgnoringCancellation.Add("run-1");
        var view = new JobDetailsViewModel(client);

        var previous = view.LoadAsync("run-1");
        await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await view.LoadAsync("run-2");
        gate.SetResult();
        await previous;

        Assert.Equal("run-2", view.Status?.RunId);
        Assert.Equal(JobStatus.Running, view.Status?.Status);
        Assert.False(view.IsLoading);
    }

    [Fact]
    public async Task Refresh_DistinguishesRequestedPauseFromAcknowledgedPause()
    {
        var client = new FakeOrchestratorControlClient();
        var active = Status(JobStatus.Running);
        client.JobStatuses["run-1"] = active with { IsPaused = true, ControlPhase = "Pausing" };
        var view = new JobDetailsViewModel(client);

        await view.LoadAsync("run-1");
        Assert.Equal("Status: Pausing", view.StatusText);
        Assert.True(view.CanResume);
        Assert.False(view.CanPause);

        client.JobStatuses["run-1"] = active with { IsPaused = true, ControlPhase = "Paused" };
        await view.RefreshAsync();
        Assert.Equal("Status: Paused", view.StatusText);

        client.JobStatuses["run-1"] = active with { IsCancelRequested = true, ControlPhase = "Cancelling" };
        await view.RefreshAsync();
        Assert.Equal("Status: Cancelling", view.StatusText);
    }

    [Fact]
    public async Task Load_SkipsEvents_WhenStatusIsNotYetAvailable()
    {
        var client = new FakeOrchestratorControlClient();
        client.EventsByRun["run-1"] =
        [
            new ActionEventDto(0, "act-0001", Now, ActionState.Approved, ActionState.Finalized, "done")
        ];

        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");

        Assert.Null(vm.Status);
        Assert.Empty(vm.Events);
        Assert.Empty(vm.LiveFileEvents);
        Assert.Empty(client.EventRequests);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task Refresh_AppendsNewEvents_WithoutRefetchingOldOnes()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = Status(JobStatus.Running);
        client.EventsByRun["run-1"] =
        [
            new ActionEventDto(0, "act-0001", Now, ActionState.Approved, ActionState.CopyingToStaging, "a")
        ];

        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");
        Assert.Single(vm.Events);
        Assert.Single(vm.LiveFileEvents);

        client.EventsByRun["run-1"].Add(
            new ActionEventDto(987, "act-0001", Now, ActionState.CopyingToStaging, ActionState.Finalized, "b"));

        await vm.RefreshAsync();
        Assert.Equal(2, vm.Events.Count);
        Assert.Single(vm.LiveFileEvents);
        Assert.Equal(ActionState.Finalized, vm.LiveFileEvents[0].ToState);
        Assert.Equal("b", vm.LiveFileEvents[0].Message);
        Assert.Contains("Done", vm.LatestActivityText);
        Assert.DoesNotContain("#987", vm.LatestActivityText);
    }

    [Fact]
    public async Task Refresh_RetainsRecentActivityAndCanShowAnEvictedFileAgain()
    {
        var client = new FakeOrchestratorControlClient();
        const string runId = "run-1";
        client.JobStatuses[runId] = Status(JobStatus.Running);
        client.EventsByRun[runId] = Enumerable.Range(0, 512).Select(index => new ActionEventDto(
            index, $"action-{index}", Now, ActionState.Approved, ActionState.CopyingToStaging,
            "Copying", $"file-{index}.bin")).ToList();
        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync(runId);
        for (var page = 0; page < 3; page++)
            await vm.RefreshAsync();

        Assert.Equal(512, vm.LastEventIndex);
        Assert.Equal(256, vm.Events.Count);
        Assert.Equal(256, vm.LiveFileEvents.Count);
        Assert.Equal("file-256.bin", vm.LiveFileEvents[0].DisplayPath);

        client.EventsByRun[runId].Add(new(512, "action-0", Now, ActionState.CopyingToStaging,
            ActionState.Finalized, "Done", "file-0.bin"));
        await vm.RefreshAsync();

        Assert.Equal(513, vm.LastEventIndex);
        Assert.Equal(256, vm.Events.Count);
        Assert.Equal(256, vm.LiveFileEvents.Count);
        Assert.Equal("file-0.bin", vm.LiveFileEvents[^1].DisplayPath);
        Assert.Equal(ActionState.Finalized, vm.LiveFileEvents[^1].ToState);
    }

    [Fact]
    public async Task Refresh_UpdatesLiveFileRowsByFileAndMovesLatestToTail()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = Status(JobStatus.Running);
        client.EventsByRun["run-1"] =
        [
            new ActionEventDto(0, "act-0001", Now, ActionState.Approved, ActionState.CopyingToStaging, "copy a", "a.jpg"),
            new ActionEventDto(1, "act-0002", Now, ActionState.Approved, ActionState.CopyingToStaging, "copy b", "b.jpg")
        ];

        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");

        Assert.Equal(["a.jpg", "b.jpg"], vm.LiveFileEvents.Select(e => e.DisplayPath));

        client.EventsByRun["run-1"].Add(
            new ActionEventDto(2, "act-0001", Now.AddSeconds(1), ActionState.CopyingToStaging, ActionState.Finalized, "done a", "a.jpg"));

        await vm.RefreshAsync();

        Assert.Equal(3, vm.Events.Count);
        Assert.Equal(2, vm.LiveFileEvents.Count);
        Assert.Equal(["b.jpg", "a.jpg"], vm.LiveFileEvents.Select(e => e.DisplayPath));
        Assert.Equal(ActionState.Finalized, vm.LiveFileEvents[1].ToState);
        Assert.Equal("done a", vm.LiveFileEvents[1].Message);
    }

    [Theory]
    [InlineData("Endpoint finalized.", "Copied and verified.")]
    [InlineData("Endpoint-coordinated copy finalized.", "Copied and verified.")]
    [InlineData("Reconciled from endpoint-work destination item result.", "Copied and verified.")]
    [InlineData("Copied and verified.", "Copied and verified.")]
    [InlineData("Recovered after interruption. Copied and verified.", "Recovered after interruption. Copied and verified.")]
    public async Task Load_UsesPlainLanguageForLiveFileRows(string message, string expectedDisplay)
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = Status(JobStatus.Completed);
        client.EventsByRun["run-1"] =
        [
            new ActionEventDto(
                0,
                "act-0001",
                Now,
                ActionState.DestinationVerifying,
                ActionState.Finalized,
                message,
                "photo.jpg")
        ];

        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");

        var row = Assert.Single(vm.LiveFileEvents);
        Assert.Equal("Done", row.DisplayState);
        Assert.Equal(expectedDisplay, row.DisplayMessage);
        Assert.Equal("", vm.LatestActivityText);
        Assert.False(vm.HasLatestActivity);
    }

    [Fact]
    public async Task Load_UsesPlainLanguageForReconciledEndpointProgress()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = Status(JobStatus.Running);
        client.EventsByRun["run-1"] =
        [
            new ActionEventDto(
                0,
                "act-0001",
                Now,
                ActionState.CopiedToStaging,
                ActionState.DestinationVerifying,
                "Reconciled destination endpoint verification progress.",
                "photo.jpg")
        ];

        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");

        var row = Assert.Single(vm.LiveFileEvents);
        Assert.Equal("Verifying", row.DisplayState);
        Assert.Equal("Checking the copied file on the destination.", row.DisplayMessage);
        Assert.Contains("Checking the copied file on the destination.", vm.LatestActivityText);
    }

    [Fact]
    public async Task Load_DisplaysFailedOutcomeWhenCompletedRunHasFailedActions()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1",
            JobStatus.Completed,
            Now,
            Now,
            TotalActions: 205,
            Approved: 0,
            CopyingToStaging: 0,
            DestinationVerifying: 0,
            Finalized: 204,
            Skipped: 0,
            Failed: 1,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false);

        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");

        Assert.Equal("Status: Failed", vm.StatusText);
        Assert.Contains("Failed=1", vm.PipelineText);
        Assert.True(vm.IsTerminalFailure);
        Assert.True(vm.HasTerminalStatus);
        Assert.Equal("Run failed: 1 failed action.", vm.TerminalStatusText);
    }

    [Fact]
    public async Task Load_DisplaysSucceededOutcomeForCompletedRunWithoutFailures()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1",
            JobStatus.Completed,
            Now,
            Now,
            TotalActions: 1,
            Approved: 0,
            CopyingToStaging: 0,
            DestinationVerifying: 0,
            Finalized: 1,
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false,
            DestinationFreeSpace:
            [
                new DestinationVolumeFreeSpaceDto(@"G:\", 7L * 1024 * 1024 * 1024)
            ]);
        client.EventsByRun["run-1"] =
        [
            new ActionEventDto(0, "act-0001", Now, ActionState.DestinationVerifying, ActionState.Finalized, "done", "a.bin")
        ];

        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");

        Assert.Equal("Status: Succeeded", vm.StatusText);
        Assert.Equal("", vm.LastUpdatedText);
        Assert.False(vm.HasLastUpdatedText);
        Assert.Equal("", vm.LatestActivityText);
        Assert.False(vm.HasLatestActivity);
        Assert.True(vm.IsTerminalSuccess);
        Assert.True(vm.HasTerminalStatus);
        Assert.Equal($@"Run succeeded. Destination free space: G:\ {(7d):N1} GB.", vm.TerminalStatusText);
    }

    [Fact]
    public async Task Load_ProjectsLiveProgressSummary()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1",
            JobStatus.Running,
            Now,
            Now,
            TotalActions: 205,
            Approved: 134,
            CopyingToStaging: 1,
            DestinationVerifying: 2,
            Finalized: 56,
            Skipped: 3,
            Failed: 4,
            VerificationFailed: 5,
            IsPaused: false,
            IsCancelRequested: false);
        client.EventsByRun["run-1"] =
        [
            new ActionEventDto(
                150,
                "act-0038",
                Now,
                ActionState.CopiedToStaging,
                ActionState.DestinationVerifying,
                "Awaiting endpoint result.",
                "Brugge/photo.jpg")
        ];

        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");

        Assert.Equal(68, vm.CompletedActions);
        Assert.Equal(3, vm.ActiveActions);
        Assert.Equal(134, vm.PendingActions);
        Assert.InRange(vm.ProgressPercent, 33.0, 34.0);
        Assert.Contains("68 of 205", vm.ProgressText);
        Assert.Contains("Copying=1", vm.PipelineText);
        Assert.Contains("Brugge/photo.jpg", vm.LatestActivityText);
        Assert.Single(vm.LiveFileEvents);
        Assert.Equal("Brugge/photo.jpg", vm.LiveFileEvents[0].DisplayPath);
        Assert.True(vm.HasProgress);
        Assert.True(vm.HasEvents);
        Assert.True(vm.HasLiveFileEvents);
    }

    [Fact]
    public async Task Load_TreatsFinalizingAsActiveWork()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1",
            JobStatus.Running,
            Now,
            Now,
            TotalActions: 2,
            Approved: 0,
            CopyingToStaging: 0,
            DestinationVerifying: 0,
            Finalized: 1,
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false,
            Finalizing: 1);

        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");

        Assert.Equal(1, vm.CompletedActions);
        Assert.Equal(1, vm.ActiveActions);
        Assert.Equal(0, vm.PendingActions);
        Assert.Contains("Finishing=1", vm.PipelineText);
    }

    [Fact]
    public async Task Load_FormatsStaleTransferProgressAsIdleWithUnknownEta()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1",
            JobStatus.Running,
            Now,
            Now,
            TotalActions: 2,
            Approved: 1,
            CopyingToStaging: 1,
            DestinationVerifying: 0,
            Finalized: 0,
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false,
            ExecutionProgress: new JobExecutionProgressDto(
                TotalCopyBytes: 100 * 1024 * 1024,
                CopiedBytes: 25 * 1024 * 1024,
                RemainingCopyBytes: 75 * 1024 * 1024,
                CurrentMegabytesPerSecond: null,
                OneMinuteAverageMegabytesPerSecond: 2,
                CautiousEtaSeconds: 125,
                LastSampleAt: Now.AddSeconds(-30),
                IsProgressStale: true,
                AverageWindowSeconds: 37,
                EtaConfidence: EstimateConfidence.Medium));

        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");

        Assert.True(vm.HasTransferProgress);
        Assert.Contains("now idle", vm.TransferProgressText);
        Assert.Contains("Last minute average", vm.TransferProgressText);
        Assert.Contains("MB/s", vm.TransferProgressText);
        Assert.Contains("ETA: unknown", vm.TransferProgressText);
    }

    [Fact]
    public async Task Load_FormatsPausedTransferProgressWithPausedEta()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1",
            JobStatus.Running,
            Now,
            Now,
            TotalActions: 2,
            Approved: 1,
            CopyingToStaging: 1,
            DestinationVerifying: 0,
            Finalized: 0,
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: true,
            IsCancelRequested: false,
            ExecutionProgress: new JobExecutionProgressDto(
                TotalCopyBytes: 100 * 1024 * 1024,
                CopiedBytes: 25 * 1024 * 1024,
                RemainingCopyBytes: 75 * 1024 * 1024,
                CurrentMegabytesPerSecond: null,
                OneMinuteAverageMegabytesPerSecond: 2,
                CautiousEtaSeconds: 125,
                LastSampleAt: Now.AddSeconds(-30),
                IsProgressStale: true,
                AverageWindowSeconds: 37,
                EtaConfidence: EstimateConfidence.Medium));

        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");

        Assert.True(vm.HasTransferProgress);
        Assert.Contains("Run ETA: about", vm.TransferProgressText);
        Assert.Contains("(paused)", vm.TransferProgressText);
        Assert.DoesNotContain("ETA: unknown", vm.TransferProgressText);
    }

    [Fact]
    public async Task Load_FormatsVerificationProgressRatesAndEtaRange()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1",
            JobStatus.Running,
            Now,
            Now,
            TotalActions: 2,
            Approved: 1,
            CopyingToStaging: 0,
            DestinationVerifying: 1,
            Finalized: 1,
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false,
            ExecutionProgress: new JobExecutionProgressDto(
                TotalCopyBytes: 100 * 1024 * 1024,
                CopiedBytes: 100 * 1024 * 1024,
                RemainingCopyBytes: 0,
                CurrentMegabytesPerSecond: null,
                OneMinuteAverageMegabytesPerSecond: 10,
                CautiousEtaSeconds: 6,
                LastSampleAt: Now,
                TotalVerifyBytes: 100 * 1024 * 1024,
                VerifiedBytes: 40 * 1024 * 1024,
                RemainingVerifyBytes: 60 * 1024 * 1024,
                CurrentVerifyMegabytesPerSecond: 10,
                OneMinuteVerifyMegabytesPerSecond: 8,
                EtaConfidence: EstimateConfidence.Low,
                CautiousEtaLowerBoundSeconds: 3,
                CautiousEtaUpperBoundSeconds: 12));

        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");

        Assert.Contains("Verify:", vm.TransferProgressText);
        Assert.Contains($"verify now {10d:N1} MB/s", vm.TransferProgressText);
        Assert.Contains($"verify last minute {8d:N1} MB/s", vm.TransferProgressText);
        Assert.Contains("Run ETA: about 3 sec-12 sec (low confidence)", vm.TransferProgressText);
    }

    [Fact]
    public async Task Load_FormatsHistoricalEtaAsHistorySeed()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1",
            JobStatus.Running,
            Now,
            Now,
            TotalActions: 2,
            Approved: 1,
            CopyingToStaging: 1,
            DestinationVerifying: 0,
            Finalized: 0,
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false,
            ExecutionProgress: new JobExecutionProgressDto(
                TotalCopyBytes: 100 * 1024 * 1024,
                CopiedBytes: 0,
                RemainingCopyBytes: 100 * 1024 * 1024,
                CurrentMegabytesPerSecond: null,
                OneMinuteAverageMegabytesPerSecond: null,
                CautiousEtaSeconds: 12 * 60,
                LastSampleAt: null,
                EtaConfidence: EstimateConfidence.Medium,
                EtaEstimateSource: ProgressEstimateSource.Historical,
                HistoricalSampleCount: 3));

        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");

        Assert.Contains("Run ETA: about 12 min", vm.TransferProgressText);
        Assert.DoesNotContain("previous runs", vm.TransferProgressText);
    }

    [Fact]
    public async Task Load_UsesHashProofProgressForProgressPercent()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1",
            JobStatus.Running,
            Now,
            Now,
            TotalActions: 2,
            Approved: 2,
            CopyingToStaging: 1,
            DestinationVerifying: 0,
            Finalized: 0,
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false,
            ExecutionProgress: new JobExecutionProgressDto(
                TotalCopyBytes: 100,
                CopiedBytes: 50,
                RemainingCopyBytes: 50,
                CurrentMegabytesPerSecond: 1,
                OneMinuteAverageMegabytesPerSecond: 1,
                CautiousEtaSeconds: 10,
                LastSampleAt: Now,
                TotalVerifyBytes: 100,
                VerifiedBytes: 0,
                RemainingVerifyBytes: 100));

        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");

        Assert.Equal(25, vm.ProgressPercent, precision: 3);
        Assert.False(vm.IsProgressIndeterminate);
        Assert.Contains("0 of 2", vm.ProgressText);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnavailableProgressDoesNotInventPendingWork(bool writing)
    {
        var client = new FakeOrchestratorControlClient();
        var notice = new JobExecutionProgressDto(0, 0, 0, null, null, null, null,
            IsWritingFinalReports: writing, FileWait: writing ? null : "Waiting for locked.dat", IsTelemetryUnavailable: true);
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1", JobStatus.Running, Now, Now, 5, 0, 0, 0, 0, 0, 0, 0, false, false, ExecutionProgress: notice);
        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");

        Assert.True(vm.IsProgressIndeterminate);
        Assert.Equal(writing ? "Writing final reports" : "Waiting for locked.dat", vm.ProgressText);
        Assert.DoesNotContain("Pending=", vm.PipelineText);
        Assert.Contains("unavailable", vm.PipelineText);
        Assert.Empty(vm.TransferProgressText);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Waiting for locked.dat")]
    [InlineData("Writing final reports")]
    public async Task GroupWithOneMissingSampleNeverShowsTheOtherChildAsGroupProgress(string? notice)
    {
        var client = new FakeOrchestratorControlClient();
        var writing = notice == "Writing final reports";
        var unavailable = notice is null ? null : new JobExecutionProgressDto(0, 0, 0, null, null, null, null,
            FileWait: writing ? null : notice, IsWritingFinalReports: writing, IsTelemetryUnavailable: true);
        client.JobGroups.Add(new JobGroupSummaryDto("group", Now, Now, JobStatus.Running, @"C:\Jobs\group",
            [new("a", "a.json", "one", "One", JobStatus.Running, null, Now),
             new("b", "b.json", "two", "Two", JobStatus.Running, null, Now)], ExecutionProgress: unavailable));
        client.JobStatuses["a"] = new JobStatusDto(
            "a", JobStatus.Running, Now, Now, 3, 0, 1, 0, 2, 0, 0, 0, false, false,
            ExecutionProgress: new(100, 75, 25, 1, 1, 1, Now));
        client.JobStatuses["b"] = new JobStatusDto(
            "b", JobStatus.Running, Now, Now, 2, 0, 0, 0, 0, 0, 0, 0, false, false, ExecutionProgress: unavailable);
        var vm = new JobDetailsViewModel(client);
        await vm.LoadGroupAsync("group");

        Assert.False(vm.HasTransferProgress);
        Assert.True(vm.IsProgressIndeterminate);
        Assert.Equal(notice ?? "Progress temporarily unavailable", vm.ProgressText);
        Assert.DoesNotContain("Pending=", vm.PipelineText);
    }

    [Fact]
    public async Task Load_ShowsIndeterminateProgressForRunningJobBeforeMeasuredHashProgress()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1",
            JobStatus.Running,
            Now,
            Now,
            TotalActions: 2,
            Approved: 1,
            CopyingToStaging: 1,
            DestinationVerifying: 0,
            Finalized: 0,
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false);

        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");

        Assert.True(vm.HasProgress);
        Assert.True(vm.IsProgressIndeterminate);
        Assert.Equal(0, vm.ProgressPercent);
    }

    [Fact]
    public async Task LoadGroup_AggregatesChildProgressAndEvents()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            Now,
            Now,
            JobStatus.Running,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto(
                    "child-1",
                    "plan-a.json",
                    "photos",
                    "Photos",
                    JobStatus.Running,
                    @"C:\Jobs\child-1",
                    Now),
                new JobGroupChildDto(
                    "child-2",
                    "plan-b.json",
                    "docs",
                    "Docs",
                    JobStatus.Running,
                    @"C:\Jobs\child-2",
                    Now)
            ],
            DisplayName: "Backup",
            JobDefinitionName: "backup"));
        client.JobStatuses["child-1"] = new JobStatusDto(
            "child-1", JobStatus.Running, Now, Now,
            TotalActions: 6, Approved: 6, CopyingToStaging: 1, DestinationVerifying: 0,
            Finalized: 2, Skipped: 1, Failed: 0, VerificationFailed: 0,
            IsPaused: false, IsCancelRequested: false,
            ExecutionProgress: new JobExecutionProgressDto(
                TotalCopyBytes: 100 * 1024 * 1024,
                CopiedBytes: 25 * 1024 * 1024,
                RemainingCopyBytes: 75 * 1024 * 1024,
                CurrentMegabytesPerSecond: 5,
                OneMinuteAverageMegabytesPerSecond: 4,
                CautiousEtaSeconds: 18.75,
                LastSampleAt: Now));
        client.JobStatuses["child-2"] = new JobStatusDto(
            "child-2", JobStatus.Running, Now, Now,
            TotalActions: 4, Approved: 4, CopyingToStaging: 0, DestinationVerifying: 1,
            Finalized: 1, Skipped: 0, Failed: 0, VerificationFailed: 0,
            IsPaused: false, IsCancelRequested: false,
            ExecutionProgress: new JobExecutionProgressDto(
                TotalCopyBytes: 100 * 1024 * 1024,
                CopiedBytes: 25 * 1024 * 1024,
                RemainingCopyBytes: 75 * 1024 * 1024,
                CurrentMegabytesPerSecond: 5,
                OneMinuteAverageMegabytesPerSecond: 4,
                CautiousEtaSeconds: 18.75,
                LastSampleAt: Now));
        client.EventsByRun["child-1"] =
        [
            new ActionEventDto(0, "act-0001", Now, ActionState.Approved, ActionState.CopyingToStaging, "copying", "Photos/a.jpg")
        ];

        var vm = new JobDetailsViewModel(client);
        await vm.LoadGroupAsync("group-1");

        Assert.True(vm.IsGroup);
        Assert.Equal(10, vm.Status?.TotalActions);
        Assert.Equal(4, vm.CompletedActions);
        Assert.Equal(2, vm.ActiveActions);
        Assert.Equal("4 of 10 job actions complete", vm.ProgressText);
        Assert.DoesNotContain("folder-pair", vm.ProgressText);
        Assert.Contains("Copying=1", vm.PipelineText);
        Assert.True(vm.HasTransferProgress);
        Assert.Contains("Transfer:", vm.TransferProgressText);
        Assert.Contains("Last minute average", vm.TransferProgressText);
        Assert.Contains("Photos/a.jpg", vm.LatestActivityText);
        Assert.Contains("[Photos] copying", vm.LatestActivityText);
        Assert.Single(vm.LiveFileEvents);
        Assert.Equal("Photos/a.jpg", vm.LiveFileEvents[0].DisplayPath);

        client.EventsByRun["child-1"].Add(
            new ActionEventDto(1, "act-0001", Now, ActionState.CopyingToStaging, ActionState.Finalized, "done", "Photos/a.jpg"));

        await vm.RefreshAsync();

        Assert.Equal(2, vm.Events.Count);
        Assert.Single(vm.LiveFileEvents);
        Assert.Equal(ActionState.Finalized, vm.LiveFileEvents[0].ToState);
        Assert.Contains("[Photos] done", vm.LatestActivityText);
    }

    [Fact]
    public async Task LoadGroup_StartsChildStatusRequestsConcurrently()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            Now,
            Now,
            JobStatus.Running,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto("child-1", "plan-a.json", "photos", "Photos", JobStatus.Running, null, Now),
                new JobGroupChildDto("child-2", "plan-b.json", "docs", "Docs", JobStatus.Running, null, Now)
            ]));
        client.JobStatuses["child-1"] = new JobStatusDto(
            "child-1", JobStatus.Running, Now, Now,
            TotalActions: 1, Approved: 1, CopyingToStaging: 1, DestinationVerifying: 0,
            Finalized: 0, Skipped: 0, Failed: 0, VerificationFailed: 0,
            IsPaused: false, IsCancelRequested: false);
        client.JobStatuses["child-2"] = new JobStatusDto(
            "child-2", JobStatus.Running, Now, Now,
            TotalActions: 1, Approved: 1, CopyingToStaging: 1, DestinationVerifying: 0,
            Finalized: 0, Skipped: 0, Failed: 0, VerificationFailed: 0,
            IsPaused: false, IsCancelRequested: false);
        client.JobStatusDelayGates["child-1"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.JobStatusDelayGates["child-2"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.JobStatusRequestedSignals["child-1"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.JobStatusRequestedSignals["child-2"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var vm = new JobDetailsViewModel(client);

        var load = vm.LoadGroupAsync("group-1");
        await client.JobStatusRequestedSignals["child-1"].Task.WaitAsync(TimeSpan.FromSeconds(2));

        await client.JobStatusRequestedSignals["child-2"].Task.WaitAsync(TimeSpan.FromSeconds(2));

        client.JobStatusDelayGates["child-1"].SetResult();
        client.JobStatusDelayGates["child-2"].SetResult();
        await load;
        Assert.Equal(2, vm.Status?.TotalActions);
    }

    [Fact]
    public async Task LoadGroup_AggregatesFinalizingChildStatus()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            Now,
            Now,
            JobStatus.Running,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto("child-1", "plan-a.json", "photos", "Photos", JobStatus.Running, null, Now),
                new JobGroupChildDto("child-2", "plan-b.json", "docs", "Docs", JobStatus.Completed, null, Now)
            ]));
        client.JobStatuses["child-1"] = new JobStatusDto(
            "child-1", JobStatus.Running, Now, Now,
            TotalActions: 2, Approved: 0, CopyingToStaging: 0, DestinationVerifying: 0,
            Finalized: 0, Skipped: 0, Failed: 0, VerificationFailed: 0,
            IsPaused: false, IsCancelRequested: false, Finalizing: 1);
        client.JobStatuses["child-2"] = new JobStatusDto(
            "child-2", JobStatus.Completed, Now, Now,
            TotalActions: 1, Approved: 0, CopyingToStaging: 0, DestinationVerifying: 0,
            Finalized: 1, Skipped: 0, Failed: 0, VerificationFailed: 0,
            IsPaused: false, IsCancelRequested: false);

        var vm = new JobDetailsViewModel(client);
        await vm.LoadGroupAsync("group-1");

        Assert.Equal(1, vm.CompletedActions);
        Assert.Equal(1, vm.ActiveActions);
        Assert.Equal(1, vm.PendingActions);
        Assert.Contains("Finishing=1", vm.PipelineText);
    }

    [Fact]
    public async Task LoadGroup_TracksSameRelativePathSeparatelyPerChildRun()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            Now,
            Now,
            JobStatus.Running,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto("child-1", "plan-a.json", "photos", "Photos", JobStatus.Running, null, Now),
                new JobGroupChildDto("child-2", "plan-b.json", "archive", "Archive", JobStatus.Running, null, Now)
            ]));
        client.JobStatuses["child-1"] = new JobStatusDto(
            "child-1", JobStatus.Running, Now, Now,
            TotalActions: 1, Approved: 1, CopyingToStaging: 1, DestinationVerifying: 0,
            Finalized: 0, Skipped: 0, Failed: 0, VerificationFailed: 0,
            IsPaused: false, IsCancelRequested: false);
        client.JobStatuses["child-2"] = new JobStatusDto(
            "child-2", JobStatus.Running, Now, Now,
            TotalActions: 1, Approved: 1, CopyingToStaging: 1, DestinationVerifying: 0,
            Finalized: 0, Skipped: 0, Failed: 0, VerificationFailed: 0,
            IsPaused: false, IsCancelRequested: false);
        client.EventsByRun["child-1"] =
        [
            new ActionEventDto(0, "act-0001", Now, ActionState.Approved, ActionState.CopyingToStaging, "copying photos", "shared.jpg")
        ];
        client.EventsByRun["child-2"] =
        [
            new ActionEventDto(0, "act-0001", Now, ActionState.Approved, ActionState.CopyingToStaging, "copying archive", "shared.jpg")
        ];

        var vm = new JobDetailsViewModel(client);
        await vm.LoadGroupAsync("group-1");

        Assert.Equal(2, vm.LiveFileEvents.Count);
        Assert.Equal(["Photos: shared.jpg", "Archive: shared.jpg"], vm.LiveFileEvents.Select(e => e.DisplayPath));
        Assert.Equal(["Photos", "Archive"], vm.LiveFileEvents.Select(e => e.Scope));
        Assert.All(vm.LiveFileEvents, row => Assert.Equal("shared.jpg", row.FilePath));
        Assert.Equal("copying photos", vm.LiveFileEvents[0].DisplayMessage);
        Assert.Equal("0 of 2 job actions complete", vm.ProgressText);

        client.EventsByRun["child-1"].Add(
            new ActionEventDto(1, "act-0001", Now.AddSeconds(1), ActionState.CopyingToStaging, ActionState.Finalized, "photos done", "shared.jpg"));

        await vm.RefreshAsync();

        Assert.Equal(2, vm.LiveFileEvents.Count);
        Assert.Equal(["Archive: shared.jpg", "Photos: shared.jpg"], vm.LiveFileEvents.Select(e => e.DisplayPath));
        Assert.Equal(ActionState.Finalized, vm.LiveFileEvents[1].ToState);
        Assert.Equal(ActionState.CopyingToStaging, vm.LiveFileEvents[0].ToState);
    }

    [Fact]
    public async Task GroupFolderAndIndividualReportFollowTheSelectedLaunch()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            Now,
            Now,
            JobStatus.Completed,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto("child-1", "plan-a.json", "photos", "Photos", JobStatus.Completed, null, Now),
                new JobGroupChildDto("child-2", "plan-b.json", "docs", "Docs", JobStatus.Completed, @"C:\Jobs\_groups\group-1\pair-002", Now)
            ],
            DisplayName: "Backup",
            JobDefinitionName: "backup"));
        client.JobStatuses["child-1"] = new JobStatusDto(
            "child-1", JobStatus.Completed, Now, Now,
            TotalActions: 1, Approved: 0, CopyingToStaging: 0, DestinationVerifying: 0,
            Finalized: 1, Skipped: 0, Failed: 0, VerificationFailed: 0,
            IsPaused: false, IsCancelRequested: false);
        client.JobStatuses["child-2"] = new JobStatusDto(
            "child-2", JobStatus.Completed, Now, Now,
            TotalActions: 1, Approved: 0, CopyingToStaging: 0, DestinationVerifying: 0,
            Finalized: 1, Skipped: 0, Failed: 0, VerificationFailed: 0,
            IsPaused: false, IsCancelRequested: false);

        var opener = new RecordingReportOpener();
        client.MarkdownReports[("child-2", false)] = "# Child report";
        var vm = new JobDetailsViewModel(client, opener);
        await vm.LoadGroupAsync("group-1");

        var docs = vm.GroupChildren[1];
        await vm.RefreshAsync();
        Assert.Same(docs, vm.GroupChildren[1]);
        await vm.OpenReportFolderCommand.ExecuteAsync(null);
        Assert.Equal(@"C:\Jobs\_groups\group-1", Assert.Single(opener.Folders));
        Assert.True(vm.HasReportFile);

        await docs.OpenReportCommand.ExecuteAsync(docs);
        await vm.LoadGroupAsync("missing-group");
        Assert.False(vm.OpenReportFolderCommand.CanExecute(null));
        Assert.False(docs.OpenReportCommand.CanExecute(docs));
        await vm.OpenChildReportAsync(docs);

        Assert.Equal(("child-2", false), Assert.Single(client.MarkdownRequests));
        Assert.Equal(("report.md", "# Child report"), Assert.Single(opener.Opened));
    }

    [Fact]
    public async Task FolderAccessFailureIsVisibleAndDoesNotRedirectToTheJobsRoot()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = Status(JobStatus.Completed);
        var opener = new RecordingReportOpener { FolderAvailable = false };
        var vm = new JobDetailsViewModel(client, opener);
        await vm.LoadAsync("run-1");
        vm.JobFolder = @"C:\Jobs\run-1";
        await vm.OpenReportFolderAsync();
        Assert.Contains("unavailable", vm.ReportOpenError);
        Assert.Equal(Path.Combine(vm.JobFolder, "reports"), Assert.Single(opener.Folders));
        vm.BeforeUserActionAsync = async ct => { await vm.LoadAsync("run-2", ct); return true; };
        await vm.OpenReportFolderAsync();
        Assert.Single(opener.Folders);
        Assert.Null(vm.ReportOpenError);
    }

    [Fact]
    public async Task LateVerificationCancelReplyCannotOverwriteTheNextSelection()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new FakeOrchestratorControlClient { CancelTaskResponse = gate };
        foreach (var id in new[] { "verify-1", "verify-2" })
            client.WizardTasks.Add(new WizardTaskDto(id, "DeepVerification", "Running", Now, Now, null,
                new WizardTaskProgressDto("Running", 0, 0, 0, null), null, null, null, null));
        var vm = new JobDetailsViewModel(client);
        await vm.LoadDeepVerificationAsync("verify-1");
        var pending = vm.CancelAsync();
        Assert.False(pending.IsCompleted);
        await vm.LoadDeepVerificationAsync("verify-2");
        gate.SetResult();
        await pending;
        Assert.Equal("verify-2", vm.DeepVerificationTask?.TaskId);
        Assert.Equal("Running", vm.DeepVerificationTask?.Status);
        Assert.Equal(["verify-1"], client.WizardTaskCancelCalls);
    }

    [Fact]
    public async Task OpenReport_UsesTheDeepVerificationTaskWhenItsResultIsPublished()
    {
        var client = new FakeOrchestratorControlClient();
        var result = new DeepVerificationResultDto("verify-1", @"X:\private", @"X:\private\deep-verification.md",
            @"X:\private\deep-verification.json", 1, 0, 0, 0, 0, 0, 0, 0, 0);
        client.WizardTasks.Add(new WizardTaskDto("verify-1", "DeepVerification", "Succeeded", Now, Now, Now,
            new WizardTaskProgressDto("Complete", 0, 0, 0, null), null, null, null, result));
        client.MarkdownReports[("verify-1", true)] = "# Verification report";
        var opener = new RecordingReportOpener();
        var vm = new JobDetailsViewModel(client, opener);
        await vm.LoadDeepVerificationAsync("verify-1");

        await vm.OpenReportFileAsync();
        await vm.OpenReportFolderAsync();

        Assert.Equal(result.OutputFolder, Assert.Single(opener.Folders));
        Assert.True(vm.HasReportFile);
        Assert.Null(vm.ReportOpenError);
        Assert.Equal(("verify-1", true), Assert.Single(client.MarkdownRequests));
        Assert.Equal(("deep-verification.md", "# Verification report"), Assert.Single(opener.Opened));
    }

    [Fact]
    public async Task GroupPauseResumeAndCancel_CallGroupControlEndpoints()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            Now,
            Now,
            JobStatus.Running,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto("child-1", "plan-a.json", "photos", "Photos", JobStatus.Running, @"C:\Jobs\child-1", Now)
            ],
            DisplayName: "Backup",
            JobDefinitionName: "backup"));
        client.JobStatuses["child-1"] = new JobStatusDto(
            "child-1", JobStatus.Running, Now, Now,
            TotalActions: 1, Approved: 1, CopyingToStaging: 0, DestinationVerifying: 0,
            Finalized: 0, Skipped: 0, Failed: 0, VerificationFailed: 0,
            IsPaused: false, IsCancelRequested: false);

        var vm = new JobDetailsViewModel(client);
        await vm.LoadGroupAsync("group-1");

        Assert.True(vm.CanPause);
        Assert.True(vm.CanCancel);

        await vm.PauseAsync();
        client.JobStatuses["child-1"] = client.JobStatuses["child-1"] with { IsPaused = true };
        await vm.RefreshAsync();
        await vm.ResumeAsync();
        await vm.CancelAsync();

        Assert.Equal(["group-1"], client.PauseGroupCalls);
        Assert.Equal(["group-1"], client.ResumeGroupCalls);
        Assert.Equal(["group-1"], client.CancelGroupCalls);
        Assert.Empty(client.PauseCalls);
        Assert.Empty(client.ResumeCalls);
        Assert.Empty(client.CancelCalls);
    }

    [Fact]
    public async Task ReviewPlan_RaisesSelectedRunId()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = Status(JobStatus.Completed);
        var vm = new JobDetailsViewModel(client);
        string? requestedRunId = null;
        vm.ReviewPlanRequested += (_, runId) => requestedRunId = runId;

        await vm.LoadAsync("run-1");
        vm.ReviewPlan();

        Assert.Equal("run-1", requestedRunId);
    }

    [Fact]
    public async Task PauseAndResume_RoundTripThroughClient()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = Status(JobStatus.Running);
        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");

        Assert.True(vm.CanPause);
        await vm.PauseAsync();
        Assert.Equal(["run-1"], client.PauseCalls);
    }

    [Theory]
    [InlineData("Cancel", false)]
    [InlineData("Cancel", true)]
    [InlineData("Pause", false)]
    [InlineData("Resume", false)]
    public async Task SelectionDuringSaveInvalidatesControl(string command, bool returnToOriginal)
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = Status(JobStatus.Running) with { IsPaused = command == "Resume" };
        client.JobStatuses["run-2"] = client.JobStatuses["run-1"] with { RunId = "run-2" };
        var saving = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.JobStatusDelayGates["run-2"] = reading;
        var vm = new JobDetailsViewModel(client) { BeforeUserActionAsync = _ => saving.Task };
        await vm.LoadAsync("run-1");
        var pending = command switch
        {
            "Pause" => vm.PauseAsync(),
            "Resume" => vm.ResumeAsync(),
            _ => vm.CancelAsync()
        };
        Assert.False(pending.IsCompleted);
        var loading = vm.LoadAsync("run-2");
        Assert.Null(vm.Status);
        Assert.False(vm.CanCancel || vm.CanResume || vm.CanPause);
        reading.SetResult();
        await loading;
        if (returnToOriginal)
            await vm.LoadAsync("run-1");
        saving.SetResult(true);
        await pending;
        Assert.Empty(client.CancelCalls);
        Assert.Empty(client.PauseCalls);
        Assert.Empty(client.ResumeCalls);
    }

    [Fact]
    public async Task Cancel_CallsClientCancel()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = Status(JobStatus.Running);
        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");
        await vm.CancelAsync();
        Assert.Equal(["run-1"], client.CancelCalls);
    }

    [Fact]
    public void StatusChange_NotifiesRunControlCommands()
    {
        var client = new FakeOrchestratorControlClient();
        var vm = new JobDetailsViewModel(client);
        var changedProperties = new List<string?>();
        var pauseCanExecuteChanged = 0;
        var resumeCanExecuteChanged = 0;
        var cancelCanExecuteChanged = 0;

        vm.PropertyChanged += (_, e) => changedProperties.Add(e.PropertyName);
        vm.PauseCommand.CanExecuteChanged += (_, _) => pauseCanExecuteChanged++;
        vm.ResumeCommand.CanExecuteChanged += (_, _) => resumeCanExecuteChanged++;
        vm.CancelCommand.CanExecuteChanged += (_, _) => cancelCanExecuteChanged++;

        vm.Status = Status(JobStatus.Running);

        Assert.Contains(nameof(vm.CanPause), changedProperties);
        Assert.Contains(nameof(vm.CanResume), changedProperties);
        Assert.Contains(nameof(vm.CanCancel), changedProperties);
        Assert.True(pauseCanExecuteChanged > 0);
        Assert.True(resumeCanExecuteChanged > 0);
        Assert.True(cancelCanExecuteChanged > 0);
        Assert.True(vm.PauseCommand.CanExecute(null));
        Assert.False(vm.ResumeCommand.CanExecute(null));
        Assert.True(vm.CancelCommand.CanExecute(null));
    }

    [Fact]
    public async Task TerminalJob_CannotPauseResumeOrCancel()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = Status(JobStatus.Completed);
        var vm = new JobDetailsViewModel(client);
        await vm.LoadAsync("run-1");
        Assert.False(vm.CanPause);
        Assert.False(vm.CanResume);
        Assert.False(vm.CanCancel);
    }

    [Fact]
    public async Task RunAgain_RaisesSelectedRunId()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobStatuses["run-1"] = Status(JobStatus.Completed);
        var vm = new JobDetailsViewModel(client);
        string? requestedRunId = null;
        vm.RunAgainRequested += (_, runId) => requestedRunId = runId;

        await vm.LoadAsync("run-1");
        vm.BeforeUserActionAsync = _ => Task.FromResult(false);
        await vm.RunAgainAsync();
        Assert.Null(requestedRunId);
        vm.BeforeUserActionAsync = _ => Task.FromResult(true);
        await vm.RunAgainAsync();

        Assert.Equal("run-1", requestedRunId);
    }

    private static RunReport MakeReport() => new()
    {
        RunId = "run-1",
        GeneratedAt = Now,
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        LeftRoot = "L",
        RightRoot = "R",
        Summary = new RunReportSummary
        {
            Planned = 1, Finalized = 1, Skipped = 0, Failed = 0, VerificationFailed = 0
        }
    };
}
