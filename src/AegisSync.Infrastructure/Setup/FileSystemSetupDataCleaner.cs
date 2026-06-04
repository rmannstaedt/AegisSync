namespace AegisSync.Infrastructure;

public sealed class FileSystemSetupDataCleaner : ISetupDataCleaner
{
    public Task<bool> HasValidOwnershipMarkerAsync(
        string path,
        SetupDataResetTargetKind kind,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(FileSystemSetupDataOwnershipMarkerStore.HasValidMarker(path, kind));
    }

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
        var rootDeletionRequested = preview.Entries.Any(e => IsRootEntry(target, e));
        var deleted = 0;
        foreach (var entry in preview.Entries
            .Where(e => !IsRootEntry(target, e))
            .OrderByDescending(e => e.Path.Length))
        {
            cancellationToken.ThrowIfCancellationRequested();
            deleted += entry.Kind switch
            {
                SetupDataResetPreviewItemKind.File => DeleteFileIfExists(entry.Path),
                SetupDataResetPreviewItemKind.Directory => DeleteDirectoryIfExists(entry.Path),
                _ => 0
            };
        }

        if (rootDeletionRequested)
            deleted += DeleteOwnedRootIfEmpty(target.Path);
        else if (target.Mode == SetupDataResetCleanupMode.OwnedRootContents)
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
                deleted > 0 ? preview.Reason : "No owned AegisSync artifacts were found.")
        });
    }

    private static SetupDataResetCleanupPreview BuildPreview(
        SetupDataResetCleanupTarget target,
        CancellationToken cancellationToken)
    {
        return target.Mode switch
        {
            SetupDataResetCleanupMode.OwnedRootContents => PreviewOwnedRoot(target, cancellationToken),
            SetupDataResetCleanupMode.OwnedArtifactsOnly => PreviewOwnedArtifacts(target, cancellationToken),
            _ => new SetupDataResetCleanupPreview(
                WasPresent: false,
                Entries: [],
                SetupDataResetPreviewPathStatus.Rejected,
                "Unknown setup-data cleanup mode.")
        };
    }

    private static SetupDataResetCleanupPreview PreviewOwnedRoot(
        SetupDataResetCleanupTarget target,
        CancellationToken cancellationToken)
    {
        var path = target.Path;
        if (!Directory.Exists(path))
        {
            return new SetupDataResetCleanupPreview(
                WasPresent: false,
                Entries: [],
                SetupDataResetPreviewPathStatus.Missing,
                "Folder did not exist.");
        }

        if (FileSystemSetupDataOwnershipMarkerStore.HasValidMarker(path, target.Kind))
            return PreviewMarkedOwnedRoot(target, cancellationToken);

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

        var kindEntries = target.Kind switch
        {
            SetupDataResetTargetKind.SubmitQueue => PreviewSubmitArtifacts(target.Path, cancellationToken),
            SetupDataResetTargetKind.JobsRoot => PreviewJobArtifacts(target.Path, cancellationToken),
            SetupDataResetTargetKind.EndpointJobsRoot => PreviewEndpointJobArtifacts(target.Path, cancellationToken),
            SetupDataResetTargetKind.Profiles => PreviewProfileArtifacts(target.Path, cancellationToken),
            SetupDataResetTargetKind.WizardScratch => PreviewWizardScratchArtifacts(target.Path, cancellationToken),
            SetupDataResetTargetKind.DeepVerificationReports => PreviewDeepVerificationArtifacts(target.Path, cancellationToken),
            _ => Array.Empty<SetupDataResetPreviewItem>()
        };
        var markedChildRoots = PreviewMarkedChildRootArtifacts(target, cancellationToken);
        var entries = kindEntries
            .Concat(markedChildRoots.Entries)
            .GroupBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new SetupDataResetCleanupPreview(
            WasPresent: true,
            Entries: entries,
            entries.Length > 0 ? SetupDataResetPreviewPathStatus.WouldDelete : SetupDataResetPreviewPathStatus.Empty,
            entries.Length > 0
                ? markedChildRoots.Reason
                : "No owned AegisSync artifacts were found.");
    }

    private static SetupDataResetCleanupPreview PreviewMarkedOwnedRoot(
        SetupDataResetCleanupTarget target,
        CancellationToken cancellationToken)
    {
        var ownedEntries = (target.Kind switch
        {
            SetupDataResetTargetKind.SubmitQueue => PreviewSubmitArtifacts(target.Path, cancellationToken),
            SetupDataResetTargetKind.JobsRoot => PreviewJobArtifacts(target.Path, cancellationToken),
            SetupDataResetTargetKind.EndpointJobsRoot => PreviewEndpointJobArtifacts(target.Path, cancellationToken),
            SetupDataResetTargetKind.Profiles => PreviewProfileArtifacts(target.Path, cancellationToken),
            SetupDataResetTargetKind.WizardScratch => PreviewWizardScratchArtifacts(target.Path, cancellationToken),
            SetupDataResetTargetKind.DeepVerificationReports => PreviewDeepVerificationArtifacts(target.Path, cancellationToken),
            _ => Array.Empty<SetupDataResetPreviewItem>()
        })
            .GroupBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        AddOwnedStructuralDirectories(target, ownedEntries, cancellationToken);

        var markerPath = Path.Combine(target.Path, SetupDataOwnershipMarker.FileName);
        var unownedEntries = Directory.EnumerateFileSystemEntries(target.Path)
            .Where(path => !PathsEqual(path, markerPath))
            .Where(path => !IsCoveredByOwnedEntry(path, ownedEntries))
            .ToArray();

        if (unownedEntries.Length == 0)
        {
            if (File.Exists(markerPath))
                ownedEntries.Add(new SetupDataResetPreviewItem(markerPath, SetupDataResetPreviewItemKind.File));
            ownedEntries.Add(DirectoryEntry(target.Path));
        }

        var entries = ownedEntries
            .GroupBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        cancellationToken.ThrowIfCancellationRequested();
        return new SetupDataResetCleanupPreview(
            WasPresent: true,
            Entries: entries,
            entries.Length > 0 ? SetupDataResetPreviewPathStatus.WouldDelete : SetupDataResetPreviewPathStatus.Empty,
            unownedEntries.Length > 0
                ? "Owned root contains unrecognized entries; the root folder will be kept."
                : entries.Length > 0
                    ? null
                    : "Folder exists but has no owned AegisSync artifacts.");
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
        PreviewFiles(Path.Combine(path, EndpointJobLayout.IncomingDir), "*.endpoint-work.json", cancellationToken)
            .Concat(PreviewFiles(Path.Combine(path, EndpointJobLayout.IncomingDir), "*.endpoint-work.json.tmp", cancellationToken))
            .Concat(PreviewFiles(Path.Combine(path, EndpointJobLayout.WorkingDir), "*.endpoint-work.json", cancellationToken))
            .Concat(PreviewFiles(Path.Combine(path, EndpointJobLayout.WorkingDir), "*.endpoint-progress.json", cancellationToken))
            .Concat(PreviewEndpointWorkResultDirectories(
                Path.Combine(path, EndpointJobLayout.CompletedDir),
                "result.json",
                cancellationToken))
            .Concat(PreviewEndpointWorkResultDirectories(
                Path.Combine(path, EndpointJobLayout.FailedDir),
                "failure.json",
                cancellationToken))
            .ToArray();

    private static IReadOnlyList<SetupDataResetPreviewItem> PreviewEndpointWorkResultDirectories(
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

    private static MarkedChildRootPreview PreviewMarkedChildRootArtifacts(
        SetupDataResetCleanupTarget target,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(target.Path))
            return new MarkedChildRootPreview([], null);

        var entries = new List<SetupDataResetPreviewItem>();
        string? reason = null;
        foreach (var directory in Directory.EnumerateDirectories(target.Path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!FileSystemSetupDataOwnershipMarkerStore.HasValidMarker(directory, target.Kind))
                continue;

            var preview = PreviewMarkedOwnedRoot(
                target with { Path = directory, Mode = SetupDataResetCleanupMode.OwnedRootContents },
                cancellationToken);
            entries.AddRange(preview.Entries);
            reason ??= preview.Reason;
        }

        return new MarkedChildRootPreview(entries, reason);
    }

    private sealed record MarkedChildRootPreview(
        IReadOnlyList<SetupDataResetPreviewItem> Entries,
        string? Reason);

    private static void AddOwnedStructuralDirectories(
        SetupDataResetCleanupTarget target,
        List<SetupDataResetPreviewItem> ownedEntries,
        CancellationToken cancellationToken)
    {
        foreach (var directory in Directory.EnumerateDirectories(target.Path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsOwnedStructuralDirectory(target.Kind, directory))
                continue;

            if (DirectoryContainsOnlyOwnedEntries(directory, ownedEntries, cancellationToken))
                ownedEntries.Add(DirectoryEntry(directory));
        }
    }

    private static bool IsOwnedStructuralDirectory(SetupDataResetTargetKind kind, string directory)
    {
        var name = Path.GetFileName(directory);
        return kind switch
        {
            SetupDataResetTargetKind.JobsRoot =>
                string.Equals(name, "_groups", StringComparison.OrdinalIgnoreCase),
            SetupDataResetTargetKind.EndpointJobsRoot =>
                string.Equals(name, "incoming", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "working", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "completed", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "failed", StringComparison.OrdinalIgnoreCase),
            SetupDataResetTargetKind.WizardScratch =>
                string.Equals(name, "Tasks", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private static bool DirectoryContainsOnlyOwnedEntries(
        string directory,
        IReadOnlyList<SetupDataResetPreviewItem> ownedEntries,
        CancellationToken cancellationToken)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsCoveredByOwnedEntry(entry, ownedEntries))
                return false;
        }

        return true;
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

    private static bool IsRootEntry(SetupDataResetCleanupTarget target, SetupDataResetPreviewItem entry) =>
        entry.Kind == SetupDataResetPreviewItemKind.Directory && PathsEqual(target.Path, entry.Path);

    private static bool IsCoveredByOwnedEntry(
        string path,
        IReadOnlyList<SetupDataResetPreviewItem> ownedEntries) =>
        ownedEntries.Any(entry =>
            PathsEqual(entry.Path, path) ||
            (entry.Kind == SetupDataResetPreviewItemKind.Directory && IsPathUnder(path, entry.Path)));

    private static bool IsPathUnder(string path, string parent)
    {
        var normalizedPath = EnsureTrailingSeparator(Path.GetFullPath(path));
        var normalizedParent = EnsureTrailingSeparator(Path.GetFullPath(parent));
        return normalizedPath.StartsWith(normalizedParent, StringComparison.OrdinalIgnoreCase);
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(
            TrimSeparators(Path.GetFullPath(left)),
            TrimSeparators(Path.GetFullPath(right)),
            StringComparison.OrdinalIgnoreCase);

    private static string TrimSeparators(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static string EnsureTrailingSeparator(string path) =>
        TrimSeparators(path) + Path.DirectorySeparatorChar;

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

    private static int DeleteOwnedRootIfEmpty(string path)
    {
        if (!Directory.Exists(path))
            return 0;

        if (Directory.EnumerateFileSystemEntries(path).Any())
            return 0;

        File.SetAttributes(path, FileAttributes.Normal);
        Directory.Delete(path, recursive: false);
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
