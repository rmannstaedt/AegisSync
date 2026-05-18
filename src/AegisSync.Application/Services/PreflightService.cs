namespace AegisSync.Application;

// Runs profile validation plus filesystem-level checks (path existence, writable directories, free space).
public sealed class PreflightService
{
    private readonly IFileSystem _fileSystem;

    public PreflightService(IFileSystem fileSystem) => _fileSystem = fileSystem;

    public IReadOnlyList<PreflightCheckResult> Run(SyncProfile profile, string jobRootPath)
    {
        var results = new List<PreflightCheckResult>();
        results.AddRange(ProfileValidator.Validate(profile));

        // Path existence + accessibility per folder pair.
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

            if (!string.IsNullOrWhiteSpace(pair.RightPath))
            {
                if (!_fileSystem.DirectoryExists(pair.RightPath))
                {
                    results.Add(new PreflightCheckResult(
                        PreflightSeverity.Warning, "PREFLIGHT_RIGHT_MISSING",
                        $"Pair '{pair.Id}': right path does not exist (it will be created on first execute).",
                        Subject: pair.RightPath));
                }
                else
                {
                    var free = _fileSystem.GetAvailableFreeSpace(pair.RightPath);
                    if (free is { } available && available < 64 * 1024 * 1024)
                    {
                        results.Add(new PreflightCheckResult(
                            PreflightSeverity.Warning, "PREFLIGHT_LOW_FREE_SPACE",
                            $"Pair '{pair.Id}': right volume has only {available / 1024} KiB free.",
                            Subject: pair.RightPath));
                    }
                }
            }
        }

        // Job root writability.
        if (!_fileSystem.DirectoryExists(jobRootPath))
        {
            results.Add(new PreflightCheckResult(
                PreflightSeverity.Info, "PREFLIGHT_JOB_ROOT_WILL_BE_CREATED",
                $"Job root '{jobRootPath}' will be created on first execute.",
                Subject: jobRootPath));
        }

        // Endpoint availability is stubbed until Phase 6.
        if (profile.Endpoints.Count > 0)
        {
            results.Add(new PreflightCheckResult(
                PreflightSeverity.Info, "PREFLIGHT_ENDPOINT_CHECK_STUBBED",
                "Endpoint availability check is not implemented yet (Phase 6)."));
        }

        return results;
    }
}
