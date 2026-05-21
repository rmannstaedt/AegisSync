namespace AegisSync.Application;

// Runs profile validation plus filesystem-level checks (path existence, writable directories, free space).
//
// When a plan is supplied, free-space checks compare available space on each enabled pair's
// right volume against the sum of ExpectedSizeBytes for CopyNew/CopyOverwrite actions
// rooted under that pair. Without a plan, a conservative 1 GiB floor is used.
public sealed class PreflightService
{
    // 1 GiB = 1024^3 bytes (binary-prefix interpretation).
    private const long DefaultLowFreeSpaceThresholdBytes = 1024L * 1024 * 1024;

    private readonly IFileSystem _fileSystem;

    public PreflightService(IFileSystem fileSystem) => _fileSystem = fileSystem;

    public IReadOnlyList<PreflightCheckResult> Run(
        SyncProfile profile,
        string jobRootPath,
        SyncPlan? plan = null,
        string? endpointJobsFolder = null)
    {
        var results = new List<PreflightCheckResult>();
        results.AddRange(ProfileValidator.Validate(profile));

        var requiredByPair = ComputeRequiredBytesByPair(profile, plan);

        foreach (var pair in profile.FolderPairs.Where(p => p.IsEnabled))
        {
            if (!string.IsNullOrWhiteSpace(pair.LeftPath))
            {
                if (!_fileSystem.DirectoryExists(pair.LeftPath))
                {
                    results.Add(new PreflightCheckResult(
                        PreflightSeverity.Error, "PREFLIGHT_LEFT_MISSING",
                        $"Pair '{pair.Id}': left path does not exist.",
                        Subject: pair.LeftPath));
                }
            }

            if (string.IsNullOrWhiteSpace(pair.RightPath)) continue;

            if (!_fileSystem.DirectoryExists(pair.RightPath))
            {
                results.Add(new PreflightCheckResult(
                    PreflightSeverity.Warning, "PREFLIGHT_RIGHT_MISSING",
                    $"Pair '{pair.Id}': right path does not exist (it will be created on first execute).",
                    Subject: pair.RightPath));
                continue;
            }

            var free = _fileSystem.GetAvailableFreeSpace(pair.RightPath);
            if (free is not { } available) continue;

            var planSized = requiredByPair.TryGetValue(pair.Id, out var required);
            if (!planSized) required = DefaultLowFreeSpaceThresholdBytes;

            if (available < required)
            {
                results.Add(new PreflightCheckResult(
                    PreflightSeverity.Error, "PREFLIGHT_INSUFFICIENT_FREE_SPACE",
                    planSized
                        ? $"Pair '{pair.Id}': right volume has {FormatBytes(available)} free; plan needs {FormatBytes(required)}."
                        : $"Pair '{pair.Id}': right volume has {FormatBytes(available)} free; recommended floor is {FormatBytes(required)}.",
                    Subject: pair.RightPath));
            }
            else if (!planSized && available < DefaultLowFreeSpaceThresholdBytes * 2)
            {
                // No plan supplied; raise a Warning when free space is near the floor.
                results.Add(new PreflightCheckResult(
                    PreflightSeverity.Warning, "PREFLIGHT_LOW_FREE_SPACE",
                    $"Pair '{pair.Id}': right volume has {FormatBytes(available)} free.",
                    Subject: pair.RightPath));
            }
        }

        if (!_fileSystem.DirectoryExists(jobRootPath))
        {
            results.Add(new PreflightCheckResult(
                PreflightSeverity.Info, "PREFLIGHT_JOB_ROOT_WILL_BE_CREATED",
                $"Job root '{jobRootPath}' will be created on first execute.",
                Subject: jobRootPath));
        }

        if (profile.Endpoints.Count > 0)
        {
            if (string.IsNullOrWhiteSpace(endpointJobsFolder))
            {
                results.Add(new PreflightCheckResult(
                    PreflightSeverity.Error, "PREFLIGHT_ENDPOINT_JOBS_NOT_CONFIGURED",
                    "Profile declares endpoint(s), but no endpoint jobs folder is configured."));
            }
            else if (!_fileSystem.DirectoryExists(endpointJobsFolder))
            {
                results.Add(new PreflightCheckResult(
                    PreflightSeverity.Error, "PREFLIGHT_ENDPOINT_JOBS_MISSING",
                    $"Endpoint jobs folder '{endpointJobsFolder}' is not reachable.",
                    Subject: endpointJobsFolder));
            }
            else
            {
                results.Add(new PreflightCheckResult(
                    PreflightSeverity.Info, "PREFLIGHT_ENDPOINT_JOBS_REACHABLE",
                    $"Endpoint jobs folder '{endpointJobsFolder}' is reachable.",
                    Subject: endpointJobsFolder));
            }
        }

        return results;
    }

    private static Dictionary<string, long> ComputeRequiredBytesByPair(SyncProfile profile, SyncPlan? plan)
    {
        var byPair = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (plan is null) return byPair;

        var planBytes = plan.Actions
            .Where(a => a.Type is SyncActionType.CopyNew or SyncActionType.CopyOverwrite)
            .Sum(a => a.ExpectedSizeBytes ?? 0L);
        if (planBytes <= 0) return byPair;

        foreach (var pair in profile.FolderPairs.Where(p => p.IsEnabled))
        {
            if (PathsEqual(pair.RightPath, plan.RightRoot))
                byPair[pair.Id] = planBytes;
        }

        return byPair;
    }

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

    // Binary-prefix formatting: GiB / MiB / KiB depending on magnitude.
    // 1 KiB = 1024 B, 1 MiB = 1024 KiB, 1 GiB = 1024 MiB.
    public static string FormatBytes(long bytes)
    {
        const long KiB = 1024;
        const long MiB = 1024 * KiB;
        const long GiB = 1024 * MiB;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (bytes >= GiB) return string.Format(inv, "{0:0.##} GiB", bytes / (double)GiB);
        if (bytes >= MiB) return string.Format(inv, "{0:0.##} MiB", bytes / (double)MiB);
        if (bytes >= KiB) return string.Format(inv, "{0:0.##} KiB", bytes / (double)KiB);
        return $"{bytes} B";
    }
}
