namespace AegisSync.Presentation;

// Formats plan rows, paths and totals without changing the action model.
internal static class PlanReviewDisplayFormatter
{
    public static string BuildSummaryText(
        int allCount,
        int includedActionCount,
        int skippedActionCount,
        int copyNewCount,
        int copyOverwriteCount,
        int verifyCount,
        int reportCount,
        long includedBytes,
        int removalCount = 0,
        int directoryCreationCount = 0)
    {
        var decisionText = skippedActionCount > 0
            ? $"  ·  {includedActionCount:N0} included  ·  {skippedActionCount:N0} skipped"
            : "";

        var mirrorText = (removalCount > 0 ? $"Remove={removalCount:N0}  ·  " : "") +
                         (directoryCreationCount > 0 ? $"Create folder={directoryCreationCount:N0}  ·  " : "");
        return $"{FormatCount(allCount, "action", "actions")}{decisionText}  ·  " +
            $"Copy new={copyNewCount:N0}  ·  " +
            $"Overwrite={copyOverwriteCount:N0}  ·  " +
            $"Verify={verifyCount:N0}  ·  " +
            $"Report={reportCount:N0}  ·  " +
            $"{mirrorText}data≈{FormatDisplayBytes(includedBytes)}";
    }

    public static string BuildSummaryToolTip(
        IEnumerable<PlanActionReviewViewModel> actions,
        long includedBytes)
    {
        var lines = new List<string>
        {
            $"Included action data total: {FormatDisplayBytes(includedBytes)}.",
            "This is the total across all selected folder pairs; it is not a single-drive free-space requirement.",
            "Sizes use the file-manager convention: 1 GB = 1024 MB.",
            "",
            "Included copy data by destination drive:"
        };

        var groups = actions
            .Where(a => a.IsIncluded && IsCopyAction(a))
            .GroupBy(a => DestinationDriveLabel(a.DestinationRoot), StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                Destination = g.Key,
                Count = g.Count(),
                Bytes = g.Sum(a => a.ExpectedSizeBytes ?? 0L),
                Roots = g.Select(a => a.DestinationRoot)
                    .Where(root => !string.IsNullOrWhiteSpace(root))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToArray()
            })
            .ToArray();

        if (groups.Length == 0)
        {
            lines.Add("None. No included copy-new or overwrite actions are currently selected.");
            return string.Join(Environment.NewLine, lines);
        }

        foreach (var group in groups)
        {
            var roots = group.Roots.Length == 0
                ? ""
                : $" ({string.Join(", ", group.Roots)})";
            lines.Add($"{group.Destination} - {FormatDisplayBytes(group.Bytes)} across {FormatCount(group.Count, "copy action", "copy actions")}{roots}.");
        }

        return string.Join(Environment.NewLine, lines);
    }

    public static string FormatTreeFolderDisplayName(PlanReviewTreeFolderNode node)
    {
        if (!string.IsNullOrWhiteSpace(node.RelativeFolderPath))
        {
            var segment = node.RelativeFolderPath.Split('/').LastOrDefault();
            return string.IsNullOrWhiteSpace(segment) ? node.RelativeFolderPath : segment;
        }

        var rootName = GetRootFolderName(node.PlanKey.LeftRoot);
        return string.IsNullOrWhiteSpace(rootName) ? "Root folder" : rootName;
    }

    public static bool IsRightToLeft(string mode) =>
        string.Equals(mode, nameof(SyncMode.OneWayRightToLeft), StringComparison.OrdinalIgnoreCase);

    public static string FormatFolderContextText(string leftRoot, string rightRoot, string relativeFolderPath, bool isRightToLeft)
    {
        var left = CombineForDisplay(leftRoot, relativeFolderPath);
        var right = CombineForDisplay(rightRoot, relativeFolderPath);

        return string.IsNullOrWhiteSpace(right)
            ? left
            : $"{left} {(isRightToLeft ? "<-" : "->")} {right}";
    }

    public static string FormatReviewFolderPathText(string leftRoot, string relativeFolderPath)
    {
        var rootName = GetRootFolderName(leftRoot);
        var relative = relativeFolderPath.Replace('/', Path.DirectorySeparatorChar);

        if (string.IsNullOrWhiteSpace(relative))
            return string.IsNullOrWhiteSpace(rootName) ? "Root folder" : rootName;

        return string.IsNullOrWhiteSpace(rootName)
            ? relative
            : Path.Combine(rootName, relative);
    }

    public static string FormatFullFolderPathText(string root, string relativeFolderPath) =>
        CombineForDisplay(root, relativeFolderPath);

    public static string FormatDisplayBytes(long bytes)
    {
        const long KB = 1024;
        const long MB = 1024 * KB;
        const long GB = 1024 * MB;

        if (bytes >= GB) return $"{bytes / (double)GB:0.##} GB";
        if (bytes >= MB) return $"{bytes / (double)MB:0.##} MB";
        if (bytes >= KB) return $"{bytes / (double)KB:0.##} KB";
        return bytes == 0 ? "0 KB" : "<1 KB";
    }

    public static string FormatCount(long count, string singular, string plural) =>
        $"{count:N0} {(count == 1 ? singular : plural)}";

    private static bool IsCopyAction(PlanActionReviewViewModel action) =>
        string.Equals(action.Type, "CopyNew", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(action.Type, "CopyOverwrite", StringComparison.OrdinalIgnoreCase);

    private static string DestinationDriveLabel(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
            return "Unknown destination";

        try
        {
            var drive = Path.GetPathRoot(root);
            return string.IsNullOrWhiteSpace(drive) ? root : drive;
        }
        catch (ArgumentException)
        {
            return root;
        }
    }

    private static string GetRootFolderName(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";

        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? trimmed : name;
    }

    private static string CombineForDisplay(string root, string relativeFolderPath)
    {
        if (string.IsNullOrWhiteSpace(root))
            return relativeFolderPath.Replace('/', Path.DirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(relativeFolderPath))
            return root;

        return Path.Combine(root, relativeFolderPath.Replace('/', Path.DirectorySeparatorChar));
    }
}
