namespace AegisSync.Application.Tests;

// Verifies performance estimate seeder behavior against its callers' expectations.
public sealed class PerformanceEstimateSeederTests
{
    [Fact]
    public void Seed_PrefersRollingLiveRatesOverHistory()
    {
        var seed = PerformanceEstimateSeeder.Seed(
            new PerformanceEstimateInputs(
                RollingCopyBytesPerSecond: 300,
                ObservedCopyBytesPerSecond: 200,
                RollingVerifyBytesPerSecond: 150,
                ObservedVerifyBytesPerSecond: 100,
                ObservedActionOverheadSeconds: null),
            History(copyRate: 50, verifyRate: 40, actionOverhead: 3));

        Assert.Equal(300, seed.CopyBytesPerSecond);
        Assert.Equal(ProgressEstimateSource.Live, seed.CopySource);
        Assert.Equal(150, seed.VerifyBytesPerSecond);
        Assert.Equal(ProgressEstimateSource.Live, seed.VerifySource);
        Assert.Equal(3, seed.ActionOverheadSeconds);
        Assert.Equal(ProgressEstimateSource.Historical, seed.ActionOverheadSource);
        Assert.Equal(ProgressEstimateSource.Mixed, seed.CombinedSource);
    }

    [Fact]
    public void Seed_PrefersObservedRatesBeforeHistoryWhenRollingRatesAreMissing()
    {
        var seed = PerformanceEstimateSeeder.Seed(
            new PerformanceEstimateInputs(
                RollingCopyBytesPerSecond: null,
                ObservedCopyBytesPerSecond: 200,
                RollingVerifyBytesPerSecond: null,
                ObservedVerifyBytesPerSecond: 100,
                ObservedActionOverheadSeconds: 5),
            History(copyRate: 50, verifyRate: 40, actionOverhead: 3));

        Assert.Equal(200, seed.CopyBytesPerSecond);
        Assert.Equal(ProgressEstimateSource.Observed, seed.CopySource);
        Assert.Equal(100, seed.VerifyBytesPerSecond);
        Assert.Equal(ProgressEstimateSource.Observed, seed.VerifySource);
        Assert.Equal(5, seed.ActionOverheadSeconds);
        Assert.Equal(ProgressEstimateSource.Observed, seed.ActionOverheadSource);
        Assert.Equal(ProgressEstimateSource.Observed, seed.CombinedSource);
    }

    [Fact]
    public void Seed_UsesHistoryOnlyWhenLiveAndObservedInputsAreMissing()
    {
        var seed = PerformanceEstimateSeeder.Seed(
            new PerformanceEstimateInputs(
                RollingCopyBytesPerSecond: null,
                ObservedCopyBytesPerSecond: null,
                RollingVerifyBytesPerSecond: null,
                ObservedVerifyBytesPerSecond: null,
                ObservedActionOverheadSeconds: null),
            History(copyRate: 50, verifyRate: 40, actionOverhead: 3, sampleCount: 7));

        Assert.Equal(50, seed.CopyBytesPerSecond);
        Assert.Equal(ProgressEstimateSource.Historical, seed.CopySource);
        Assert.Equal(40, seed.VerifyBytesPerSecond);
        Assert.Equal(ProgressEstimateSource.Historical, seed.VerifySource);
        Assert.Equal(3, seed.ActionOverheadSeconds);
        Assert.Equal(ProgressEstimateSource.Historical, seed.ActionOverheadSource);
        Assert.Equal(7, seed.HistoricalSampleCount);
        Assert.Equal(ProgressEstimateSource.Historical, seed.CombinedSource);
    }

    [Fact]
    public void Seed_CombinesDifferentEvidenceSourcesAsMixed()
    {
        var seed = PerformanceEstimateSeeder.Seed(
            new PerformanceEstimateInputs(
                RollingCopyBytesPerSecond: 300,
                ObservedCopyBytesPerSecond: null,
                RollingVerifyBytesPerSecond: null,
                ObservedVerifyBytesPerSecond: 100,
                ObservedActionOverheadSeconds: null),
            History(copyRate: 50, verifyRate: 40, actionOverhead: 3));

        Assert.Equal(ProgressEstimateSource.Live, seed.CopySource);
        Assert.Equal(ProgressEstimateSource.Observed, seed.VerifySource);
        Assert.Equal(ProgressEstimateSource.Historical, seed.ActionOverheadSource);
        Assert.Equal(ProgressEstimateSource.Mixed, seed.CombinedSource);
    }

    private static PerformanceHistoryRecord History(
        double copyRate,
        double verifyRate,
        double actionOverhead,
        int sampleCount = 3) =>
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
            LastUpdatedUtc: new DateTimeOffset(2026, 6, 13, 10, 0, 0, TimeSpan.Zero),
            LastRunId: "run-history",
            CopyThroughputBytesPerSecondEma: copyRate,
            VerifyThroughputBytesPerSecondEma: verifyRate,
            ActionOverheadSecondsEma: actionOverhead,
            FinalizationOverheadSecondsEma: null,
            LastRunWasAnomalous: false);
}
