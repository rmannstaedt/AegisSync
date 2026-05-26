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
        sb.AppendLine();
        sb.AppendLine("## Summary");
        sb.AppendLine();
        sb.AppendLine("| Metric | Count |");
        sb.AppendLine("|---|---|");
        sb.AppendLine($"| Planned | {report.Summary.Planned} |");
        sb.AppendLine($"| Finalized | {report.Summary.Finalized} |");
        sb.AppendLine($"| Reported | {report.Summary.Reported} |");
        sb.AppendLine($"| Skipped | {report.Summary.Skipped} |");
        sb.AppendLine($"| Failed | {report.Summary.Failed} |");
        sb.AppendLine($"| Verification failed | {report.Summary.VerificationFailed} |");
        sb.AppendLine($"| Abandoned | {report.Summary.Abandoned} |");
        sb.AppendLine();
        sb.AppendLine("## Actions");
        sb.AppendLine();
        sb.AppendLine("| Id | Path | Type | Reason | Approval | Final state | Expected hash | Actual hash | Message |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|");
        foreach (var a in report.Actions)
        {
            sb.AppendLine(
                $"| `{a.ActionId}` | `{a.RelativePath}` | {a.Type} | {a.Reason} | {a.Approval} | {a.FinalState} | " +
                $"{Short(a.ExpectedChecksum)} | {Short(a.ActualChecksum)} | {Escape(a.Message)} |");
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
                    $"{Short(e.LeftChecksum)} | {Short(e.RightChecksum)} | {Escape(e.Message)} |");
            }
        }

        return sb.ToString();
    }

    private static void AppendDeepSummary(StringBuilder sb, string heading, DeepVerificationSummary summary)
    {
        sb.AppendLine(heading);
        sb.AppendLine();
        sb.AppendLine("| Metric | Count |");
        sb.AppendLine("|---|---|");
        sb.AppendLine($"| Pairs | {summary.PairCount} |");
        sb.AppendLine($"| Total entries | {summary.TotalEntries} |");
        sb.AppendLine($"| Matched | {summary.Matched} |");
        sb.AppendLine($"| Mismatched | {summary.Mismatched} |");
        sb.AppendLine($"| Only in left | {summary.OnlyInLeft} |");
        sb.AppendLine($"| Only in right | {summary.OnlyInRight} |");
        sb.AppendLine($"| Unstable | {summary.Unstable} |");
        sb.AppendLine($"| Errors | {summary.Errors} |");
        sb.AppendLine($"| Problems | {summary.Problems} |");
    }

    private static string DisplayNameSuffix(string displayName) =>
        string.IsNullOrWhiteSpace(displayName) ? "" : $" - {Escape(displayName)}";

    private static string Escape(string? text) =>
        string.IsNullOrEmpty(text) ? "" : text.Replace("|", "\\|").Replace("\n", " ");

    private static string Short(string? hex) =>
        string.IsNullOrEmpty(hex) ? "" : (hex.Length <= 12 ? hex : hex[..12] + "…");
}
