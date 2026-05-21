namespace AegisSync.Infrastructure;

public sealed class MarkdownReportWriter : IMarkdownReportWriter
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

    private static string Escape(string? text) =>
        string.IsNullOrEmpty(text) ? "" : text.Replace("|", "\\|").Replace("\n", " ");

    private static string Short(string? hex) =>
        string.IsNullOrEmpty(hex) ? "" : (hex.Length <= 12 ? hex : hex[..12] + "…");
}
