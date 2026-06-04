namespace AegisSync.Domain.Tests;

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
        // Reports v6: adds runtime topology metadata.
        Assert.Equal("6", report.SchemaVersion);
        Assert.Null(report.Topology);
        Assert.Empty(report.Actions);
    }
}
