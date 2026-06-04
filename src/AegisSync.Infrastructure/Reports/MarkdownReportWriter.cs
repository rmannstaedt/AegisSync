namespace AegisSync.Infrastructure;

public sealed class MarkdownReportWriter : IMarkdownReportWriter, IDeepVerificationMarkdownReportWriter
{
    public string Render(RunReport report)
    {
        var sb = new StringBuilder();

        sb.AppendLine($"# AegisSync run report");
        sb.AppendLine();
        sb.AppendLine($"- **Run id**: `{report.RunId}`");
        sb.AppendLine($"- **Generated**: {report.GeneratedAt:O}");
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
        sb.AppendLine($"Reported: {report.Summary.Reported}");
        sb.AppendLine($"Skipped: {report.Summary.Skipped}");
        sb.AppendLine($"Failed: {report.Summary.Failed}");
        sb.AppendLine($"Verification failed: {report.Summary.VerificationFailed}");
        sb.AppendLine($"Abandoned: {report.Summary.Abandoned}");
        sb.AppendLine();
        sb.AppendLine("## Actions");
        sb.AppendLine();
        sb.AppendLine("| Time | File | State | Message | Expected hash | Actual hash | Action |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var a in report.Actions)
        {
            sb.AppendLine(
                $"| {DisplayTimestamp(a.Timestamp)} | `{Escape(a.RelativePath)}` | {DisplayState(a.FinalState)} | {DisplayMessage(a.FinalState, a.Message)} | " +
                $"{DisplayHash(a.ExpectedChecksum)} | {DisplayHash(a.ActualChecksum)} | `{a.ActionId}` |");
        }

        var failures = report.Actions.Where(a => !string.IsNullOrEmpty(a.FailedPayloadPath)).ToList();
        if (failures.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Failed payloads");
            sb.AppendLine();
            foreach (var a in failures)
            {
                sb.AppendLine($"- `{a.ActionId}` ({a.RelativePath}): `{a.FailedPayloadPath}`");
            }
        }

        var abandoned = report.Actions.Where(a => a.AbandonReason is not null).ToList();
        if (abandoned.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Abandoned");
            sb.AppendLine();
            foreach (var group in abandoned.GroupBy(a => a.AbandonReason!.Value))
            {
                sb.AppendLine($"### {group.Key} ({group.Count()})");
                sb.AppendLine();
                foreach (var a in group)
                    sb.AppendLine($"- `{a.ActionId}` ({a.RelativePath})");
                sb.AppendLine();
            }
        }

        return sb.ToString();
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
