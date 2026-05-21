namespace AegisSync.Application;

public interface IPlanSafetyGuard
{
    PlanSafetyAssessment Assess(SyncPlan plan);
}

public sealed record PlanSafetyFinding(string Code, string Message, int Count, long? Bytes);

public sealed record PlanSafetyAssessment(bool IsBlocked, IReadOnlyList<PlanSafetyFinding> Findings)
{
    public static PlanSafetyAssessment Clear { get; } = new(false, []);
}

public sealed record PlanSafetyGuardOptions
{
    public int MinimumActionCountForOverwriteWave { get; init; } = 20;
    public double MaximumOverwriteRatio { get; init; } = 0.80;
    public long? MaximumOverwriteBytes { get; init; } = 1024L * 1024 * 1024 * 1024;
    public int MinimumActionCountForNewExtensionWave { get; init; } = 50;
    public double MaximumSingleExtensionNewFileRatio { get; init; } = 0.80;
    public int MinimumActionCountForSameSizeOverwriteWave { get; init; } = 50;
    public double MaximumSameSizeOverwriteRatio { get; init; } = 0.80;
}

public sealed class SuspiciousBatchPlanSafetyGuard : IPlanSafetyGuard
{
    private readonly PlanSafetyGuardOptions _options;

    public SuspiciousBatchPlanSafetyGuard(PlanSafetyGuardOptions? options = null)
    {
        _options = options ?? new PlanSafetyGuardOptions();
    }

    public PlanSafetyAssessment Assess(SyncPlan plan)
    {
        var processActions = plan.Actions
            .Where(a => a.Approval == PlanActionApproval.Process)
            .ToArray();
        if (processActions.Length == 0) return PlanSafetyAssessment.Clear;

        var findings = new List<PlanSafetyFinding>();
        var overwriteActions = processActions
            .Where(a => a.Type == SyncActionType.CopyOverwrite)
            .ToArray();
        var overwriteBytes = SumBytes(overwriteActions);

        if (processActions.Length >= _options.MinimumActionCountForOverwriteWave &&
            overwriteActions.Length / (double)processActions.Length >= _options.MaximumOverwriteRatio)
        {
            findings.Add(new PlanSafetyFinding(
                Code: "SUSPICIOUS_OVERWRITE_WAVE",
                Message: $"Plan would overwrite {overwriteActions.Length} of {processActions.Length} processed actions.",
                Count: overwriteActions.Length,
                Bytes: overwriteBytes));
        }

        if (_options.MaximumOverwriteBytes is { } maxBytes &&
            overwriteBytes is { } bytes &&
            bytes >= maxBytes)
        {
            findings.Add(new PlanSafetyFinding(
                Code: "SUSPICIOUS_OVERWRITE_BYTES",
                Message: $"Plan would overwrite {bytes:N0} byte(s), exceeding the configured safety threshold.",
                Count: overwriteActions.Length,
                Bytes: bytes));
        }

        var sameSizeOverwrites = overwriteActions
            .Where(a => a.ExpectedSizeBytes is { } sourceSize &&
                        a.ExpectedDestinationSizeBytes is { } destinationSize &&
                        sourceSize == destinationSize)
            .ToArray();
        if (overwriteActions.Length >= _options.MinimumActionCountForSameSizeOverwriteWave &&
            sameSizeOverwrites.Length / (double)overwriteActions.Length >= _options.MaximumSameSizeOverwriteRatio)
        {
            findings.Add(new PlanSafetyFinding(
                Code: "SUSPICIOUS_SAME_SIZE_OVERWRITE_WAVE",
                Message: $"Plan would overwrite {sameSizeOverwrites.Length} file(s) without changing their size.",
                Count: sameSizeOverwrites.Length,
                Bytes: SumBytes(sameSizeOverwrites)));
        }

        var copyNewActions = processActions
            .Where(a => a.Type == SyncActionType.CopyNew)
            .ToArray();
        if (copyNewActions.Length >= _options.MinimumActionCountForNewExtensionWave)
        {
            var dominantExtension = copyNewActions
                .GroupBy(a => ExtensionOf(a.RelativePath.Value), StringComparer.OrdinalIgnoreCase)
                .Where(g => !string.IsNullOrEmpty(g.Key))
                .OrderByDescending(g => g.Count())
                .FirstOrDefault();

            if (dominantExtension is not null &&
                dominantExtension.Count() / (double)copyNewActions.Length >= _options.MaximumSingleExtensionNewFileRatio)
            {
                findings.Add(new PlanSafetyFinding(
                    Code: "SUSPICIOUS_NEW_EXTENSION_WAVE",
                    Message: $"Plan would create {dominantExtension.Count()} new file(s) with extension '{dominantExtension.Key}'.",
                    Count: dominantExtension.Count(),
                    Bytes: SumBytes(dominantExtension)));
            }
        }

        return findings.Count == 0
            ? PlanSafetyAssessment.Clear
            : new PlanSafetyAssessment(IsBlocked: true, Findings: findings);
    }

    private static long? SumBytes(IEnumerable<SyncAction> actions)
    {
        long total = 0;
        var any = false;
        foreach (var action in actions)
        {
            if (action.ExpectedSizeBytes is not { } bytes) continue;
            total += bytes;
            any = true;
        }
        return any ? total : null;
    }

    private static string ExtensionOf(string relativePath)
    {
        var fileName = Path.GetFileName(relativePath.Replace('\\', Path.DirectorySeparatorChar));
        return Path.GetExtension(fileName);
    }
}
