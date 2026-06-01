namespace AegisSync.Infrastructure;

public sealed class FileSystemSetupDataCleaner : ISetupDataCleaner
{
    public Task<SetupDataResetCleanupPreview> PreviewAsync(
        SetupDataResetCleanupTarget target,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(BuildPreview(target, cancellationToken));
    }

    public Task<SetupDataResetCleanupResult> CleanAsync(
        SetupDataResetCleanupTarget target,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (target.Mode is not SetupDataResetCleanupMode.OwnedRootContents &&
            target.Mode is not SetupDataResetCleanupMode.OwnedArtifactsOnly)
        {
            return Task.FromResult(new SetupDataResetCleanupResult(
                WasPresent: false,
                DeletedEntries: 0,
                SetupDataResetPathStatus.Rejected,
                "Unknown setup-data cleanup mode."));
        }

        var preview = BuildPreview(target, cancellationToken);
        var deleted = 0;
        foreach (var entry in preview.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            deleted += entry.Kind switch
            {
                SetupDataResetPreviewItemKind.File => DeleteFileIfExists(entry.Path),
                SetupDataResetPreviewItemKind.Directory => DeleteDirectoryIfExists(entry.Path),
                _ => 0
            };
        }

        if (target.Mode == SetupDataResetCleanupMode.OwnedRootContents)
            Directory.CreateDirectory(target.Path);

        return Task.FromResult(preview.Status switch
        {
            SetupDataResetPreviewPathStatus.Missing => new SetupDataResetCleanupResult(
                WasPresent: false,
                DeletedEntries: 0,
                SetupDataResetPathStatus.Missing,
                preview.Reason),
            SetupDataResetPreviewPathStatus.Empty => new SetupDataResetCleanupResult(
                WasPresent: true,
                DeletedEntries: 0,
                SetupDataResetPathStatus.Skipped,
                preview.Reason),
            _ => new SetupDataResetCleanupResult(
                WasPresent: true,
                DeletedEntries: deleted,
                deleted > 0 ? SetupDataResetPathStatus.Cleared : SetupDataResetPathStatus.Skipped,
                deleted > 0 ? null : "No owned AegisSync artifacts were found.")
        });
    }

    private static SetupDataResetCleanupPreview BuildPreview(
        SetupDataResetCleanupTarget target,
        CancellationToken cancellationToken)
    {
        return target.Mode switch
        {
            SetupDataResetCleanupMode.OwnedRootContents => PreviewOwnedRoot(target.Path, cancellationToken),
            SetupDataResetCleanupMode.OwnedArtifactsOnly => PreviewOwnedArtifacts(target, cancellationToken),
            _ => new SetupDataResetCleanupPreview(
                WasPresent: false,
                Entries: [],
                SetupDataResetPreviewPathStatus.Rejected,
                "Unknown setup-data cleanup mode.")
        };
    }

    private static SetupDataResetCleanupPreview PreviewOwnedRoot(
        string path,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(path))
        {
            return new SetupDataResetCleanupPreview(
                WasPresent: false,
                Entries: [],
                SetupDataResetPreviewPathStatus.Missing,
                "Folder did not exist.");
        }

        var entries = Directory.EnumerateFiles(path)
            .Select(p => new SetupDataResetPreviewItem(p, SetupDataResetPreviewItemKind.File))
            .Concat(Directory.EnumerateDirectories(path)
                .Select(p => new SetupDataResetPreviewItem(p, SetupDataResetPreviewItemKind.Directory)))
            .OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        cancellationToken.ThrowIfCancellationRequested();
        return new SetupDataResetCleanupPreview(
            WasPresent: true,
            Entries: entries,
            entries.Length > 0 ? SetupDataResetPreviewPathStatus.WouldDelete : SetupDataResetPreviewPathStatus.Empty,
            entries.Length > 0 ? null : "Folder exists but has no entries.");
    }

    private static SetupDataResetCleanupPreview PreviewOwnedArtifacts(
        SetupDataResetCleanupTarget target,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(target.Path))
        {
            return new SetupDataResetCleanupPreview(
                WasPresent: false,
                Entries: [],
                SetupDataResetPreviewPathStatus.Missing,
                "Folder did not exist.");
        }

        var entries = (target.Kind switch
        {
            SetupDataResetTargetKind.SubmitQueue => PreviewSubmitArtifacts(target.Path, cancellationToken),
            SetupDataResetTargetKind.JobsRoot => PreviewJobArtifacts(target.Path, cancellationToken),
            SetupDataResetTargetKind.EndpointJobsRoot => PreviewEndpointJobArtifacts(target.Path, cancellationToken),
            SetupDataResetTargetKind.Profiles => PreviewProfileArtifacts(target.Path, cancellationToken),
            SetupDataResetTargetKind.WizardScratch => PreviewWizardScratchArtifacts(target.Path, cancellationToken),
            SetupDataResetTargetKind.DeepVerificationReports => PreviewDeepVerificationArtifacts(target.Path, cancellationToken),
            _ => Array.Empty<SetupDataResetPreviewItem>()
        }).OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToArray();

        return new SetupDataResetCleanupPreview(
            WasPresent: true,
            Entries: entries,
            entries.Length > 0 ? SetupDataResetPreviewPathStatus.WouldDelete : SetupDataResetPreviewPathStatus.Empty,
            entries.Length > 0 ? null : "No owned AegisSync artifacts were found.");
    }

    private static IReadOnlyList<SetupDataResetPreviewItem> PreviewSubmitArtifacts(
        string path,
        CancellationToken cancellationToken) =>
        PreviewFiles(path, "*.submit.json", cancellationToken)
            .Concat(PreviewFiles(path, "*.processing.json", cancellationToken))
            .Concat(PreviewDirectoryIfExists(Path.Combine(path, "failed-submissions")))
            .ToArray();

    private static IReadOnlyList<SetupDataResetPreviewItem> PreviewJobArtifacts(
        string path,
        CancellationToken cancellationToken)
    {
        var entries = new List<SetupDataResetPreviewItem>();
        foreach (var directory in Directory.EnumerateDirectories(path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(directory);
            if (string.Equals(name, "_groups", StringComparison.OrdinalIgnoreCase))
            {
                entries.AddRange(PreviewJobGroupArtifacts(directory, cancellationToken));
                continue;
            }

            if (File.Exists(Path.Combine(directory, "job.json")))
                entries.Add(DirectoryEntry(directory));
        }

        return entries;
    }

    private static IReadOnlyList<SetupDataResetPreviewItem> PreviewJobGroupArtifacts(
        string path,
        CancellationToken cancellationToken)
    {
        var entries = new List<SetupDataResetPreviewItem>();
        foreach (var directory in Directory.EnumerateDirectories(path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(Path.Combine(directory, "group.json")))
                entries.Add(DirectoryEntry(directory));
        }

        return entries;
    }

    private static IReadOnlyList<SetupDataResetPreviewItem> PreviewEndpointJobArtifacts(
        string path,
        CancellationToken cancellationToken) =>
        PreviewFiles(Path.Combine(path, "incoming"), "*.ready.json", cancellationToken)
            .Concat(PreviewFiles(Path.Combine(path, "incoming"), "*.ready.json.tmp", cancellationToken))
            .Concat(PreviewEndpointResultDirectories(Path.Combine(path, "completed"), "result.json", cancellationToken))
            .Concat(PreviewEndpointResultDirectories(Path.Combine(path, "failed"), "failure.json", cancellationToken))
            .ToArray();

    private static IReadOnlyList<SetupDataResetPreviewItem> PreviewEndpointResultDirectories(
        string path,
        string markerFileName,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(path))
            return [];

        var entries = new List<SetupDataResetPreviewItem>();
        foreach (var directory in Directory.EnumerateDirectories(path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.EnumerateFiles(directory, markerFileName, SearchOption.AllDirectories).Any())
                entries.Add(DirectoryEntry(directory));
        }

        return entries;
    }

    private static IReadOnlyList<SetupDataResetPreviewItem> PreviewProfileArtifacts(
        string path,
        CancellationToken cancellationToken) =>
        PreviewFiles(path, "*.profile.json", cancellationToken);

    private static IReadOnlyList<SetupDataResetPreviewItem> PreviewWizardScratchArtifacts(
        string path,
        CancellationToken cancellationToken)
    {
        var entries = new List<SetupDataResetPreviewItem>();
        entries.AddRange(PreviewFiles(path, "*.manifest.jsonl", cancellationToken));
        entries.AddRange(PreviewFiles(path, "*.plan.json", cancellationToken));

        var tasksRoot = Path.Combine(path, "Tasks");
        if (Directory.Exists(tasksRoot))
        {
            foreach (var directory in Directory.EnumerateDirectories(tasksRoot))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(Path.Combine(directory, "task.json")))
                    entries.Add(DirectoryEntry(directory));
            }
        }

        return entries;
    }

    private static IReadOnlyList<SetupDataResetPreviewItem> PreviewDeepVerificationArtifacts(
        string path,
        CancellationToken cancellationToken)
    {
        var entries = new List<SetupDataResetPreviewItem>();
        foreach (var directory in Directory.EnumerateDirectories(path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(Path.Combine(directory, "deep-verification.json")) ||
                File.Exists(Path.Combine(directory, "deep-verification.md")))
            {
                entries.Add(DirectoryEntry(directory));
            }
        }

        entries.AddRange(PreviewFiles(path, "deep-verification.json", cancellationToken));
        entries.AddRange(PreviewFiles(path, "deep-verification.md", cancellationToken));
        return entries;
    }

    private static IReadOnlyList<SetupDataResetPreviewItem> PreviewFiles(
        string path,
        string searchPattern,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(path))
            return [];

        return Directory.EnumerateFiles(path, searchPattern)
            .Select(file =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new SetupDataResetPreviewItem(file, SetupDataResetPreviewItemKind.File);
            })
            .ToArray();
    }

    private static IReadOnlyList<SetupDataResetPreviewItem> PreviewDirectoryIfExists(string path) =>
        Directory.Exists(path) ? [DirectoryEntry(path)] : [];

    private static SetupDataResetPreviewItem DirectoryEntry(string path) =>
        new(path, SetupDataResetPreviewItemKind.Directory);

    private static int DeleteFileIfExists(string path)
    {
        if (!File.Exists(path))
            return 0;

        File.SetAttributes(path, FileAttributes.Normal);
        File.Delete(path);
        return 1;
    }

    private static int DeleteDirectoryIfExists(string path)
    {
        if (!Directory.Exists(path))
            return 0;

        ResetAttributes(path);
        Directory.Delete(path, recursive: true);
        return 1;
    }

    private static void ResetAttributes(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        foreach (var child in Directory.EnumerateDirectories(directory, "*", SearchOption.AllDirectories))
            File.SetAttributes(child, FileAttributes.Normal);
        File.SetAttributes(directory, FileAttributes.Normal);
    }
}
