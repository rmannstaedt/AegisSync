namespace AegisSync.Application;

// Runs profile validation plus filesystem-level checks (path existence, writable directories, free space).
//
// When a plan is supplied, destination-space checks prove the approved space-affecting actions
// preserve a hard post-step free-space buffer on the destination volume. Without a plan, low
// free space is advisory because the user can still deselect actions during plan review.
public sealed class PreflightService
{
    // 1 GiB = 1024^3 bytes (binary-prefix interpretation).
    private const long DefaultLowFreeSpaceThresholdBytes = 1024L * 1024 * 1024;

    private readonly IFileSystem _fileSystem;
    private readonly DestinationSpaceScheduler _destinationSpaceScheduler;

    public PreflightService(
        IFileSystem fileSystem,
        DestinationSpaceScheduler? destinationSpaceScheduler = null)
    {
        _fileSystem = fileSystem;
        _destinationSpaceScheduler = destinationSpaceScheduler ?? new DestinationSpaceScheduler(fileSystem);
    }

    public IReadOnlyList<PreflightCheckResult> Run(
        SyncProfile profile,
        string jobRootPath,
        SyncPlan? plan = null,
        EndpointJobRootMap? endpointJobRoots = null,
        DestinationCapacityEstimate? destinationCapacityEstimate = null)
    {
        var results = new List<PreflightCheckResult>();
        results.AddRange(ProfileValidator.Validate(profile));

        foreach (var pair in profile.FolderPairs.Where(p => p.IsEnabled))
        {
            // Only the assigned endpoint can distinguish a missing two-way root from unavailable storage.
            if (pair.SyncMode == SyncMode.TwoWay)
                continue;

            var source = pair.SourcePath;
            var destination = pair.DestinationPath;
            var sourceIsLeft = pair.SyncMode.SourceSide() == EndpointSide.Left;
            if (!string.IsNullOrWhiteSpace(source) && !_fileSystem.DirectoryExists(source))
            {
                results.Add(new PreflightCheckResult(
                    PreflightSeverity.Error, sourceIsLeft ? "PREFLIGHT_LEFT_MISSING" : "PREFLIGHT_RIGHT_MISSING",
                    "Source folder does not exist.",
                    Subject: source));
            }

            if (string.IsNullOrWhiteSpace(destination)) continue;

            if (!_fileSystem.DirectoryExists(destination))
            {
                results.Add(new PreflightCheckResult(
                    PreflightSeverity.Warning, sourceIsLeft ? "PREFLIGHT_RIGHT_MISSING" : "PREFLIGHT_LEFT_MISSING",
                    "Destination folder does not exist. AegisSync will create it when the run starts.",
                    Subject: destination));
            }

            if (plan is not null &&
                PathsEqual(destination, plan.DestinationRoot) &&
                DestinationSpaceScheduler.HasSpaceAffectingActions(plan))
            {
                results.AddRange(RunDestinationSpaceSchedule([plan], destination));
            }
            else if (destinationCapacityEstimate is not null)
            {
                results.AddRange(RunDestinationCapacityEstimate(destination, destinationCapacityEstimate));
            }
            else
            {
                var free = _fileSystem.GetAvailableFreeSpace(ResolveFreeSpaceProbePath(destination));
                if (free is not { } available) continue;

                if (available < DefaultLowFreeSpaceThresholdBytes)
                {
                    results.Add(new PreflightCheckResult(
                        PreflightSeverity.Warning, "PREFLIGHT_LOW_FREE_SPACE",
                        $"Destination volume has {FormatBytes(available)} free, below the recommended floor of {FormatBytes(DefaultLowFreeSpaceThresholdBytes)}. You can continue to plan review and deselect actions; the final Run step will still block if the approved actions do not fit.",
                        Subject: destination));
                }
                else if (available < DefaultLowFreeSpaceThresholdBytes * 2)
                {
                    // No plan supplied; raise a Warning when free space is near the floor.
                    results.Add(new PreflightCheckResult(
                        PreflightSeverity.Warning, "PREFLIGHT_LOW_FREE_SPACE",
                        $"Destination volume has {FormatBytes(available)} free.",
                        Subject: destination));
                }
            }
        }

        if (profile.Endpoints.Count > 0)
        {
            var roots = endpointJobRoots ?? EndpointJobRootMap.Empty;
            if (roots.IsEmpty)
            {
                results.Add(new PreflightCheckResult(
                    PreflightSeverity.Error, "PREFLIGHT_ENDPOINT_JOBS_NOT_CONFIGURED",
                    "Profile declares endpoint(s), but no endpoint job roots are configured."));
            }
            else
            {
                foreach (var endpoint in profile.Endpoints)
                {
                    if (!roots.RootsByEndpointId.TryGetValue(endpoint.Id, out var root) ||
                        string.IsNullOrWhiteSpace(root))
                    {
                        results.Add(new PreflightCheckResult(
                            PreflightSeverity.Error,
                            "PREFLIGHT_ENDPOINT_JOBS_NOT_CONFIGURED",
                            $"No endpoint job root is configured for endpoint '{endpoint.Id}'.",
                            Subject: endpoint.Id));
                    }
                    else if (!_fileSystem.DirectoryExists(root))
                    {
                        results.Add(new PreflightCheckResult(
                            PreflightSeverity.Error,
                            "PREFLIGHT_ENDPOINT_JOBS_MISSING",
                            $"Endpoint job root for endpoint '{endpoint.Id}' is not reachable.",
                            Subject: root));
                    }
                    else
                    {
                        results.Add(new PreflightCheckResult(
                            PreflightSeverity.Info,
                            "PREFLIGHT_ENDPOINT_JOBS_REACHABLE",
                            $"Endpoint job root for endpoint '{endpoint.Id}' is reachable.",
                            Subject: root));
                    }
                }
            }
        }

        return results;
    }

    public IReadOnlyList<PreflightCheckResult> RunDestinationSpaceSchedule(
        IReadOnlyList<SyncPlan> plans,
        string? subject = null,
        bool endpointBatches = false)
    {
        var schedule = endpointBatches
            ? _destinationSpaceScheduler.ScheduleEndpointBatches(plans)
            : _destinationSpaceScheduler.Schedule(plans);
        var results = new List<PreflightCheckResult>();

        if (!schedule.IsSafe)
        {
            foreach (var finding in schedule.Findings)
            {
                results.Add(new PreflightCheckResult(
                    PreflightSeverity.Error,
                    PreflightCodeFor(finding),
                    finding.Message,
                    Subject: string.IsNullOrWhiteSpace(subject) ? finding.VolumeKey : subject));
            }
        }

        if (schedule.IsSafe && schedule.RequiresReordering)
        {
            results.Add(new PreflightCheckResult(
                PreflightSeverity.Error,
                "PREFLIGHT_DESTINATION_SPACE_REORDER_REQUIRED",
                DestinationSpaceScheduler.FormatBlockReason(schedule),
                Subject: subject));
        }

        return results;
    }

    private IReadOnlyList<PreflightCheckResult> RunDestinationCapacityEstimate(
        string destination,
        DestinationCapacityEstimate estimate)
    {
        var results = new List<PreflightCheckResult>();
        var available = _fileSystem.GetAvailableFreeSpace(ResolveFreeSpaceProbePath(destination));
        if (available is null)
        {
            results.Add(new PreflightCheckResult(
                PreflightSeverity.Error,
                "PREFLIGHT_DESTINATION_SPACE_UNKNOWN",
                "Available destination free space could not be read.",
                Subject: destination));
            return results;
        }

        var requiredBytes = Math.Max(estimate.RequiredBytes, 0L);
        var requiredWithBuffer = SaturatingAdd(
            requiredBytes,
            DestinationSpaceScheduler.DefaultMinimumFreeBytes);
        if (available >= requiredWithBuffer)
            return results;

        var reason = string.IsNullOrWhiteSpace(estimate.Reason)
            ? "the estimated copy set"
            : estimate.Reason.Trim();
        results.Add(new PreflightCheckResult(
            PreflightSeverity.Error,
            "PREFLIGHT_INSUFFICIENT_FREE_SPACE",
            $"Destination volume has {FormatBytes(available.Value)} free, but {reason} requires " +
            $"{FormatBytes(requiredBytes)} plus a {FormatBytes(DestinationSpaceScheduler.DefaultMinimumFreeBytes)} buffer.",
            Subject: destination));
        return results;
    }

    private static string PreflightCodeFor(DestinationSpaceScheduleFinding finding) =>
        finding.Code switch
        {
            "DESTINATION_SPACE_INSUFFICIENT" => "PREFLIGHT_INSUFFICIENT_FREE_SPACE",
            "DESTINATION_SPACE_UNAVAILABLE" => "PREFLIGHT_DESTINATION_SPACE_UNKNOWN",
            "DESTINATION_SPACE_SIZE_UNKNOWN" => "PREFLIGHT_DESTINATION_SPACE_SIZE_UNKNOWN",
            _ => "PREFLIGHT_DESTINATION_SPACE_UNPROVED"
        };

    private static bool PathsEqual(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        return string.Equals(NormalizePath(a), NormalizePath(b), StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePath(string path)
    {
        var full = Path.IsPathRooted(path) ? path : Path.GetFullPath(path);
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private string ResolveFreeSpaceProbePath(string path)
    {
        var full = Path.IsPathRooted(path) ? path : Path.GetFullPath(path);
        var candidate = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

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

    // File-manager style formatting with binary-valued units.
    // 1 KB = 1024 B, 1 MB = 1024 KB, 1 GB = 1024 MB.
    public static string FormatBytes(long bytes)
    {
        const long KB = 1024;
        const long MB = 1024 * KB;
        const long GB = 1024 * MB;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (bytes < 0)
            return "-" + FormatBytes(bytes == long.MinValue ? long.MaxValue : -bytes);
        if (bytes >= GB) return string.Format(inv, "{0:0.##} GB", bytes / (double)GB);
        if (bytes >= MB) return string.Format(inv, "{0:0.##} MB", bytes / (double)MB);
        if (bytes >= KB) return string.Format(inv, "{0:0.##} KB", bytes / (double)KB);
        return $"{bytes} B";
    }

    private static long SaturatingAdd(long left, long right) =>
        left > long.MaxValue - right ? long.MaxValue : left + right;
}

// Describes estimated new payload demand before checksum preparation starts.
public sealed record DestinationCapacityEstimate(
    long RequiredBytes,
    string? Reason = null);
