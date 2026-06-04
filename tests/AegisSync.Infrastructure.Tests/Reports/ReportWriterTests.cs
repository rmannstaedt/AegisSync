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
        Topology = new RunReportTopology
        {
            CoordinatorRole = "Orchestrator",
            ExecutionModel = "EndpointCoordinated",
            SourceEndpointIds = ["firebird"],
            DestinationEndpointIds = ["aegis"]
        },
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
                Timestamp = new DateTimeOffset(2025, 6, 1, 12, 5, 0, TimeSpan.Zero),
                RelativePath = "a.txt",
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.OnlyInLeft,
                FinalState = ActionState.Finalized,
                Message = "Endpoint finalized.",
                ExpectedChecksum = "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789",
                ActualChecksum = "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789"
            }
        ]
    };

    [Fact]
    public void Markdown_IncludesRunIdReadableSummaryAndActionLogColumns()
    {
        var md = new MarkdownReportWriter().Render(SampleReport());
        Assert.Contains("Run id", md);
        Assert.Contains("`r1`", md);
        Assert.Contains("Planned: 3", md);
        Assert.Contains("Finalized: 2", md);
        Assert.Contains("Coordinator", md);
        Assert.Contains("EndpointCoordinated", md);
        Assert.Contains("`firebird`", md);
        Assert.Contains("`aegis`", md);
        Assert.Contains("| Time | File | State | Message | Expected hash | Actual hash | Action |", md);
        Assert.Contains("`a.txt`", md);
        Assert.Contains("Done", md);
        Assert.Contains("File copied to the destination and verified.", md);
        Assert.Contains("`abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789`", md);
        Assert.DoesNotContain("abcdef012345…", md);
    }

    [Fact]
    public void Json_IncludesSchemaVersionAndSummary()
    {
        var json = new JsonReportWriter().Render(SampleReport());
        Assert.Contains("\"schemaVersion\": \"6\"", json);
        Assert.Contains("\"coordinatorRole\": \"Orchestrator\"", json);
        Assert.Contains("\"executionModel\": \"EndpointCoordinated\"", json);
        Assert.Contains("\"firebird\"", json);
        Assert.Contains("\"aegis\"", json);
        Assert.Contains("\"planned\": 3", json);
        Assert.Contains("\"finalized\": 2", json);
        Assert.Contains("\"abandoned\": 0", json);
        Assert.Contains("\"approval\": \"Process\"", json);
        Assert.Contains("\"timestamp\": \"2025-06-01T12:05:00+00:00\"", json);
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
        Assert.Contains("Abandoned: 2", md);
    }

    [Fact]
    public void Markdown_DeepVerification_IncludesProblemSummary()
    {
        var md = new MarkdownReportWriter().Render(SampleDeepVerificationReport());

        Assert.Contains("deep verification report", md);
        Assert.Contains("Matched: 1", md);
        Assert.Contains("Problems: 1", md);
        Assert.Contains("`different.txt`", md);
    }

    [Fact]
    public void Json_DeepVerification_IsValidAndIncludesEntries()
    {
        var json = new JsonReportWriter().Render(SampleDeepVerificationReport());

        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal("1", doc.RootElement.GetProperty("schemaVersion").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("summary").GetProperty("problems").GetInt32());
        Assert.Contains("\"status\": \"Mismatched\"", json);
    }

    private static DeepVerificationReport SampleDeepVerificationReport() => new()
    {
        RunId = "verify-1",
        GeneratedAt = new DateTimeOffset(2026, 5, 26, 12, 0, 0, TimeSpan.Zero),
        ProfileId = "profile-1",
        ProfileName = "Profile 1",
        Summary = new DeepVerificationSummary
        {
            PairCount = 1,
            Matched = 1,
            Mismatched = 1,
            OnlyInLeft = 0,
            OnlyInRight = 0,
            Unstable = 0,
            Errors = 0
        },
        Pairs =
        [
            new DeepVerificationPairReport
            {
                PairId = "pair-1",
                DisplayName = "Pair 1",
                LeftRoot = @"C:\Left",
                RightRoot = @"D:\Right",
                Summary = new DeepVerificationSummary
                {
                    PairCount = 1,
                    Matched = 1,
                    Mismatched = 1,
                    OnlyInLeft = 0,
                    OnlyInRight = 0,
                    Unstable = 0,
                    Errors = 0
                },
                Entries =
                [
                    new DeepVerificationEntry
                    {
                        RelativePath = "same.txt",
                        Status = DeepVerificationStatus.Matched,
                        Side = DeepVerificationSide.Both,
                        LeftChecksum = "aaa",
                        RightChecksum = "aaa",
                        Message = "Checksums match."
                    },
                    new DeepVerificationEntry
                    {
                        RelativePath = "different.txt",
                        Status = DeepVerificationStatus.Mismatched,
                        Side = DeepVerificationSide.Both,
                        LeftChecksum = "aaa",
                        RightChecksum = "bbb",
                        Message = "Checksums differ."
                    }
                ]
            }
        ]
    };
}
