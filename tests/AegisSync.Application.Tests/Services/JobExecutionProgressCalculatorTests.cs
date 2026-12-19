namespace AegisSync.Application.Tests;

// Checks projected copy and verification progress, including missing rate history.
public sealed class JobExecutionProgressCalculatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 30, 12, 0, 0, TimeSpan.Zero);
    private const long MiB = 1024L * 1024L;

    [Fact]
    public async Task DroppedTerminalCheckpointLeavesJournalAndPreviousSampleIntact()
    {
        var job = Job(CopyAction("one", MiB));
        var store = new DropFinalCheckpoint();
        var tracked = new JobHandle
        {
            RunId = job.RunId, JobFolder = job.JobFolder, Metadata = job.Metadata, Plan = job.Plan,
            EventLog = new ProgressTrackingActionEventLog(job.EventLog, job.Plan, store)
        };
        await AppendFinalizedCopyAsync(tracked, "one", Now, Now.AddSeconds(1), MiB);
        await tracked.EventLog.FlushAsync(TestContext.Current.CancellationToken);
        Assert.True(store.Dropped);
        Assert.Equal(0, store.Last!.Count(ActionState.Finalized));
        Assert.Equal(1, store.Last.Count(ActionState.CopyingToStaging) + store.Last.Count(ActionState.CopiedToStaging)
            + store.Last.Count(ActionState.DestinationVerifying));
        Assert.Equal(ActionState.Finalized, Assert.IsType<FakeActionEventLog>(job.EventLog).Events[^1].ToState);
    }

    // Keep an independent copy of the previous sample as an atomic file replacement would.
    private sealed class DropFinalCheckpoint : IJobProgressCheckpointStore
    {
        public JobProgressCheckpoint? Last { get; private set; }
        public bool Dropped { get; private set; }
        public Task<JobProgressCheckpoint?> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Last);
        public Task WriteAsync(JobProgressCheckpoint checkpoint, CancellationToken cancellationToken)
        {
            if (checkpoint.Count(ActionState.Finalized) > 0)
            {
                Dropped = true;
                throw new IOException("Final checkpoint unavailable.");
            }
            Last = checkpoint with { Counts = [.. checkpoint.Counts] };
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task CalculateAsync_NoCopyWork_ReturnsEmptyProgress()
    {
        var job = Job(new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("note.txt"),
            Type = SyncActionType.Skip,
            Reason = ActionReason.Same,
            Approval = PlanActionApproval.Ignore
        });

        var progress = await JobExecutionProgressCalculator.CalculateAsync(job, Now);

        Assert.Equal(0, progress.TotalCopyBytes);
        Assert.Equal(0, progress.CopiedBytes);
        Assert.Equal(0, progress.RemainingCopyBytes);
        Assert.Null(progress.CurrentMegabytesPerSecond);
        Assert.Null(progress.OneMinuteAverageMegabytesPerSecond);
        Assert.Equal(0, progress.CautiousEtaSeconds);
        Assert.Equal(ProgressEstimateSource.None, progress.EtaEstimateSource);
    }

    [Fact]
    public void FromPendingPlan_WithoutHistoryKeepsEtaUnavailable()
    {
        var plan = Plan(CopyAction("act-0001", 100 * MiB));

        var progress = JobExecutionProgressCalculator.FromPendingPlan(plan);

        Assert.Equal(100 * MiB, progress.TotalCopyBytes);
        Assert.Equal(0, progress.CopiedBytes);
        Assert.Equal(100 * MiB, progress.RemainingCopyBytes);
        Assert.Equal(100 * MiB, progress.TotalVerifyBytes);
        Assert.Equal(0, progress.VerifiedBytes);
        Assert.Equal(100 * MiB, progress.RemainingVerifyBytes);
        Assert.Null(progress.CautiousEtaSeconds);
        Assert.Equal(EstimateConfidence.None, progress.EtaConfidence);
        Assert.Equal(ProgressEstimateSource.None, progress.EtaEstimateSource);
        Assert.Null(progress.HistoricalSampleCount);
    }

    [Fact]
    public void FromPendingPlan_WithHistoricalRatesSeedsCautiousEta()
    {
        var plan = Plan(CopyAction("act-0001", 100 * MiB));
        var history = History(
            copyRate: 10 * MiB,
            verifyRate: 5 * MiB,
            actionOverhead: 2,
            sampleCount: 4);

        var progress = JobExecutionProgressCalculator.FromPendingPlan(plan, history);

        Assert.Equal(100 * MiB, progress.TotalCopyBytes);
        Assert.Equal(100 * MiB, progress.RemainingCopyBytes);
        Assert.Equal(100 * MiB, progress.TotalVerifyBytes);
        Assert.Equal(100 * MiB, progress.RemainingVerifyBytes);
        Assert.Equal(32, progress.CautiousEtaSeconds);
        Assert.Equal(EstimateConfidence.Low, progress.EtaConfidence);
        Assert.Equal(16, progress.CautiousEtaLowerBoundSeconds);
        Assert.Equal(64, progress.CautiousEtaUpperBoundSeconds);
        Assert.Equal(ProgressEstimateSource.Historical, progress.EtaEstimateSource);
        Assert.Equal(4, progress.HistoricalSampleCount);
    }

    [Fact]
    public async Task CalculateAsync_UsesRecentCopiedSegmentForCurrentAndAverageRates()
    {
        var job = Job(
            CopyAction("act-0001", 100 * MiB),
            CopyAction("act-0002", 100 * MiB));
        await AppendCopyAsync(job, "act-0001", Now.AddSeconds(-20), Now.AddSeconds(-10), 100 * MiB);

        var progress = await JobExecutionProgressCalculator.CalculateAsync(job, Now);

        Assert.Equal(200 * MiB, progress.TotalCopyBytes);
        Assert.Equal(100 * MiB, progress.CopiedBytes);
        Assert.Equal(100 * MiB, progress.RemainingCopyBytes);
        Assert.Equal(10, progress.CurrentMegabytesPerSecond);
        Assert.Equal(10, progress.OneMinuteAverageMegabytesPerSecond);
        Assert.Equal(10, progress.AverageWindowSeconds);
        Assert.Null(progress.CautiousEtaSeconds);
        Assert.Equal(200 * MiB, progress.TotalVerifyBytes);
        Assert.Equal(0, progress.VerifiedBytes);
        Assert.Equal(200 * MiB, progress.RemainingVerifyBytes);
        Assert.Equal(EstimateConfidence.None, progress.EtaConfidence);
        Assert.Equal(Now.AddSeconds(-10), progress.LastSampleAt);
        Assert.False(progress.IsProgressStale);
    }

    [Fact]
    public async Task CalculateAsync_StaleCurrentSampleKeepsAverageButClearsCurrentAndEta()
    {
        var job = Job(
            CopyAction("act-0001", 100 * MiB),
            CopyAction("act-0002", 100 * MiB));
        await AppendCopyAsync(job, "act-0001", Now.AddSeconds(-50), Now.AddSeconds(-40), 100 * MiB);

        var progress = await JobExecutionProgressCalculator.CalculateAsync(job, Now);

        Assert.Null(progress.CurrentMegabytesPerSecond);
        Assert.Equal(10, progress.OneMinuteAverageMegabytesPerSecond);
        Assert.Equal(10, progress.AverageWindowSeconds);
        Assert.Null(progress.CautiousEtaSeconds);
        Assert.True(progress.IsProgressStale);
    }

    [Fact]
    public async Task CalculateAsync_IncludesActiveCopyProgressSample()
    {
        var job = Job(CopyAction("act-0001", 100 * MiB));
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = Now.AddSeconds(-5),
            FromState = ActionState.Approved,
            ToState = ActionState.CopyingToStaging,
            Message = "Streaming source to destination-volume staging."
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = Now.AddSeconds(-1),
            FromState = ActionState.CopyingToStaging,
            ToState = ActionState.CopyingToStaging,
            Message = "Copy progress: 50.0 MB of 100.0 MB staged.",
            Details = new Dictionary<string, string>
            {
                ["bytesCopied"] = (50 * MiB).ToString(),
                ["totalBytes"] = (100 * MiB).ToString()
            }
        });

        var progress = await JobExecutionProgressCalculator.CalculateAsync(job, Now);

        Assert.Equal(100 * MiB, progress.TotalCopyBytes);
        Assert.Equal(50 * MiB, progress.CopiedBytes);
        Assert.Equal(50 * MiB, progress.RemainingCopyBytes);
        Assert.Equal(12.5, progress.CurrentMegabytesPerSecond);
        Assert.Equal(12.5, progress.OneMinuteAverageMegabytesPerSecond);
        Assert.Equal(4, progress.AverageWindowSeconds);
        Assert.Null(progress.CautiousEtaSeconds);
        Assert.Equal(100 * MiB, progress.TotalVerifyBytes);
        Assert.Equal(0, progress.VerifiedBytes);
        Assert.Equal(100 * MiB, progress.RemainingVerifyBytes);
        Assert.Equal(EstimateConfidence.None, progress.EtaConfidence);
        Assert.False(progress.IsProgressStale);
    }

    [Fact]
    public async Task CalculateAsync_IncludesActiveVerificationProgressSampleAndEtaRange()
    {
        var job = Job(CopyAction("act-0001", 100 * MiB));
        await AppendCopyAsync(job, "act-0001", Now.AddSeconds(-20), Now.AddSeconds(-10), 100 * MiB);
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = Now.AddSeconds(-5),
            FromState = ActionState.CopiedToStaging,
            ToState = ActionState.DestinationVerifying,
            Message = "Awaiting endpoint result."
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = Now.AddSeconds(-1),
            FromState = ActionState.DestinationVerifying,
            ToState = ActionState.DestinationVerifying,
            Message = "Verification progress: 40.0 MB of 100.0 MB checked.",
            Details = new Dictionary<string, string>
            {
                ["verifyBytes"] = (40 * MiB).ToString(),
                ["verifyTotalBytes"] = (100 * MiB).ToString()
            }
        });

        var progress = await JobExecutionProgressCalculator.CalculateAsync(job, Now);

        Assert.Equal(100 * MiB, progress.TotalVerifyBytes);
        Assert.Equal(40 * MiB, progress.VerifiedBytes);
        Assert.Equal(60 * MiB, progress.RemainingVerifyBytes);
        Assert.Equal(10, progress.CurrentVerifyMegabytesPerSecond);
        Assert.Equal(10, progress.OneMinuteVerifyMegabytesPerSecond);
        Assert.Equal(6, progress.CautiousEtaSeconds);
        Assert.Equal(EstimateConfidence.Low, progress.EtaConfidence);
        Assert.Equal(3, progress.CautiousEtaLowerBoundSeconds);
        Assert.Equal(12, progress.CautiousEtaUpperBoundSeconds);
        Assert.Equal(Now.AddSeconds(-1), progress.LastSampleAt);
    }

    [Fact]
    public async Task CalculateAsync_AveragesThroughputTimeWithinLastMinute()
    {
        var job = Job(CopyAction("act-0001", 120 * MiB));
        await AppendCopyAsync(job, "act-0001", Now.AddSeconds(-90), Now.AddSeconds(-30), 120 * MiB);

        var progress = await JobExecutionProgressCalculator.CalculateAsync(job, Now);

        Assert.Equal(30, progress.AverageWindowSeconds);
        Assert.Equal(2, progress.OneMinuteAverageMegabytesPerSecond);
    }

    [Fact]
    public async Task CalculateAsync_UsesActionCadenceWhenCopyEtaIsTooOptimistic()
    {
        var actions = Enumerable.Range(1, 10)
            .Select(i => CopyAction($"act-{i:0000}", 100 * MiB))
            .ToArray();
        var job = Job(actions);
        await AppendFinalizedCopyAsync(job, "act-0001", Now.AddSeconds(-31), Now.AddSeconds(-30), 100 * MiB);
        await AppendFinalizedCopyAsync(job, "act-0002", Now.AddSeconds(-21), Now.AddSeconds(-20), 100 * MiB);
        await AppendFinalizedCopyAsync(job, "act-0003", Now.AddSeconds(-11), Now.AddSeconds(-10), 100 * MiB);
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0004",
            Timestamp = Now.AddSeconds(-2),
            FromState = ActionState.Approved,
            ToState = ActionState.CopyingToStaging,
            Message = "Streaming source to destination-volume staging."
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0004",
            Timestamp = Now.AddSeconds(-1),
            FromState = ActionState.CopyingToStaging,
            ToState = ActionState.CopyingToStaging,
            Message = "Copy progress: 50.0 MB of 100.0 MB staged.",
            Details = new Dictionary<string, string>
            {
                ["bytesCopied"] = (50 * MiB).ToString(),
                ["totalBytes"] = (100 * MiB).ToString()
            }
        });

        var progress = await JobExecutionProgressCalculator.CalculateAsync(job, Now);

        Assert.Equal(650 * MiB, progress.RemainingCopyBytes);
        Assert.InRange(progress.CautiousEtaSeconds ?? 0, 60, 90);
    }

    [Fact]
    public async Task CalculateAsync_UsesObservedTotalWhenPlanSizeIsMissing()
    {
        var job = Job(CopyAction("act-0001", bytes: 0) with { ExpectedSizeBytes = null });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = Now.AddSeconds(-5),
            FromState = ActionState.Approved,
            ToState = ActionState.CopyingToStaging
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = Now.AddSeconds(-1),
            FromState = ActionState.CopyingToStaging,
            ToState = ActionState.CopyingToStaging,
            Details = new Dictionary<string, string>
            {
                ["bytesCopied"] = (25 * MiB).ToString(),
                ["totalBytes"] = (100 * MiB).ToString()
            }
        });

        var progress = await JobExecutionProgressCalculator.CalculateAsync(job, Now);

        Assert.Equal(100 * MiB, progress.TotalCopyBytes);
        Assert.Equal(25 * MiB, progress.CopiedBytes);
        Assert.Equal(75 * MiB, progress.RemainingCopyBytes);
    }

    [Fact]
    public async Task CalculateAsync_TerminalSkippedCopyDoesNotRemainInEta()
    {
        var job = Job(
            CopyAction("act-0001", 100 * MiB),
            CopyAction("act-0002", 100 * MiB));
        await AppendCopyAsync(job, "act-0001", Now.AddSeconds(-20), Now.AddSeconds(-10), 100 * MiB);
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = Now.AddSeconds(-9),
            FromState = ActionState.CopiedToStaging,
            ToState = ActionState.DestinationVerifying,
            Message = "Awaiting endpoint result."
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = Now.AddSeconds(-8),
            FromState = ActionState.DestinationVerifying,
            ToState = ActionState.Finalized,
            Message = "Endpoint finalized."
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0002",
            Timestamp = Now.AddSeconds(-5),
            FromState = ActionState.Approved,
            ToState = ActionState.Skipped,
            Message = "Source missing at execution time."
        });

        var progress = await JobExecutionProgressCalculator.CalculateAsync(job, Now);

        Assert.Equal(200 * MiB, progress.TotalCopyBytes);
        Assert.Equal(100 * MiB, progress.CopiedBytes);
        Assert.Equal(0, progress.RemainingCopyBytes);
        Assert.Equal(0, progress.CautiousEtaSeconds);
        Assert.False(progress.IsProgressStale);
    }

    [Fact]
    public void Aggregate_SumsGroupProgressAndUsesCautiousEta()
    {
        var progress = JobExecutionProgressAggregator.Aggregate(
        [
            new JobExecutionProgressDto(
                TotalCopyBytes: 100 * MiB,
                CopiedBytes: 25 * MiB,
                RemainingCopyBytes: 75 * MiB,
                CurrentMegabytesPerSecond: 25,
                OneMinuteAverageMegabytesPerSecond: 10,
                CautiousEtaSeconds: 8,
                LastSampleAt: Now.AddSeconds(-5)),
            new JobExecutionProgressDto(
                TotalCopyBytes: 50 * MiB,
                CopiedBytes: 50 * MiB,
                RemainingCopyBytes: 0,
                CurrentMegabytesPerSecond: 5,
                OneMinuteAverageMegabytesPerSecond: 4,
                CautiousEtaSeconds: 0,
                LastSampleAt: Now.AddSeconds(-1))
        ]);

        Assert.NotNull(progress);
        Assert.Equal(150 * MiB, progress!.TotalCopyBytes);
        Assert.Equal(75 * MiB, progress.CopiedBytes);
        Assert.Equal(75 * MiB, progress.RemainingCopyBytes);
        Assert.Equal(30, progress.CurrentMegabytesPerSecond);
        Assert.Equal(14, progress.OneMinuteAverageMegabytesPerSecond);
        Assert.Equal(8, progress.CautiousEtaSeconds);
        Assert.Equal(EstimateConfidence.None, progress.EtaConfidence);
        Assert.Null(progress.CautiousEtaLowerBoundSeconds);
        Assert.Null(progress.CautiousEtaUpperBoundSeconds);
        Assert.Equal(Now.AddSeconds(-1), progress.LastSampleAt);
        Assert.False(progress.IsProgressStale);
    }

    [Fact]
    public void Aggregate_SuppressesEtaWhenAnyRemainingChildProgressIsStale()
    {
        var progress = JobExecutionProgressAggregator.Aggregate(
        [
            new JobExecutionProgressDto(
                TotalCopyBytes: 100 * MiB,
                CopiedBytes: 25 * MiB,
                RemainingCopyBytes: 75 * MiB,
                CurrentMegabytesPerSecond: null,
                OneMinuteAverageMegabytesPerSecond: 10,
                CautiousEtaSeconds: null,
                LastSampleAt: Now.AddSeconds(-30),
                IsProgressStale: true),
            new JobExecutionProgressDto(
                TotalCopyBytes: 50 * MiB,
                CopiedBytes: 25 * MiB,
                RemainingCopyBytes: 25 * MiB,
                CurrentMegabytesPerSecond: 5,
                OneMinuteAverageMegabytesPerSecond: 4,
                CautiousEtaSeconds: 5,
                LastSampleAt: Now.AddSeconds(-1))
        ]);

        Assert.NotNull(progress);
        Assert.Equal(150 * MiB, progress!.TotalCopyBytes);
        Assert.Equal(50 * MiB, progress.CopiedBytes);
        Assert.Equal(100 * MiB, progress.RemainingCopyBytes);
        Assert.Equal(5, progress.CurrentMegabytesPerSecond);
        Assert.Equal(14, progress.OneMinuteAverageMegabytesPerSecond);
        Assert.Null(progress.CautiousEtaSeconds);
        Assert.True(progress.IsProgressStale);
    }

    [Fact]
    public void Aggregate_DoesNotUseCompletedChildEtaWhenRemainingAggregateNeedsUnknownVerifyRate()
    {
        var progress = JobExecutionProgressAggregator.Aggregate(
        [
            new JobExecutionProgressDto(
                TotalCopyBytes: 100 * MiB,
                CopiedBytes: 100 * MiB,
                RemainingCopyBytes: 0,
                CurrentMegabytesPerSecond: null,
                OneMinuteAverageMegabytesPerSecond: null,
                CautiousEtaSeconds: 0,
                LastSampleAt: Now.AddSeconds(-1),
                TotalVerifyBytes: 100 * MiB,
                VerifiedBytes: 100 * MiB,
                RemainingVerifyBytes: 0),
            new JobExecutionProgressDto(
                TotalCopyBytes: 100 * MiB,
                CopiedBytes: 50 * MiB,
                RemainingCopyBytes: 50 * MiB,
                CurrentMegabytesPerSecond: 10,
                OneMinuteAverageMegabytesPerSecond: 8,
                CautiousEtaSeconds: null,
                LastSampleAt: Now.AddSeconds(-1),
                TotalVerifyBytes: 100 * MiB,
                VerifiedBytes: 0,
                RemainingVerifyBytes: 100 * MiB)
        ]);

        Assert.NotNull(progress);
        Assert.Equal(50 * MiB, progress!.RemainingCopyBytes);
        Assert.Equal(100 * MiB, progress.RemainingVerifyBytes);
        Assert.Null(progress.CautiousEtaSeconds);
        Assert.NotEqual(0, progress.CautiousEtaSeconds);
    }

    [Fact]
    public void Aggregate_PropagatesHistoricalEstimateSourceAndWeakestConfidence()
    {
        var progress = JobExecutionProgressAggregator.Aggregate(
        [
            new JobExecutionProgressDto(
                TotalCopyBytes: 100 * MiB,
                CopiedBytes: 0,
                RemainingCopyBytes: 100 * MiB,
                CurrentMegabytesPerSecond: null,
                OneMinuteAverageMegabytesPerSecond: null,
                CautiousEtaSeconds: 30,
                LastSampleAt: null,
                TotalVerifyBytes: 100 * MiB,
                RemainingVerifyBytes: 100 * MiB,
                EtaConfidence: EstimateConfidence.Low,
                EtaEstimateSource: ProgressEstimateSource.Historical,
                HistoricalSampleCount: 3),
            new JobExecutionProgressDto(
                TotalCopyBytes: 50 * MiB,
                CopiedBytes: 25 * MiB,
                RemainingCopyBytes: 25 * MiB,
                CurrentMegabytesPerSecond: 5,
                OneMinuteAverageMegabytesPerSecond: 5,
                CautiousEtaSeconds: 5,
                LastSampleAt: Now.AddSeconds(-1),
                TotalVerifyBytes: 50 * MiB,
                RemainingVerifyBytes: 50 * MiB,
                EtaConfidence: EstimateConfidence.Medium,
                EtaEstimateSource: ProgressEstimateSource.Live)
        ]);

        Assert.NotNull(progress);
        Assert.Equal(EstimateConfidence.Low, progress!.EtaConfidence);
        Assert.Equal(ProgressEstimateSource.Mixed, progress.EtaEstimateSource);
        Assert.Equal(3, progress.HistoricalSampleCount);
    }

    private static async Task AppendCopyAsync(
        JobHandle job,
        string actionId,
        DateTimeOffset startedAt,
        DateTimeOffset endedAt,
        long bytes)
    {
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = actionId,
            Timestamp = startedAt,
            FromState = ActionState.Approved,
            ToState = ActionState.CopyingToStaging,
            Message = "Streaming source to destination-volume staging."
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = actionId,
            Timestamp = endedAt,
            FromState = ActionState.CopyingToStaging,
            ToState = ActionState.CopiedToStaging,
            Message = $"Staged {bytes} bytes; hash=abc.",
            Details = new Dictionary<string, string> { ["bytes"] = bytes.ToString() }
        });
    }

    private static async Task AppendFinalizedCopyAsync(
        JobHandle job,
        string actionId,
        DateTimeOffset startedAt,
        DateTimeOffset copiedAt,
        long bytes)
    {
        await AppendCopyAsync(job, actionId, startedAt, copiedAt, bytes);
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = actionId,
            Timestamp = copiedAt.AddMilliseconds(100),
            FromState = ActionState.CopiedToStaging,
            ToState = ActionState.DestinationVerifying,
            Message = "Awaiting endpoint result."
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = actionId,
            Timestamp = copiedAt.AddMilliseconds(200),
            FromState = ActionState.DestinationVerifying,
            ToState = ActionState.Finalized,
            Message = "Endpoint finalized."
        });
    }

    private static SyncAction CopyAction(string id, long bytes) => new()
    {
        ActionId = id,
        RelativePath = RelativeFilePath.Parse($"{id}.bin"),
        Type = SyncActionType.CopyNew,
        Reason = ActionReason.MissingRight,
        ExpectedSizeBytes = bytes
    };

    private static SyncPlan Plan(params SyncAction[] actions) => new()
    {
        RunIdCandidate = "run-1",
        LeftRoot = @"C:\left",
        RightRoot = @"D:\right",
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        GeneratedAt = Now,
        Actions = actions
    };

    private static PerformanceHistoryRecord History(
        double copyRate,
        double verifyRate,
        double actionOverhead,
        int sampleCount) =>
        new(
            SchemaVersion: PerformanceHistoryPolicy.SchemaVersion,
            Key: new PerformanceHistoryKey(
                ProfileId: "profile-1",
                FolderPairId: "pair-1",
                SyncDirection: "OneWayLeftToRight",
                SourceEndpointId: "firebird",
                DestinationEndpointId: "aegis",
                SourceRootIdentity: "source-root-1",
                DestinationRootIdentity: "destination-root-1",
                HashAlgorithm: "SHA256",
                TransferMode: "EndpointStaged"),
            SampleCount: sampleCount,
            LastUpdatedUtc: Now.AddDays(-1),
            LastRunId: "run-history",
            CopyThroughputBytesPerSecondEma: copyRate,
            VerifyThroughputBytesPerSecondEma: verifyRate,
            ActionOverheadSecondsEma: actionOverhead,
            FinalizationOverheadSecondsEma: null,
            LastRunWasAnomalous: false);

    private static JobHandle Job(params SyncAction[] actions) => new()
    {
        RunId = "run-1",
        JobFolder = @"C:\jobs\run-1",
        Metadata = new JobMetadata { RunId = "run-1", CreatedAt = Now },
        Plan = Plan(actions),
        EventLog = new FakeActionEventLog()
    };
}
