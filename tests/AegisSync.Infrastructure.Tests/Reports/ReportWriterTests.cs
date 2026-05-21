namespace AegisSync.Infrastructure.Tests;

public class ReportWriterTests
{
    private static RunReport SampleReport() => new()
    {
        RunId = "r1",
        GeneratedAt = new DateTimeOffset(2025, 6, 1, 12, 0, 0, TimeSpan.Zero),
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        LeftRoot = @"C:\Left",
        RightRoot = @"C:\Right",
        Summary = new RunReportSummary
        {
            Planned = 3, Finalized = 2, Reported = 1, Skipped = 0,
            Failed = 0, VerificationFailed = 0
        },
        Actions =
        [
            new ActionReportEntry
            {
                ActionId = "act-0001",
                RelativePath = "a.txt",
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.OnlyInLeft,
                FinalState = ActionState.Finalized,
                Message = "Finalized; hash=abc.",
                ExpectedChecksum = "abc",
                ActualChecksum = "abc"
            }
        ]
    };

    [Fact]
    public void Markdown_IncludesRunIdAndSummaryTable()
    {
        var md = new MarkdownReportWriter().Render(SampleReport());
        Assert.Contains("Run id", md);
        Assert.Contains("`r1`", md);
        Assert.Contains("| Planned | 3 |", md);
        Assert.Contains("| Finalized | 2 |", md);
        Assert.Contains("`a.txt`", md);
    }

    [Fact]
    public void Json_IncludesSchemaVersionAndSummary()
    {
        var json = new JsonReportWriter().Render(SampleReport());
        Assert.Contains("\"schemaVersion\": \"4\"", json);
        Assert.Contains("\"planned\": 3", json);
        Assert.Contains("\"finalized\": 2", json);
        Assert.Contains("\"abandoned\": 0", json);
        Assert.Contains("\"approval\": \"Process\"", json);
        Assert.Contains("\"act-0001\"", json);
        Assert.Contains("\"OneWayLeftToRight\"", json);
    }

    [Fact]
    public void Json_IsValidJson()
    {
        var json = new JsonReportWriter().Render(SampleReport());
        // Throws on invalid JSON.
        using var _ = System.Text.Json.JsonDocument.Parse(json);
    }

    [Fact]
    public void Markdown_AbandonedSection_GroupsByReason()
    {
        var report = SampleReport() with
        {
            Summary = new RunReportSummary
            {
                Planned = 2, Finalized = 0, Reported = 0, Skipped = 0,
                Failed = 2, VerificationFailed = 0, Abandoned = 2
            },
            Actions =
            [
                new ActionReportEntry
                {
                    ActionId = "act-0001",
                    RelativePath = "a.txt",
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.OnlyInLeft,
                    FinalState = ActionState.Failed,
                    AbandonReason = AegisSync.Domain.AbandonReason.EndpointRestartedWithClaimedMarker
                },
                new ActionReportEntry
                {
                    ActionId = "act-0002",
                    RelativePath = "b.txt",
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.OnlyInLeft,
                    FinalState = ActionState.Failed,
                    AbandonReason = AegisSync.Domain.AbandonReason.MarkerReferencesMissingPayload
                }
            ]
        };
        var md = new MarkdownReportWriter().Render(report);
        Assert.Contains("## Abandoned", md);
        Assert.Contains("EndpointRestartedWithClaimedMarker", md);
        Assert.Contains("MarkerReferencesMissingPayload", md);
        Assert.Contains("| Abandoned | 2 |", md);
    }
}
