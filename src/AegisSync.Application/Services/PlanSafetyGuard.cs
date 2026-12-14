namespace AegisSync.Application;

// Assesses approved actions for suspicious changes before dispatch.
public interface IPlanSafetyGuard
{
    PlanSafetyAssessment Assess(SyncPlan plan);
}

// Identifies a suspicious change pattern and the actions or bytes it affects.
public sealed record PlanSafetyFinding(string Code, string Message, int Count, long? Bytes);

// Returns suspicious-change findings and whether dispatch requires operator review.
public sealed record PlanSafetyAssessment(bool IsBlocked, IReadOnlyList<PlanSafetyFinding> Findings)
{
    public static PlanSafetyAssessment Clear { get; } = new(false, []);
}

// Supplies current suspicious-change thresholds to the admission guard.
public interface IPlanSafetyGuardOptionsProvider
{
    PlanSafetyGuardOptions PlanSafetyOptions { get; }
}

// Defines the thresholds applied to proposed writes during suspicious-change assessment.
public sealed record PlanSafetyGuardOptions
{
    public int MinimumActionCountForOverwriteWave { get; init; } = 20;
    public double MaximumOverwriteRatio { get; init; } = 0.80;
    public long? MaximumOverwriteBytes { get; init; } = 1024L * 1024 * 1024 * 1024;
    public int MinimumActionCountForNewExtensionWave { get; init; } = 50;
    public double MaximumSingleExtensionNewFileRatio { get; init; } = 0.80;
    public int MinimumActionCountForSameSizeOverwriteWave { get; init; } = 50;
    public double MaximumSameSizeOverwriteRatio { get; init; } = 0.80;

    public PlanSafetyGuardOptions Validate()
    {
        RequireZeroOrGreater(MinimumActionCountForOverwriteWave, nameof(MinimumActionCountForOverwriteWave));
        RequireRatio(MaximumOverwriteRatio, nameof(MaximumOverwriteRatio));
        if (MaximumOverwriteBytes is < 0)
            throw new ArgumentOutOfRangeException(nameof(MaximumOverwriteBytes), "Maximum overwrite bytes must be zero or greater, or null.");
        RequireZeroOrGreater(MinimumActionCountForNewExtensionWave, nameof(MinimumActionCountForNewExtensionWave));
        RequireRatio(MaximumSingleExtensionNewFileRatio, nameof(MaximumSingleExtensionNewFileRatio));
        RequireZeroOrGreater(MinimumActionCountForSameSizeOverwriteWave, nameof(MinimumActionCountForSameSizeOverwriteWave));
        RequireRatio(MaximumSameSizeOverwriteRatio, nameof(MaximumSameSizeOverwriteRatio));
        return this;
    }

    private static void RequireZeroOrGreater(int value, string name)
    {
        if (value < 0)
            throw new ArgumentOutOfRangeException(name, "Action-count thresholds must be zero or greater.");
    }

    private static void RequireRatio(double value, string name)
    {
        if (double.IsNaN(value) || value < 0 || value > 1)
            throw new ArgumentOutOfRangeException(name, "Ratio thresholds must be zero or greater and no more than 1.");
    }
}

// Detects overwrite and new-extension waves that require an explicit operator decision.
public sealed class SuspiciousBatchPlanSafetyGuard : IPlanSafetyGuard
{
    private readonly IPlanSafetyGuardOptionsProvider _optionsProvider;

    public SuspiciousBatchPlanSafetyGuard(PlanSafetyGuardOptions? options = null)
        : this(new StaticPlanSafetyGuardOptionsProvider(options ?? new PlanSafetyGuardOptions()))
    {
    }

    public SuspiciousBatchPlanSafetyGuard(IPlanSafetyGuardOptionsProvider optionsProvider)
    {
        _optionsProvider = optionsProvider ?? throw new ArgumentNullException(nameof(optionsProvider));
        _optionsProvider.PlanSafetyOptions.Validate();
    }

    public PlanSafetyAssessment Assess(SyncPlan plan)
    {
        var options = _optionsProvider.PlanSafetyOptions.Validate();
        var processActions = plan.Actions
            .Where(a => a.Approval == PlanActionApproval.Process)
            .ToArray();
        if (processActions.Length == 0) return PlanSafetyAssessment.Clear;

        var findings = new List<PlanSafetyFinding>();
        var removals = processActions.Where(MirrorActions.IsRemoval).ToArray();
        if (removals.Length > 0)
        {
            var side = plan.DestinationSide.ToString().ToLowerInvariant();
            var endpoint = plan.DestinationEndpointId.ToUpperInvariant();
            findings.Add(new PlanSafetyFinding(
                "MIRROR_REMOVALS",
                $"Run will remove {removals.Length:N0} approved {side}-only item(s). {endpoint} uses the Recycle Bin when available. " +
                $"{plan.DestinationSide}-only files that cannot be recycled are permanently deleted.",
                removals.Length,
                removals.Sum(action => action.ExpectedDestinationSizeBytes ?? 0)));
        }

        var overwriteActions = processActions
            .Where(a => a.Type == SyncActionType.CopyOverwrite)
            .ToArray();
        var overwriteBytes = SumBytes(overwriteActions);

        if (options.MinimumActionCountForOverwriteWave > 0 &&
            options.MaximumOverwriteRatio > 0 &&
            processActions.Length >= options.MinimumActionCountForOverwriteWave &&
            overwriteActions.Length / (double)processActions.Length >= options.MaximumOverwriteRatio)
        {
            findings.Add(new PlanSafetyFinding(
                Code: "SUSPICIOUS_OVERWRITE_WAVE",
                Message: $"Plan would overwrite {overwriteActions.Length} of {processActions.Length} processed actions.",
                Count: overwriteActions.Length,
                Bytes: overwriteBytes));
        }

        if (options.MaximumOverwriteBytes is > 0 and var maxBytes &&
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
        if (options.MinimumActionCountForSameSizeOverwriteWave > 0 &&
            options.MaximumSameSizeOverwriteRatio > 0 &&
            overwriteActions.Length >= options.MinimumActionCountForSameSizeOverwriteWave &&
            sameSizeOverwrites.Length / (double)overwriteActions.Length >= options.MaximumSameSizeOverwriteRatio)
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
        if (options.MinimumActionCountForNewExtensionWave > 0 &&
            options.MaximumSingleExtensionNewFileRatio > 0 &&
            copyNewActions.Length >= options.MinimumActionCountForNewExtensionWave)
        {
            var dominantExtension = copyNewActions
                .GroupBy(a => ExtensionOf(a.RelativePath.Value), StringComparer.OrdinalIgnoreCase)
                .Where(g => !string.IsNullOrEmpty(g.Key))
                .OrderByDescending(g => g.Count())
                .FirstOrDefault();

            if (dominantExtension is not null &&
                dominantExtension.Count() / (double)copyNewActions.Length >= options.MaximumSingleExtensionNewFileRatio)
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

    // Keeps suspicious-change thresholds fixed for callers without live configuration.
    private sealed class StaticPlanSafetyGuardOptionsProvider : IPlanSafetyGuardOptionsProvider
    {
        public StaticPlanSafetyGuardOptionsProvider(PlanSafetyGuardOptions options)
        {
            PlanSafetyOptions = options.Validate();
        }

        public PlanSafetyGuardOptions PlanSafetyOptions { get; }
    }
}
