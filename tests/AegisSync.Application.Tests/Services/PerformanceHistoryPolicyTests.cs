namespace AegisSync.Application.Tests;

// Checks which workloads qualify for history and how samples affect later estimates.
public sealed class PerformanceHistoryPolicyTests
{
    private static readonly DateTimeOffset StartedAt = new(2026, 6, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset CompletedAt = StartedAt.AddMinutes(5);
    private static readonly DateTimeOffset UpdatedAt = CompletedAt.AddSeconds(1);
    private const long KiB = 1024L;
    private const long MiB = 1024L * 1024L;
    private const long GiB = 1024L * 1024L * 1024L;

    [Theory]
    [InlineData(0, FileSizeBucket.Tiny)]
    [InlineData((64 * KiB) - 1, FileSizeBucket.Tiny)]
    [InlineData(64 * KiB, FileSizeBucket.Small)]
    [InlineData((32 * MiB) - 1, FileSizeBucket.Small)]
    [InlineData(32 * MiB, FileSizeBucket.Large)]
    public void FileSizeBuckets_ClassifiesOperationalBoundaries(long bytes, FileSizeBucket expected)
    {
        Assert.Equal(expected, FileSizeBuckets.Classify(bytes));
    }

    [Fact]
    public void ApplyObservation_RejectsTinyRunBelowThreshold()
    {
        var observation = Observation(completedFileActions: 4, copyBytes: 10 * MiB, verifyBytes: 10 * MiB);

        var record = PerformanceHistoryPolicy.ApplyObservation(null, observation, UpdatedAt);

        Assert.Null(record);
    }

    [Fact]
    public void ApplyObservation_RejectsCancelledRunBelowThreshold()
    {
        var observation = Observation(
            completedFileActions: 4,
            copyBytes: 10 * MiB,
            verifyBytes: 10 * MiB,
            wasCancelled: true);

        var record = PerformanceHistoryPolicy.ApplyObservation(null, observation, UpdatedAt);

        Assert.Null(record);
    }

    [Fact]
    public void ApplyObservation_RejectsFailureDominatedRun()
    {
        var observation = Observation(
            completedFileActions: 5,
            failedFileActions: 6,
            copyBytes: GiB,
            verifyBytes: GiB);

        var record = PerformanceHistoryPolicy.ApplyObservation(null, observation, UpdatedAt);

        Assert.Null(record);
    }

    [Fact]
    public void ApplyObservation_CreatesRecordForEligibleRun()
    {
        var observation = Observation(
            completedFileActions: 5,
            copyBytes: 2 * GiB,
            copySeconds: 100,
            verifyBytes: GiB,
            verifySeconds: 50,
            actionOverheadSeconds: 2,
            finalizationOverheadSeconds: 3);

        var record = PerformanceHistoryPolicy.ApplyObservation(null, observation, UpdatedAt);

        Assert.NotNull(record);
        Assert.Equal(PerformanceHistoryPolicy.SchemaVersion, record!.SchemaVersion);
        Assert.Equal(observation.Key, record.Key);
        Assert.Equal(1, record.SampleCount);
        Assert.Equal(UpdatedAt, record.LastUpdatedUtc);
        Assert.Equal(observation.RunId, record.LastRunId);
        Assert.Equal((2d * GiB) / 100d, record.CopyThroughputBytesPerSecondEma);
        Assert.Equal((double)GiB / 50d, record.VerifyThroughputBytesPerSecondEma);
        Assert.Equal(2, record.ActionOverheadSecondsEma);
        Assert.Equal(3, record.FinalizationOverheadSecondsEma);
        Assert.False(record.LastRunWasAnomalous);
    }

    [Fact]
    public void ApplyObservation_BoundsExtremeAnomalyBeforeUpdatingEma()
    {
        var key = Key();
        var existing = new PerformanceHistoryRecord(
            SchemaVersion: PerformanceHistoryPolicy.SchemaVersion,
            Key: key,
            SampleCount: 3,
            LastUpdatedUtc: StartedAt.AddDays(-1),
            LastRunId: "run-old",
            CopyThroughputBytesPerSecondEma: 100,
            VerifyThroughputBytesPerSecondEma: 80,
            ActionOverheadSecondsEma: 2,
            FinalizationOverheadSecondsEma: 4,
            LastRunWasAnomalous: false);
        var observation = Observation(
            key,
            completedFileActions: 5,
            copyBytes: 10_000,
            copySeconds: 1,
            verifyBytes: 8_000,
            verifySeconds: 1,
            actionOverheadSeconds: 20,
            finalizationOverheadSeconds: 40);

        var record = PerformanceHistoryPolicy.ApplyObservation(existing, observation, UpdatedAt);

        Assert.NotNull(record);
        Assert.True(record!.LastRunWasAnomalous);
        Assert.Equal(175, record.CopyThroughputBytesPerSecondEma);
        Assert.Equal(140, record.VerifyThroughputBytesPerSecondEma);
        Assert.Equal(3.5, record.ActionOverheadSecondsEma);
        Assert.Equal(7, record.FinalizationOverheadSecondsEma);
        Assert.Equal(4, record.SampleCount);
    }

    private static PerformanceObservation Observation(
        PerformanceHistoryKey? key = null,
        int completedFileActions = 5,
        int failedFileActions = 0,
        bool wasCancelled = false,
        long copyBytes = GiB,
        double? copySeconds = 100,
        long verifyBytes = GiB,
        double? verifySeconds = 100,
        double? actionOverheadSeconds = null,
        double? finalizationOverheadSeconds = null) =>
        new(
            key ?? Key(),
            RunId: "run-1",
            StartedAtUtc: StartedAt,
            CompletedAtUtc: CompletedAt,
            completedFileActions,
            failedFileActions,
            wasCancelled,
            copyBytes,
            copySeconds,
            verifyBytes,
            verifySeconds,
            actionOverheadSeconds,
            finalizationOverheadSeconds,
            new PerformanceHistoryDescription(@"C:\left", @"D:\right"));

    private static PerformanceHistoryKey Key() =>
        new(
            ProfileId: "profile-1",
            FolderPairId: "pair-1",
            SyncDirection: "OneWayLeftToRight",
            SourceEndpointId: "firebird",
            DestinationEndpointId: "aegis",
            SourceRootIdentity: "source-root-1",
            DestinationRootIdentity: "destination-root-1",
            HashAlgorithm: "SHA256",
            TransferMode: "EndpointStaged");
}
