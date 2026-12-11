namespace AegisSync.Application;

public sealed class SetupDataResetService
{
    private readonly IJobStore _jobs;
    private readonly IWizardTaskStore _wizardTasks;
    private readonly ISetupDataCleaner _cleaner;

    public SetupDataResetService(
        IJobStore jobs,
        IWizardTaskStore wizardTasks,
        ISetupDataCleaner cleaner)
    {
        _jobs = jobs;
        _wizardTasks = wizardTasks;
        _cleaner = cleaner;
    }

    public async Task<SetupDataResetResult> ResetAsync(
        SetupDataResetRequest request,
        CancellationToken cancellationToken = default)
    {
        var blocker = await FindBlockerAsync(cancellationToken);
        if (blocker is not null)
            return new SetupDataResetResult(blocker.ErrorCode, blocker.ActiveRunIds, blocker.ActiveWizardTaskIds, []);

        var classified = await ClassifyTargetsAsync(request, cancellationToken);

        var rejected = classified
            .Where(t => t.Result.Status == SetupDataResetPathStatus.Rejected)
            .Select(t => t.Result)
            .ToArray();
        if (rejected.Length > 0)
        {
            return new SetupDataResetResult(
                "unsafe-clear-target",
                [],
                [],
                rejected);
        }

        var results = new List<SetupDataResetPathResult>(classified.Length);
        foreach (var target in classified)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var cleanup = await _cleaner.CleanAsync(target.CleanupTarget!, cancellationToken);
            results.Add(target.Result with
            {
                Status = cleanup.Status,
                WasPresent = cleanup.WasPresent,
                DeletedEntries = cleanup.DeletedEntries,
                Reason = cleanup.Reason
            });
        }

        return new SetupDataResetResult(null, [], [], results);
    }

    public async Task<SetupDataResetPreviewResult> PreviewAsync(
        SetupDataResetRequest request,
        CancellationToken cancellationToken = default)
    {
        var blocker = await FindBlockerAsync(cancellationToken);
        if (blocker is not null)
            return new SetupDataResetPreviewResult(blocker.ErrorCode, blocker.ActiveRunIds, blocker.ActiveWizardTaskIds, []);

        var classified = await ClassifyTargetsAsync(request, cancellationToken);

        var rejected = classified
            .Where(t => t.Result.Status == SetupDataResetPathStatus.Rejected)
            .Select(t => ToRejectedPreview(t.Result))
            .ToArray();
        if (rejected.Length > 0)
        {
            return new SetupDataResetPreviewResult(
                "unsafe-clear-target",
                [],
                [],
                rejected);
        }

        var previews = new List<SetupDataResetPathPreview>(classified.Length);
        foreach (var target in classified)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var preview = await _cleaner.PreviewAsync(target.CleanupTarget!, cancellationToken);
            previews.Add(new SetupDataResetPathPreview(
                target.Result.Name,
                target.Result.Path,
                target.Result.Kind,
                target.Result.Mode,
                preview.Status,
                preview.WasPresent,
                preview.Entries,
                preview.Reason));
        }

        return new SetupDataResetPreviewResult(null, [], [], previews);
    }

    private async Task<SetupDataResetBlocker?> FindBlockerAsync(CancellationToken cancellationToken)
    {
        var activeJobs = await _jobs.ListNonTerminalJobsAsync(cancellationToken);
        if (activeJobs.Count > 0)
        {
            return new SetupDataResetBlocker(
                "active-jobs-present",
                activeJobs.Select(j => j.RunId).ToArray(),
                []);
        }

        var activeTasks = _wizardTasks.List()
            .Where(t => !IsTerminalWizardTask(t.Status))
            .Select(t => t.TaskId)
            .ToArray();
        if (activeTasks.Length > 0)
        {
            return new SetupDataResetBlocker(
                "active-wizard-tasks-present",
                [],
                activeTasks);
        }

        return null;
    }

    private static SetupDataResetPathPreview ToRejectedPreview(SetupDataResetPathResult path) =>
        new(
            path.Name,
            path.Path,
            path.Kind,
            path.Mode,
            SetupDataResetPreviewPathStatus.Rejected,
            path.WasPresent,
            [],
            path.Reason);

    private async Task<ClassifiedResetTarget[]> ClassifyTargetsAsync(
        SetupDataResetRequest request,
        CancellationToken cancellationToken)
    {
        var classified = new List<ClassifiedResetTarget>();
        foreach (var target in request.Targets.Where(t => !string.IsNullOrWhiteSpace(t.Path)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            classified.Add(await ClassifyAsync(target, cancellationToken));
        }

        return classified
            .GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToArray();
    }

    private async Task<ClassifiedResetTarget> ClassifyAsync(
        SetupDataResetTarget target,
        CancellationToken cancellationToken)
    {
        if (!TryNormalizePath(target.Path, out var normalized, out var rejectReason))
        {
            return ClassifiedResetTarget.Rejected(target, target.Path, rejectReason);
        }

        var hasOwnershipMarker = await _cleaner.HasValidOwnershipMarkerAsync(
            normalized,
            target.Kind,
            cancellationToken);

        var mode = target.IsKnownOwnedRoot || hasOwnershipMarker
            ? SetupDataResetCleanupMode.OwnedRootContents
            : SetupDataResetCleanupMode.OwnedArtifactsOnly;

        return ClassifiedResetTarget.Cleanable(
            target with { Path = normalized },
            mode);
    }

    private static bool TryNormalizePath(string path, out string normalized, out string reason)
    {
        normalized = "";
        reason = "";

        if (string.IsNullOrWhiteSpace(path))
        {
            reason = "Path is empty.";
            return false;
        }

        if (!Path.IsPathFullyQualified(path))
        {
            reason = "Path is not fully qualified.";
            return false;
        }

        normalized = Path.GetFullPath(path);
        var root = Path.GetPathRoot(normalized);
        if (string.IsNullOrWhiteSpace(root))
        {
            reason = "Path has no filesystem root.";
            return false;
        }

        if (PathsEqual(normalized, root))
        {
            reason = "Filesystem roots are not reset targets.";
            return false;
        }

        var protectedRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
        };

        foreach (var protectedRoot in protectedRoots)
        {
            if (!string.IsNullOrWhiteSpace(protectedRoot) && PathsEqual(normalized, protectedRoot))
            {
                reason = "Broad system or user roots are not reset targets.";
                return false;
            }
        }

        return true;
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(TrimSeparators(Path.GetFullPath(left)), TrimSeparators(Path.GetFullPath(right)), StringComparison.OrdinalIgnoreCase);

    private static string TrimSeparators(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool IsTerminalWizardTask(string status) =>
        status is "Succeeded" or "Failed" or "Cancelled";

    private sealed record SetupDataResetBlocker(
        string ErrorCode,
        IReadOnlyList<string> ActiveRunIds,
        IReadOnlyList<string> ActiveWizardTaskIds);

    private sealed record ClassifiedResetTarget(
        string Path,
        SetupDataResetCleanupTarget? CleanupTarget,
        SetupDataResetPathResult Result)
    {
        public static ClassifiedResetTarget Cleanable(
            SetupDataResetTarget target,
            SetupDataResetCleanupMode mode) =>
            new(
                target.Path,
                new SetupDataResetCleanupTarget(target.Name, target.Path, target.Kind, mode),
                new SetupDataResetPathResult(
                    target.Name,
                    target.Path,
                    target.Kind,
                    mode,
                    SetupDataResetPathStatus.Skipped,
                    WasPresent: false,
                    DeletedEntries: 0));

        public static ClassifiedResetTarget Rejected(
            SetupDataResetTarget target,
            string path,
            string reason) =>
            new(
                path,
                null,
                new SetupDataResetPathResult(
                    target.Name,
                    path,
                    target.Kind,
                    null,
                    SetupDataResetPathStatus.Rejected,
                    WasPresent: false,
                    DeletedEntries: 0,
                    reason));
    }
}
