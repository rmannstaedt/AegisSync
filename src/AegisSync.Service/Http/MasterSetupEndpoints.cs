namespace AegisSync.Service.Http;

public static class MasterSetupEndpoints
{
    public static void MapAll(WebApplication app)
    {
        app.MapDelete("/setup/data", async (
            MasterServiceOptions options,
            WizardWorkspaceOptions workspace,
            IJobStore jobStore,
            WizardTaskService wizardTasks,
            CancellationToken ct) =>
        {
            var activeJobs = await jobStore.ListNonTerminalJobsAsync(ct);
            if (activeJobs.Count > 0)
            {
                return Results.Conflict(new
                {
                    error = "active-jobs-present",
                    runIds = activeJobs.Select(j => j.RunId).ToArray()
                });
            }

            wizardTasks.ClearAll();

            var roots = BuildClearRoots(options, workspace);
            var unsafeRoots = roots.Where(r => !IsSafeClearRoot(r.Path)).ToArray();
            if (unsafeRoots.Length > 0)
            {
                return Results.BadRequest(new
                {
                    error = "unsafe-clear-root",
                    paths = unsafeRoots.Select(r => new { r.Name, r.Path }).ToArray()
                });
            }

            var results = new List<ClearDataPathResultDto>(roots.Count);
            foreach (var root in roots)
            {
                ct.ThrowIfCancellationRequested();
                results.Add(ClearDirectoryContents(root.Name, root.Path));
            }

            return Results.Ok(new ClearAllDataResultDto(results));
        });
    }

    private static IReadOnlyList<ClearRoot> BuildClearRoots(
        MasterServiceOptions options,
        WizardWorkspaceOptions workspace)
    {
        var roots = new List<ClearRoot>
        {
            new("Submit queue", options.SubmitFolder),
            new("Jobs", options.JobsRoot),
            new("Scratch", workspace.ResolveScratchFolder())
        };

        if (!string.IsNullOrWhiteSpace(options.EndpointJobsFolder))
            roots.Add(new ClearRoot("Endpoint jobs", options.EndpointJobsFolder));
        if (!string.IsNullOrWhiteSpace(options.ProfilesFolder))
            roots.Add(new ClearRoot("Profiles", options.ProfilesFolder));
        if (!string.IsNullOrWhiteSpace(workspace.DeepVerificationRoot))
            roots.Add(new ClearRoot("Deep verification reports", workspace.ResolveDeepVerificationRoot()));

        return roots
            .Where(r => !string.IsNullOrWhiteSpace(r.Path))
            .Select(r => r with { Path = Path.GetFullPath(r.Path) })
            .GroupBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToArray();
    }

    private static bool IsSafeClearRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        if (!Path.IsPathFullyQualified(path))
            return false;

        var fullPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(root))
            return false;
        if (string.Equals(
            fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var protectedRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
        };

        return !protectedRoots.Any(protectedRoot =>
            !string.IsNullOrWhiteSpace(protectedRoot) &&
            string.Equals(
                fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(protectedRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase));
    }

    private static ClearDataPathResultDto ClearDirectoryContents(string name, string path)
    {
        var wasPresent = Directory.Exists(path);
        var deleted = 0;

        if (wasPresent)
        {
            foreach (var file in Directory.EnumerateFiles(path))
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
                deleted++;
            }

            foreach (var directory in Directory.EnumerateDirectories(path))
            {
                ResetAttributes(directory);
                Directory.Delete(directory, recursive: true);
                deleted++;
            }
        }

        Directory.CreateDirectory(path);
        return new ClearDataPathResultDto(name, path, wasPresent, deleted);
    }

    private static void ResetAttributes(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        foreach (var child in Directory.EnumerateDirectories(directory, "*", SearchOption.AllDirectories))
            File.SetAttributes(child, FileAttributes.Normal);
        File.SetAttributes(directory, FileAttributes.Normal);
    }

    private sealed record ClearRoot(string Name, string Path);
}
