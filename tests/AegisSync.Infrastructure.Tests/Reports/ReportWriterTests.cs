namespace AegisSync.Infrastructure.Tests;

// Verifies report writer behavior against its callers' expectations.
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
                Reason = ActionReason.MissingRight,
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
        Assert.Contains("\"schemaVersion\": \"7\"", json);
        Assert.Contains("\"coordinatorRole\": \"Orchestrator\"", json);
        Assert.Contains("\"executionModel\": \"EndpointCoordinated\"", json);
        Assert.Contains("\"firebird\"", json);
        Assert.Contains("\"aegis\"", json);
        Assert.Contains("\"planned\": 3", json);
        Assert.Contains("\"finalized\": 2", json);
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
    public void Markdown_IncludesPerformanceSummaryWhenMeasurementsExist()
    {
        var md = new MarkdownReportWriter().Render(SampleReport() with
        {
            Performance = SamplePerformanceSummary()
        });

        Assert.Contains("## Performance Summary", md);
        Assert.Contains("Total elapsed: 00:01:30", md);
        Assert.Contains("Copy bytes: 512.0 MiB", md);
        Assert.Contains("Verified bytes: 512.0 MiB", md);
        Assert.Contains("Average copy throughput: 64.0 MiB/s", md);
        Assert.Contains("Average endpoint verification throughput: 128.0 MiB/s", md);
        Assert.Contains("Files completed: 8", md);
        Assert.Contains("Average action overhead: 0.20 s/file", md);
    }

    [Fact]
    public void Markdown_PerformanceSummaryOmitsHistoricalComparisonWhenNoReliableHistoryExists()
    {
        var md = new MarkdownReportWriter().Render(SampleReport() with
        {
            Performance = SamplePerformanceSummary() with
            {
                HistoricalComparison = null
            }
        });

        Assert.Contains("## Performance Summary", md);
        Assert.DoesNotContain("Historical comparison", md);
    }

    [Fact]
    public void Markdown_PerformanceSummaryFormatsOverheadDeltasAsHigherOrLower()
    {
        var md = new MarkdownReportWriter().Render(SampleReport() with
        {
            Performance = SamplePerformanceSummary() with
            {
                HistoricalComparison = new RunReportPerformanceHistoricalComparison
                {
                    PriorSampleCount = 4,
                    CopyThroughputDeltaPercent = -8,
                    ActionOverheadDeltaPercent = 25,
                    FinalizationOverheadDeltaPercent = -10
                }
            }
        });

        Assert.Contains("copy 8% slower", md);
        Assert.Contains("action overhead 25% higher", md);
        Assert.Contains("finalization overhead 10% lower", md);
    }

    [Fact]
    public void Markdown_PerformanceSummaryIncludesAnomalyNote()
    {
        var md = new MarkdownReportWriter().Render(SampleReport() with
        {
            Performance = SamplePerformanceSummary() with
            {
                IsAnomalous = true
            }
        });

        Assert.Contains("Performance note: This run was significantly different from historical performance for this folder pair.", md);
    }

    [Fact]
    public void Json_IncludesPerformanceSummaryAdditively()
    {
        var json = new JsonReportWriter().Render(SampleReport() with
        {
            Performance = SamplePerformanceSummary()
        });

        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var performance = doc.RootElement.GetProperty("performanceSummary");
        Assert.Equal(90, performance.GetProperty("totalElapsedSeconds").GetDouble());
        Assert.Equal(512L * 1024L * 1024L, performance.GetProperty("copyBytes").GetInt64());
        Assert.Equal(8, performance.GetProperty("filesCompleted").GetInt32());
        Assert.Equal(4, performance.GetProperty("historicalComparison").GetProperty("priorSampleCount").GetInt32());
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

    private static RunReportPerformanceSummary SamplePerformanceSummary() => new()
    {
        TotalElapsedSeconds = 90,
        CopyBytes = 512L * 1024L * 1024L,
        VerifiedBytes = 512L * 1024L * 1024L,
        FilesCompleted = 8,
        AverageCopyThroughputBytesPerSecond = 64L * 1024L * 1024L,
        AverageEndpointVerificationThroughputBytesPerSecond = 128L * 1024L * 1024L,
        AverageActionOverheadSeconds = 0.2,
        HistoricalComparison = new RunReportPerformanceHistoricalComparison
        {
            PriorSampleCount = 4,
            CopyThroughputDeltaPercent = -8,
            VerifyThroughputDeltaPercent = 5
        }
    };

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
