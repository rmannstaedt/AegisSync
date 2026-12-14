namespace AegisSync.Application;

// Models per-volume capacity for approved copy actions before execution.
public sealed class DestinationSpaceScheduler
{
    public const long DefaultMinimumFreeBytes = 1024L * 1024;

    private readonly IFileSystem _fileSystem;
    private readonly IDestinationSpaceSchedulerOptionsProvider _optionsProvider;

    public DestinationSpaceScheduler(
        IFileSystem fileSystem,
        DestinationSpaceSchedulerOptions? options = null)
        : this(fileSystem, new StaticDestinationSpaceSchedulerOptionsProvider(
            options ?? new DestinationSpaceSchedulerOptions()))
    {
    }

    public DestinationSpaceScheduler(
        IFileSystem fileSystem,
        IDestinationSpaceSchedulerOptionsProvider optionsProvider)
    {
        _fileSystem = fileSystem;
        _optionsProvider = optionsProvider ?? throw new ArgumentNullException(nameof(optionsProvider));
        _optionsProvider.DestinationSpaceOptions.Validate();
    }

    public DestinationSpaceScheduleResult Schedule(SyncPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return Schedule([plan]);
    }

    public DestinationSpaceScheduleResult Schedule(IReadOnlyList<SyncPlan> plans) =>
        SchedulePlans(plans, endpointBatches: false);

    // Source endpoints can stage the entire approved batch before old destination files are released.
    public DestinationSpaceScheduleResult ScheduleEndpointBatches(IReadOnlyList<SyncPlan> plans) =>
        SchedulePlans(plans, endpointBatches: true);

    private DestinationSpaceScheduleResult SchedulePlans(IReadOnlyList<SyncPlan> plans, bool endpointBatches)
    {
        ArgumentNullException.ThrowIfNull(plans);

        var actions = new List<DestinationSpaceAction>();
        var originalIndex = 0;
        for (var planIndex = 0; planIndex < plans.Count; planIndex++)
        {
            var plan = plans[planIndex] ?? throw new ArgumentException("Plan list cannot contain null entries.", nameof(plans));
            foreach (var action in plan.Actions)
            {
                var actionIndex = originalIndex++;
                if (!IsSpaceAffecting(action))
                    continue;
                var destination = TwoWayOperations.SourceFor(plan, action).Opposite();
                actions.Add(new DestinationSpaceAction(
                    ActionId: plans.Count == 1 ? action.ActionId : $"{planIndex + 1}:{action.ActionId}",
                    DestinationPath: CombineUnderRoot(TwoWayOperations.RootFor(plan, destination), action.RelativePath),
                    Type: action.Type,
                    Approval: action.Approval,
                    ExpectedSizeBytes: action.ExpectedSizeBytes,
                    ExpectedDestinationSizeBytes: action.ExpectedDestinationSizeBytes,
                    OriginalIndex: actionIndex));
            }
        }

        return Schedule(actions, endpointBatches);
    }

    public DestinationSpaceScheduleResult Schedule(IReadOnlyList<DestinationSpaceAction> actions) =>
        Schedule(actions, endpointBatches: false);

    private DestinationSpaceScheduleResult Schedule(IReadOnlyList<DestinationSpaceAction> actions, bool endpointBatches)
    {
        var directories = new Dictionary<string, (string ProbePath, string VolumeKey)>(StringComparer.OrdinalIgnoreCase);
        var modeled = actions
            .Where(IsSpaceAffecting)
            .Select(action => ToModeledAction(action, directories))
            .ToArray();

        if (modeled.Length == 0)
            return DestinationSpaceScheduleResult.Safe([], [], RequiresReordering: false);

        var failures = modeled
            .Where(a => a.ExpectedSizeBytes is null)
            .Select(a => new DestinationSpaceScheduleFinding(
                Code: "DESTINATION_SPACE_SIZE_UNKNOWN",
                Message: "An approved copy action has no expected source size, so destination-space safety cannot be proved.",
                VolumeKey: a.VolumeKey,
                ActionId: a.Action.ActionId,
                MissingBytes: null))
            .ToList();

        var volumes = new List<DestinationSpaceVolumeSchedule>();
        var orderedActions = new List<DestinationSpaceScheduledAction>();
        var requiresReordering = false;

        foreach (var group in modeled.GroupBy(a => a.VolumeKey, StringComparer.OrdinalIgnoreCase))
        {
            var volumeActions = group.OrderBy(a => a.Action.OriginalIndex).ToArray();
            var probePath = volumeActions[0].ProbePath;
            var available = _fileSystem.GetAvailableFreeSpace(probePath);

            if (available is null)
            {
                failures.Add(new DestinationSpaceScheduleFinding(
                    Code: "DESTINATION_SPACE_UNAVAILABLE",
                    Message: $"Available destination free space could not be read for volume '{group.Key}'.",
                    VolumeKey: group.Key,
                    ActionId: null,
                    MissingBytes: null));
                continue;
            }

            if (endpointBatches)
            {
                var minimum = _optionsProvider.DestinationSpaceOptions.Validate().MinimumFreeBytes;
                var capacity = SummarizeVolumeCapacity(available.Value, volumeActions, minimum);
                var freeAfterStaging = available.Value - capacity.TotalActionBytes;
                volumes.Add(new(group.Key, probePath, available.Value, minimum, freeAfterStaging,
                    capacity.TotalActionBytes, volumeActions.Select(action => action.Action.ActionId).ToArray(),
                    capacity.TotalActionBytes));
                if (freeAfterStaging < minimum)
                {
                    failures.Add(new("DESTINATION_SPACE_INSUFFICIENT",
                        $"Destination volume '{group.Key}' has {PreflightService.FormatBytes(available.Value)} available. " +
                        $"The endpoint batches can stage {PreflightService.FormatBytes(capacity.TotalActionBytes)} before finalization. " +
                        $"The required free-space buffer is {PreflightService.FormatBytes(minimum)}.",
                        group.Key, null, SaturatingAdd(capacity.TotalActionBytes, minimum) - available.Value));
                }
                else
                {
                    orderedActions.AddRange(ToScheduledActions(volumeActions));
                }
                continue;
            }

            var original = Simulate(group.Key, probePath, available.Value, volumeActions);
            if (original.IsSafe)
            {
                volumes.Add(original.Volume);
                orderedActions.AddRange(ToScheduledActions(original.OrderedActions));
                continue;
            }

            var optimizedOrder = BuildOptimizedOrder(volumeActions, available.Value);
            var optimized = Simulate(group.Key, probePath, available.Value, optimizedOrder);
            if (optimized.IsSafe)
            {
                volumes.Add(optimized.Volume);
                orderedActions.AddRange(ToScheduledActions(optimized.OrderedActions));
                requiresReordering = true;
                continue;
            }

            volumes.Add(optimized.Volume);
            failures.AddRange(optimized.Findings);
        }

        if (failures.Count > 0)
        {
            return new DestinationSpaceScheduleResult(
                IsSafe: false,
                RequiresReordering: requiresReordering,
                OrderedActions: orderedActions.ToArray(),
                Volumes: volumes,
                Findings: failures);
        }

        return new DestinationSpaceScheduleResult(
            IsSafe: true,
            RequiresReordering: requiresReordering,
            OrderedActions: orderedActions.ToArray(),
            Volumes: volumes,
            Findings: []);
    }

    public static bool HasSpaceAffectingActions(SyncPlan plan) =>
        plan.Actions.Any(IsSpaceAffecting);

    public static string FormatBlockReason(DestinationSpaceScheduleResult result)
    {
        if (result.IsSafe && result.RequiresReordering)
        {
            return "Destination-space safety requires executing approved actions in a different order, but scheduled execution ordering is not enabled yet.";
        }

        if (result.Findings.Count == 0)
            return "Destination-space safety could not be proved.";

        return "Destination-space safety could not be proved: " +
            string.Join("; ", result.Findings.Select(f => f.Message));
    }

    private static bool IsSpaceAffecting(SyncAction action) =>
        action.Approval == PlanActionApproval.Process &&
        action.Type is SyncActionType.CopyNew or SyncActionType.CopyOverwrite;

    private static bool IsSpaceAffecting(DestinationSpaceAction action) =>
        action.Approval == PlanActionApproval.Process &&
        action.Type is SyncActionType.CopyNew or SyncActionType.CopyOverwrite;

    internal SyncPlan ResolveReservationRoots(SyncPlan plan) => PlanExecutionAdmission.ReservesPaths(plan)
        ? plan with
        {
            LeftRoot = _fileSystem.ResolveStorageLocation(plan.LeftRoot).CanonicalPath,
            RightRoot = _fileSystem.ResolveStorageLocation(plan.RightRoot).CanonicalPath
        }
        : plan;

    private ModeledAction ToModeledAction(
        DestinationSpaceAction action, Dictionary<string, (string ProbePath, string VolumeKey)> directories)
    {
        var target = Path.GetFullPath(action.DestinationPath);
        var parent = Path.GetDirectoryName(target) ?? target;
        if (!directories.TryGetValue(parent, out var storage))
        {
            var probePath = ResolveFreeSpaceProbePath(parent);
            storage = (probePath, _fileSystem.ResolveStorageLocation(probePath).VolumeKey);
            directories.Add(parent, storage);
        }

        return new ModeledAction(action, storage.ProbePath, storage.VolumeKey);
    }

    private SimulationResult Simulate(
        string volumeKey,
        string probePath,
        long availableBytes,
        IReadOnlyList<ModeledAction> orderedActions)
    {
        var options = _optionsProvider.DestinationSpaceOptions.Validate();
        var freeBytes = availableBytes;
        var minimumFreeBytes = availableBytes;
        var peakStagingBytes = 0L;
        var findings = new List<DestinationSpaceScheduleFinding>();
        var capacity = SummarizeVolumeCapacity(availableBytes, orderedActions, options.MinimumFreeBytes);

        foreach (var action in orderedActions)
        {
            if (action.ExpectedSizeBytes is not { } stageBytes)
                continue;

            peakStagingBytes = Math.Max(peakStagingBytes, stageBytes);
            var freeAfterStaging = freeBytes - stageBytes;
            minimumFreeBytes = Math.Min(minimumFreeBytes, freeAfterStaging);

            if (freeAfterStaging < options.MinimumFreeBytes)
            {
                findings.Add(InsufficientFinding(
                    action,
                    volumeKey,
                    freeBytes,
                    options.MinimumFreeBytes - freeAfterStaging,
                    capacity,
                    options));
                break;
            }

            freeBytes = FinalFreeBytesAfterAction(freeBytes, action);
            minimumFreeBytes = Math.Min(minimumFreeBytes, freeBytes);

            if (freeBytes < options.MinimumFreeBytes)
            {
                findings.Add(InsufficientFinding(
                    action,
                    volumeKey,
                    freeBytes,
                    options.MinimumFreeBytes - freeBytes,
                    capacity,
                    options));
                break;
            }
        }

        var volume = new DestinationSpaceVolumeSchedule(
            VolumeKey: volumeKey,
            ProbePath: probePath,
            AvailableBytes: availableBytes,
            MinimumFreeBytes: options.MinimumFreeBytes,
            MinimumProjectedFreeBytes: minimumFreeBytes,
            PeakStagingBytes: peakStagingBytes,
            OrderedActionIds: orderedActions.Select(a => a.Action.ActionId).ToArray(),
            TotalActionBytes: capacity.TotalActionBytes);

        return new SimulationResult(findings.Count == 0, volume, orderedActions, findings);
    }

    private IReadOnlyList<ModeledAction> BuildOptimizedOrder(
        IReadOnlyList<ModeledAction> actions,
        long availableBytes)
    {
        var options = _optionsProvider.DestinationSpaceOptions.Validate();
        var remaining = actions.ToList();
        var ordered = new List<ModeledAction>(actions.Count);
        var freeBytes = availableBytes;

        while (remaining.Count > 0)
        {
            var candidates = remaining
                .Where(a => a.ExpectedSizeBytes is { } stageBytes &&
                            freeBytes - stageBytes >= options.MinimumFreeBytes)
                .ToArray();

            if (candidates.Length == 0)
            {
                ordered.AddRange(remaining.OrderBy(a => a.Action.OriginalIndex));
                break;
            }

            var next = candidates
                .Where(IsShrinkingOverwrite)
                .OrderByDescending(ReleaseBytes)
                .ThenBy(a => a.ExpectedSizeBytes)
                .ThenBy(a => a.Action.OriginalIndex)
                .FirstOrDefault();

            next ??= candidates
                .OrderByDescending(a => a.ExpectedSizeBytes)
                .ThenBy(a => a.Action.OriginalIndex)
                .First();

            ordered.Add(next);
            remaining.Remove(next);
            freeBytes = FinalFreeBytesAfterAction(freeBytes, next);
        }

        return ordered;
    }

    private DestinationSpaceScheduleFinding InsufficientFinding(
        ModeledAction action,
        string volumeKey,
        long freeBeforeAction,
        long missingBytes,
        VolumeCapacitySummary capacity,
        DestinationSpaceSchedulerOptions options) =>
        new(
            Code: "DESTINATION_SPACE_INSUFFICIENT",
            Message:
                $"Destination volume '{volumeKey}' does not have enough usable free space for the approved actions. " +
                FormatCapacitySummary(capacity, options.MinimumFreeBytes, freeBeforeAction),
            VolumeKey: volumeKey,
            ActionId: action.Action.ActionId,
            MissingBytes: Math.Max(missingBytes, 0));

    private static VolumeCapacitySummary SummarizeVolumeCapacity(
        long availableBytes,
        IReadOnlyList<ModeledAction> orderedActions,
        long minimumFreeBytes)
    {
        var finalFreeBytes = availableBytes;
        var totalActionBytes = 0L;

        foreach (var action in orderedActions)
        {
            if (action.ExpectedSizeBytes is not { } stageBytes)
                continue;

            totalActionBytes = SaturatingAdd(totalActionBytes, stageBytes);
            finalFreeBytes = FinalFreeBytesAfterAction(finalFreeBytes, action);
        }

        return new VolumeCapacitySummary(
            AvailableBytes: availableBytes,
            TotalActionBytes: totalActionBytes,
            FinalProjectedFreeBytes: finalFreeBytes,
            RequiredAdditionalBytes: Math.Max(0L, minimumFreeBytes - finalFreeBytes));
    }

    private static string FormatCapacitySummary(
        VolumeCapacitySummary capacity,
        long minimumFreeBytes,
        long freeBeforeFailedAction)
    {
        var text =
            $"The volume has {PreflightService.FormatBytes(capacity.AvailableBytes)} available; " +
            $"approved copy data on this volume totals {PreflightService.FormatBytes(capacity.TotalActionBytes)}.";

        if (capacity.RequiredAdditionalBytes > 0)
        {
            return text + " " +
                "After approved overwrites/replacements, the run would still be " +
                $"{PreflightService.FormatBytes(capacity.RequiredAdditionalBytes)} short of the required " +
                $"{PreflightService.FormatBytes(minimumFreeBytes)} free-space buffer.";
        }

        return text + " " +
            "After approved overwrites/replacements, final capacity fits, but there is not enough temporary " +
            $"staging room to keep the required {PreflightService.FormatBytes(minimumFreeBytes)} free-space buffer. " +
            $"{PreflightService.FormatBytes(Math.Max(freeBeforeFailedAction, 0))} was projected before the step that failed.";
    }

    private static long FinalFreeBytesAfterAction(long freeBytes, ModeledAction action)
    {
        var stageBytes = action.ExpectedSizeBytes ?? 0L;
        return action.Action.Type switch
        {
            SyncActionType.CopyOverwrite => freeBytes + (action.Action.ExpectedDestinationSizeBytes ?? 0L) - stageBytes,
            SyncActionType.CopyNew => freeBytes - stageBytes,
            _ => freeBytes
        };
    }

    private static bool IsShrinkingOverwrite(ModeledAction action) =>
        action.Action.Type == SyncActionType.CopyOverwrite &&
        action.Action.ExpectedDestinationSizeBytes is { } destinationBytes &&
        action.ExpectedSizeBytes is { } sourceBytes &&
        destinationBytes > sourceBytes;

    private static long ReleaseBytes(ModeledAction action) =>
        Math.Max(0L, (action.Action.ExpectedDestinationSizeBytes ?? 0L) - (action.ExpectedSizeBytes ?? 0L));

    private static long SaturatingAdd(long left, long right) =>
        left > long.MaxValue - right ? long.MaxValue : left + right;

    private static IReadOnlyList<DestinationSpaceScheduledAction> ToScheduledActions(
        IEnumerable<ModeledAction> actions) =>
        actions
            .Select((a, order) => new DestinationSpaceScheduledAction(
                a.Action.ActionId,
                a.Action.OriginalIndex,
                ScheduledIndex: order,
                a.VolumeKey))
            .ToArray();

    private string ResolveFreeSpaceProbePath(string path)
    {
        var full = Path.IsPathRooted(path) ? path : Path.GetFullPath(path);
        var candidate = Path.TrimEndingDirectorySeparator(full);

        while (!string.IsNullOrWhiteSpace(candidate))
        {
            if (_fileSystem.DirectoryExists(candidate))
                return candidate;

            var parent = Path.GetDirectoryName(candidate);
            if (string.IsNullOrWhiteSpace(parent) ||
                string.Equals(parent, candidate, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            candidate = parent;
        }

        var root = Path.GetPathRoot(full);
        return string.IsNullOrWhiteSpace(root) ? full : root;
    }

    private static string CombineUnderRoot(string root, RelativeFilePath rel)
    {
        var candidate = Path.GetFullPath(Path.Combine(
            root,
            rel.Value.Replace('/', Path.DirectorySeparatorChar)));
        var normalizedRoot = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!candidate.StartsWith(normalizedRoot + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(candidate, normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Relative path escaped destination root.");
        }

        return candidate;
    }

    // Associates an approved copy with its probed capacity volume.
    private sealed record ModeledAction(
        DestinationSpaceAction Action,
        string ProbePath,
        string VolumeKey)
    {
        public long? ExpectedSizeBytes => Action.ExpectedSizeBytes;
    }

    // Reports whether the modeled action order fits and identifies any blocking capacity evidence.
    private sealed record SimulationResult(
        bool IsSafe,
        DestinationSpaceVolumeSchedule Volume,
        IReadOnlyList<ModeledAction> OrderedActions,
        IReadOnlyList<DestinationSpaceScheduleFinding> Findings);

    // Totals required staging bytes for the plan's actions on one volume.
    private sealed record VolumeCapacitySummary(
        long AvailableBytes,
        long TotalActionBytes,
        long FinalProjectedFreeBytes,
        long RequiredAdditionalBytes);

    // Keeps scheduler settings fixed for callers without runtime configuration.
    private sealed class StaticDestinationSpaceSchedulerOptionsProvider : IDestinationSpaceSchedulerOptionsProvider
    {
        public StaticDestinationSpaceSchedulerOptionsProvider(DestinationSpaceSchedulerOptions options)
        {
            DestinationSpaceOptions = options.Validate();
        }

        public DestinationSpaceSchedulerOptions DestinationSpaceOptions { get; }
    }
}

// Supplies current capacity settings to the scheduler.
public interface IDestinationSpaceSchedulerOptionsProvider
{
    DestinationSpaceSchedulerOptions DestinationSpaceOptions { get; }
}

// Sets the minimum capacity reserve considered during copy admission.
public sealed record DestinationSpaceSchedulerOptions
{
    public long MinimumFreeBytes { get; init; } = DestinationSpaceScheduler.DefaultMinimumFreeBytes;

    public DestinationSpaceSchedulerOptions Validate()
    {
        if (MinimumFreeBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(MinimumFreeBytes), "Minimum free bytes must be zero or greater.");

        return this;
    }
}

// Describes the destination and file sizes needed for one capacity calculation.
public sealed record DestinationSpaceAction(
    string ActionId,
    string DestinationPath,
    SyncActionType Type,
    PlanActionApproval Approval,
    long? ExpectedSizeBytes,
    long? ExpectedDestinationSizeBytes,
    int OriginalIndex);

// Identifies an action and the position the capacity calculation assigned to it.
public sealed record DestinationSpaceScheduledAction(
    string ActionId,
    int OriginalIndex,
    int ScheduledIndex,
    string VolumeKey);

// Summarizes available space and projected demand on one destination volume.
public sealed record DestinationSpaceVolumeSchedule(
    string VolumeKey,
    string ProbePath,
    long AvailableBytes,
    long MinimumFreeBytes,
    long MinimumProjectedFreeBytes,
    long PeakStagingBytes,
    IReadOnlyList<string> OrderedActionIds,
    long TotalActionBytes = 0);

// Explains the operation and volume for which the capacity proof failed.
public sealed record DestinationSpaceScheduleFinding(
    string Code,
    string Message,
    string VolumeKey,
    string? ActionId,
    long? MissingBytes);

// Returns per-volume capacity evidence and whether the approved order can run.
public sealed record DestinationSpaceScheduleResult(
    bool IsSafe,
    bool RequiresReordering,
    IReadOnlyList<DestinationSpaceScheduledAction> OrderedActions,
    IReadOnlyList<DestinationSpaceVolumeSchedule> Volumes,
    IReadOnlyList<DestinationSpaceScheduleFinding> Findings)
{
    public static DestinationSpaceScheduleResult Safe(
        IReadOnlyList<DestinationSpaceScheduledAction> orderedActions,
        IReadOnlyList<DestinationSpaceVolumeSchedule> volumes,
        bool RequiresReordering) =>
        new(true, RequiresReordering, orderedActions, volumes, []);
}
