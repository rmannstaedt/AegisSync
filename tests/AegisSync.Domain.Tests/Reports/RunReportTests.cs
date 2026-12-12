namespace AegisSync.Domain.Tests;

// Verifies run report behavior against its callers' expectations.
public class RunReportTests
{
    [Fact]
    public void NewReport_HasDefaultSchemaVersion()
    {
        var report = new RunReport
        {
            RunId = "r",
            GeneratedAt = DateTimeOffset.UtcNow,
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            LeftRoot = "L",
            RightRoot = "R",
            Summary = new RunReportSummary
            {
                Planned = 0, Finalized = 0, Skipped = 0,
                Failed = 0, VerificationFailed = 0, Reported = 0
            }
        };
        // Reports v7: adds additive performance summary metadata.
        Assert.Equal("7", report.SchemaVersion);
        Assert.Null(report.Topology);
        Assert.Null(report.Performance);
        Assert.Empty(report.Actions);
    }
}
