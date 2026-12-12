namespace AegisSync.Application.Tests;

// Checks that endpoint evidence and action history appear in the report.
public sealed class ReportBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 4, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task BuildAsync_EndpointCoordinatedEvents_PopulatesTopologyMetadata()
    {
        var job = Job();
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = Now,
            FromState = ActionState.Approved,
            ToState = ActionState.CopyingToStaging,
            Details = new Dictionary<string, string>
            {
                ["sourceEndpointId"] = "firebird",
                ["destinationEndpointId"] = "aegis"
            }
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = Now.AddSeconds(1),
            FromState = ActionState.CopiedToStaging,
            ToState = ActionState.DestinationVerifying,
            Details = new Dictionary<string, string>
            {
                ["destinationEndpointId"] = "aegis"
            }
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = Now.AddSeconds(2),
            FromState = ActionState.Finalizing,
            ToState = ActionState.Finalized,
            Details = new Dictionary<string, string>
            {
                ["actualHash"] = "abc"
            }
        });

        var report = await new ReportBuilder(new FakeClock(Now)).BuildAsync(job);

        Assert.NotNull(report.Topology);
        Assert.Equal("Orchestrator", report.Topology!.CoordinatorRole);
        Assert.Equal("EndpointCoordinated", report.Topology.ExecutionModel);
        Assert.Equal(["firebird"], report.Topology.SourceEndpointIds);
        Assert.Equal(["aegis"], report.Topology.DestinationEndpointIds);
    }

    [Fact]
    public void PerformanceSummaryBuilder_WithObservation_BuildsAuditableSummary()
    {
        var key = HistoryKey();
        var observation = new PerformanceObservation(
            key,
            RunId: "run-1",
            StartedAtUtc: Now,
            CompletedAtUtc: Now.AddSeconds(90),
            CompletedFileActions: 8,
            FailedFileActions: 0,
            WasCancelled: false,
            CopyBytes: 512L * 1024L * 1024L,
            CopySeconds: 8,
            VerifyBytes: 512L * 1024L * 1024L,
            VerifySeconds: 4,
            ActionOverheadSeconds: 0.2,
            FinalizationOverheadSeconds: 0.1);

        var summary = new RunReportPerformanceSummaryBuilder()
            .Build([observation], new Dictionary<PerformanceHistoryKey, PerformanceHistoryRecord?>(), Now);

        Assert.NotNull(summary);
        Assert.Equal(90, summary!.TotalElapsedSeconds);
        Assert.Equal(512L * 1024L * 1024L, summary.CopyBytes);
        Assert.Equal(512L * 1024L * 1024L, summary.VerifiedBytes);
        Assert.Equal(8, summary.FilesCompleted);
        Assert.Equal(64L * 1024L * 1024L, summary.AverageCopyThroughputBytesPerSecond);
        Assert.Equal(128L * 1024L * 1024L, summary.AverageEndpointVerificationThroughputBytesPerSecond);
        Assert.Equal(0.2, summary.AverageActionOverheadSeconds);
        Assert.Null(summary.HistoricalComparison);
        Assert.False(summary.IsAnomalous);
    }

    [Fact]
    public void PerformanceSummaryBuilder_WithAnomalousObservation_MarksAnomalyAndComparison()
    {
        var key = HistoryKey();
        var existing = new PerformanceHistoryRecord(
            PerformanceHistoryPolicy.SchemaVersion,
            key,
            SampleCount: 4,
            LastUpdatedUtc: Now.AddDays(-1),
            LastRunId: "previous-run",
            CopyThroughputBytesPerSecondEma: 10L * 1024L * 1024L,
            VerifyThroughputBytesPerSecondEma: null,
            ActionOverheadSecondsEma: null,
            FinalizationOverheadSecondsEma: null,
            LastRunWasAnomalous: false);
        var observation = new PerformanceObservation(
            key,
            RunId: "run-1",
            StartedAtUtc: Now,
            CompletedAtUtc: Now.AddSeconds(10),
            CompletedFileActions: 8,
            FailedFileActions: 0,
            WasCancelled: false,
            CopyBytes: 500L * 1024L * 1024L,
            CopySeconds: 10,
            VerifyBytes: 0,
            VerifySeconds: null,
            ActionOverheadSeconds: null,
            FinalizationOverheadSeconds: null);

        var summary = new RunReportPerformanceSummaryBuilder()
            .Build([observation], new Dictionary<PerformanceHistoryKey, PerformanceHistoryRecord?> { [key] = existing }, Now);

        Assert.NotNull(summary);
        Assert.True(summary!.IsAnomalous);
        Assert.NotNull(summary.HistoricalComparison);
        Assert.Equal(4, summary.HistoricalComparison!.PriorSampleCount);
        Assert.Equal(400, summary.HistoricalComparison.CopyThroughputDeltaPercent);
    }

    private static JobHandle Job() => new()
    {
        RunId = "run-1",
        JobFolder = @"C:\jobs\run-1",
        Metadata = new JobMetadata { RunId = "run-1", CreatedAt = Now },
        Plan = new SyncPlan
        {
            RunIdCandidate = "run-1",
            LeftRoot = @"C:\left",
            RightRoot = @"D:\right",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = Now,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("a.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight
                }
            ]
        },
        EventLog = new FakeActionEventLog()
    };

    private static PerformanceHistoryKey HistoryKey() => new(
        ProfileId: "profile-1",
        FolderPairId: "pair-1",
        SyncDirection: "OneWayLeftToRight",
        SourceEndpointId: null,
        DestinationEndpointId: null,
        SourceRootIdentity: @"C:\left",
        DestinationRootIdentity: @"D:\right",
        HashAlgorithm: "SHA-256",
        TransferMode: "EndpointPreconditioned");
}
