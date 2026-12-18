namespace AegisSync.Infrastructure;

// Renders human-readable run and deep verification reports with outcome and proof details.
public sealed class MarkdownReportWriter : IMarkdownReportWriter, IDeepVerificationMarkdownReportWriter
{
    internal static string RevisionLine(Guid revision) => $"- **Completion revision** `{revision}`";

    internal static string RunLine(string runId) => $"- **Run id**: `{runId}`";
    internal static string StatusLine(JobStatus status) => $"- **Run status** {status}";

    public string Render(RunReport report) => string.Concat(Chunks(report, CancellationToken.None));

    public async Task WriteAsync(RunReport report, Stream output, CancellationToken ct)
    {
        await using var writer = new StreamWriter(output, Encoding.UTF8, leaveOpen: true);
        foreach (var chunk in Chunks(report, ct))
            await writer.WriteAsync(chunk.AsMemory(), ct);
        await writer.FlushAsync(ct);
    }

    private static IEnumerable<string> Chunks(RunReport report, CancellationToken ct)
    {
        var sb = new StringBuilder();

        sb.AppendLine($"# AegisSync run report");
        sb.AppendLine();
        sb.AppendLine(RunLine(report.RunId));
        sb.AppendLine($"- **Generated**: {report.GeneratedAt:O}");
        if (report.CompletionRevision is { } revision)
            sb.AppendLine(RevisionLine(revision));
        if (report.TerminalStatus is { } status)
            sb.AppendLine(StatusLine(status));
        if (report.UnverifiedReason is { } reason)
            sb.AppendLine($"- **Finished (unverified)** {Escape(reason)}");
        if (report.BaselineGeneration is { } generation)
            sb.AppendLine($"- **Verified baseline generation** `{generation}`");
        if (report.BaselineFailure is { } baselineFailure)
            sb.AppendLine($"- **Baseline settlement failed** {Escape(baselineFailure)}");
        sb.AppendLine($"- **Sync mode**: {report.SyncMode}");
        sb.AppendLine($"- **Compare mode**: {report.CompareMode}");
        sb.AppendLine($"- **Left root**: `{report.LeftRoot}`");
        sb.AppendLine($"- **Right root**: `{report.RightRoot}`");
        if (report.Topology is not null)
        {
            sb.AppendLine($"- **Coordinator**: {Escape(report.Topology.CoordinatorRole)}");
            sb.AppendLine($"- **Execution model**: {Escape(report.Topology.ExecutionModel)}");
            sb.AppendLine($"- **Source endpoints**: {DisplayEndpointList(report.Topology.SourceEndpointIds)}");
            sb.AppendLine($"- **Destination endpoints**: {DisplayEndpointList(report.Topology.DestinationEndpointIds)}");
        }
        sb.AppendLine();
        sb.AppendLine("## Summary");
        sb.AppendLine();
        sb.AppendLine($"Planned: {report.Summary.Planned}");
        sb.AppendLine($"Finalized: {report.Summary.Finalized}");
        sb.AppendLine($"Skipped: {report.Summary.Skipped}");
        sb.AppendLine($"Failed: {report.Summary.Failed}");
        sb.AppendLine($"Verification failed: {report.Summary.VerificationFailed}");
        sb.AppendLine();

        if (report.Performance is not null)
        {
            AppendPerformanceSummary(sb, report.Performance);
            sb.AppendLine();
        }

        sb.AppendLine("## Actions");
        sb.AppendLine();
        var showDirection = report.SyncMode == SyncMode.TwoWay;
        sb.AppendLine(showDirection
            ? "| Time | File | State | Message | Expected hash | Actual hash | Action | Direction |"
            : "| Time | File | State | Message | Expected hash | Actual hash | Action |");
        sb.AppendLine(showDirection ? "|---|---|---|---|---|---|---|---|" : "|---|---|---|---|---|---|---|");
        foreach (var a in report.Actions)
        {
            ct.ThrowIfCancellationRequested();
            if (sb.Length >= 32 * 1024)
            {
                yield return sb.ToString();
                sb.Clear();
            }
            sb.AppendLine(
                $"| {DisplayTimestamp(a.Timestamp)} | `{Escape(a.RelativePath)}` | {DisplayState(a.FinalState)} | {DisplayMessage(a.FinalState, a.Message)} | " +
                $"{DisplayHash(a.ExpectedChecksum)} | {DisplayHash(a.ActualChecksum)} | `{a.ActionId}` |" +
                (showDirection && a.SourceSide is { } side ? $" {side} → {side.Opposite()} |" : showDirection ? "  |" : ""));
        }

        var hasFailures = false;
        foreach (var a in report.Actions)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(a.FailedPayloadPath))
                continue;
            if (!hasFailures)
            {
                sb.AppendLine();
                sb.AppendLine("## Failed payloads");
                sb.AppendLine();
                hasFailures = true;
            }
            sb.AppendLine($"- `{a.ActionId}` ({a.RelativePath}): `{a.FailedPayloadPath}`");
            if (sb.Length >= 32 * 1024)
            {
                yield return sb.ToString();
                sb.Clear();
            }
        }
        yield return sb.ToString();
    }

    private static void AppendPerformanceSummary(StringBuilder sb, RunReportPerformanceSummary performance)
    {
        sb.AppendLine("## Performance Summary");
        sb.AppendLine();
        sb.AppendLine($"Total elapsed: {FormatElapsed(performance.TotalElapsedSeconds)}");
        sb.AppendLine($"Copy bytes: {FormatBytes(performance.CopyBytes)}");
        sb.AppendLine($"Verified bytes: {FormatBytes(performance.VerifiedBytes)}");
        sb.AppendLine($"Average copy throughput: {FormatThroughput(performance.AverageCopyThroughputBytesPerSecond)}");
        sb.AppendLine($"Average endpoint verification throughput: {FormatThroughput(performance.AverageEndpointVerificationThroughputBytesPerSecond)}");
        sb.AppendLine($"Files completed: {performance.FilesCompleted}");
        if (performance.AverageActionOverheadSeconds is > 0)
            sb.AppendLine($"Average action overhead: {performance.AverageActionOverheadSeconds.Value.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)} s/file");
        if (performance.AverageFinalizationOverheadSeconds is > 0)
            sb.AppendLine($"Average finalization overhead: {performance.AverageFinalizationOverheadSeconds.Value.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)} s/file");
        if (!string.IsNullOrWhiteSpace(performance.EtaConfidenceAtMidpoint))
            sb.AppendLine($"ETA confidence at midpoint: {Escape(performance.EtaConfidenceAtMidpoint)}");
        if (performance.HistoricalComparison is not null)
            sb.AppendLine($"Historical comparison: {FormatHistoricalComparison(performance.HistoricalComparison)}");
        if (performance.IsAnomalous)
        {
            sb.AppendLine();
            sb.AppendLine("Performance note: This run was significantly different from historical performance for this folder pair.");
            sb.AppendLine("Possible causes include disk contention, network contention, antivirus scanning, or endpoint throttling.");
        }
    }

    public string Render(DeepVerificationReport report)
    {
        var sb = new StringBuilder();

        sb.AppendLine("# AegisSync deep verification report");
        sb.AppendLine();
        sb.AppendLine($"- **Run id**: `{report.RunId}`");
        sb.AppendLine($"- **Generated**: {report.GeneratedAt:O}");
        if (!string.IsNullOrWhiteSpace(report.ProfileName))
            sb.AppendLine($"- **Profile**: {Escape(report.ProfileName)}");
        if (!string.IsNullOrWhiteSpace(report.ProfileId))
            sb.AppendLine($"- **Profile id**: `{report.ProfileId}`");
        sb.AppendLine();
        AppendDeepSummary(sb, "## Summary", report.Summary);

        foreach (var pair in report.Pairs)
        {
            sb.AppendLine();
            sb.AppendLine($"## Pair `{pair.PairId}`{DisplayNameSuffix(pair.DisplayName)}");
            sb.AppendLine();
            sb.AppendLine($"- **Left root**: `{pair.LeftRoot}`");
            sb.AppendLine($"- **Right root**: `{pair.RightRoot}`");
            sb.AppendLine();
            AppendDeepSummary(sb, "### Summary", pair.Summary);
            sb.AppendLine();
            sb.AppendLine("| Path | Status | Side | Left hash | Right hash | Message |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach (var e in pair.Entries)
            {
                sb.AppendLine(
                    $"| `{e.RelativePath}` | {e.Status} | {e.Side?.ToString() ?? ""} | " +
                    $"{DisplayHash(e.LeftChecksum)} | {DisplayHash(e.RightChecksum)} | {Escape(e.Message)} |");
            }
        }

        return sb.ToString();
    }

    private static void AppendDeepSummary(StringBuilder sb, string heading, DeepVerificationSummary summary)
    {
        sb.AppendLine(heading);
        sb.AppendLine();
        sb.AppendLine($"Pairs: {summary.PairCount}");
        sb.AppendLine($"Total entries: {summary.TotalEntries}");
        sb.AppendLine($"Matched: {summary.Matched}");
        sb.AppendLine($"Mismatched: {summary.Mismatched}");
        sb.AppendLine($"Only in left: {summary.OnlyInLeft}");
        sb.AppendLine($"Only in right: {summary.OnlyInRight}");
        sb.AppendLine($"Unstable: {summary.Unstable}");
        sb.AppendLine($"Errors: {summary.Errors}");
        sb.AppendLine($"Problems: {summary.Problems}");
    }

    private static string DisplayNameSuffix(string displayName) =>
        string.IsNullOrWhiteSpace(displayName) ? "" : $" - {Escape(displayName)}";

    private static string Escape(string? text) =>
        string.IsNullOrEmpty(text) ? "" : text.Replace("|", "\\|").Replace("\n", " ");

    private static string DisplayTimestamp(DateTimeOffset? timestamp) =>
        timestamp is null ? "" : timestamp.Value.LocalDateTime.ToString("G", System.Globalization.CultureInfo.CurrentCulture);

    private static string DisplayHash(string? hex) =>
        string.IsNullOrWhiteSpace(hex) ? "" : $"`{Escape(hex)}`";

    private static string FormatElapsed(double seconds) =>
        TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(@"hh\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture);

    private static string FormatThroughput(double? bytesPerSecond) =>
        bytesPerSecond is > 0
            ? $"{(bytesPerSecond.Value / (1024d * 1024d)).ToString("F1", System.Globalization.CultureInfo.InvariantCulture)} MiB/s"
            : "not available";

    private static string FormatBytes(long bytes)
    {
        var value = Math.Max(0, bytes);
        const double kib = 1024d;
        const double mib = kib * 1024d;
        const double gib = mib * 1024d;
        if (value >= gib)
            return $"{(value / gib).ToString("F1", System.Globalization.CultureInfo.InvariantCulture)} GiB";
        if (value >= mib)
            return $"{(value / mib).ToString("F1", System.Globalization.CultureInfo.InvariantCulture)} MiB";
        if (value >= kib)
            return $"{(value / kib).ToString("F1", System.Globalization.CultureInfo.InvariantCulture)} KiB";
        return $"{value} bytes";
    }

    private static string FormatHistoricalComparison(RunReportPerformanceHistoricalComparison comparison)
    {
        var parts = new List<string>();
        if (comparison.CopyThroughputDeltaPercent is { } copy)
            parts.Add($"copy {FormatDelta(copy)}");
        if (comparison.VerifyThroughputDeltaPercent is { } verify)
            parts.Add($"verify {FormatDelta(verify)}");
        if (comparison.ActionOverheadDeltaPercent is { } actionOverhead)
            parts.Add($"action overhead {FormatOverheadDelta(actionOverhead)}");
        if (comparison.FinalizationOverheadDeltaPercent is { } finalizationOverhead)
            parts.Add($"finalization overhead {FormatOverheadDelta(finalizationOverhead)}");

        var summary = parts.Count == 0
            ? "no comparable metrics changed"
            : string.Join(", ", parts);
        return $"{summary} versus previous baseline ({comparison.PriorSampleCount} sample(s))";
    }

    private static string FormatDelta(double percent) =>
        percent < 0
            ? $"{Math.Abs(percent).ToString("F0", System.Globalization.CultureInfo.InvariantCulture)}% slower"
            : $"{percent.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)}% faster";

    private static string FormatOverheadDelta(double percent) =>
        percent < 0
            ? $"{Math.Abs(percent).ToString("F0", System.Globalization.CultureInfo.InvariantCulture)}% lower"
            : $"{percent.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)}% higher";

    private static string DisplayEndpointList(IReadOnlyList<string> endpointIds) =>
        endpointIds.Count == 0
            ? ""
            : string.Join(", ", endpointIds.Select(id => $"`{Escape(id)}`"));

    private static string DisplayState(ActionState state) =>
        state switch
        {
            ActionState.Approved => "Queued",
            ActionState.CopyingToStaging => "Copying",
            ActionState.CopiedToStaging => "Copied",
            ActionState.DestinationVerifying => "Verifying",
            ActionState.DestinationVerificationFailed => "Verification failed",
            ActionState.Finalizing => "Finishing",
            ActionState.Finalized => "Done",
            ActionState.Skipped => "Skipped",
            ActionState.Failed => "Failed",
            _ => state.ToString()
        };

    private static string DisplayMessage(ActionState state, string? message)
    {
        var rawMessage = message ?? "";
        if (state == ActionState.Finalized &&
            rawMessage.Equals("Endpoint finalized.", StringComparison.Ordinal))
        {
            return "File copied to the destination and verified.";
        }

        if (state == ActionState.Skipped && string.IsNullOrWhiteSpace(rawMessage))
            return "Skipped.";

        if (state == ActionState.DestinationVerifying &&
            rawMessage.Equals("Awaiting endpoint result.", StringComparison.Ordinal))
        {
            return "Waiting for destination verification.";
        }

        if (state == ActionState.CopyingToStaging &&
            rawMessage.Equals("Streaming source to destination-volume staging.", StringComparison.Ordinal))
        {
            return "Copying file to destination staging.";
        }

        if (state == ActionState.CopiedToStaging &&
            rawMessage.StartsWith("Staged ", StringComparison.Ordinal) &&
            rawMessage.Contains("; hash=", StringComparison.Ordinal))
        {
            var hashStart = rawMessage.IndexOf("; hash=", StringComparison.Ordinal);
            var sizeText = rawMessage["Staged ".Length..hashStart].Trim();
            return $"Copied {sizeText} to staging; waiting for destination verification.";
        }

        return Escape(rawMessage);
    }
}
