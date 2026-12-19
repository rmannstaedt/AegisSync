namespace AegisSync.Infrastructure;

// Collects owned artifact identities for preview and rechecks them before deletion.
public sealed class FileSystemSetupDataCleaner(ISubmitPlanReferenceReader? references = null) : ISetupDataCleaner
{
    public Task<bool> HasValidOwnershipMarkerAsync(
        string path,
        SetupDataResetTargetKind kind,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequirePhysicalPath(Path.Combine(path, SetupDataOwnershipMarker.FileName));
        return Task.FromResult(FileSystemSetupDataOwnershipMarkerStore.HasValidMarker(path, kind));
    }

    public Task<SetupDataResetCleanupPreview> PreviewAsync(
        SetupDataResetCleanupTarget target,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            RequirePhysicalPath(target.Path);
            RequireUnreferencedScratch(target);
            var preview = BuildPreview(target, cancellationToken);
            var snapshot = new Dictionary<string, SetupDataResetEntrySnapshot>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in preview.Entries)
                Capture(entry, includeChildren: !IsRootEntry(target, entry), snapshot, cancellationToken);

            return Task.FromResult(preview with { Snapshot = snapshot.Values.ToArray() });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Task.FromResult(new SetupDataResetCleanupPreview(
                Directory.Exists(target.Path), [], SetupDataResetPreviewPathStatus.Rejected, ex.Message));
        }
    }

    public Task<SetupDataResetCleanupResult> CleanAsync(
        SetupDataResetCleanupTarget target,
        SetupDataResetCleanupPreview approved,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (approved.Status == SetupDataResetPreviewPathStatus.Rejected || approved.Snapshot is null)
        {
            return Task.FromResult(new SetupDataResetCleanupResult(
                approved.WasPresent, 0, SetupDataResetPathStatus.Rejected, approved.Reason));
        }

        var deleted = 0;
        try
        {
            if (target.Kind == SetupDataResetTargetKind.WizardScratch)
            {
                RequireUnreferencedScratch(target);
                foreach (var saved in approved.Snapshot)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (SystemFileSystem.InspectSetupEntry(saved.Entry) != saved.Identity)
                        throw new IOException($"Review artifact changed after preview: {saved.Entry.Path}");
                }
            }
            foreach (var snapshot in approved.Snapshot.OrderByDescending(s => s.Entry.Path.Length))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = snapshot.Entry;
                if (!IsPathUnder(entry.Path, target.Path))
                    throw new IOException($"Cleanup target changed after preview: {entry.Path}");
                RequirePhysicalPath(entry.Path);
                SystemFileSystem.InspectSetupEntry(entry, snapshot.Identity);
                deleted++;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
        {
            return Task.FromResult(new SetupDataResetCleanupResult(
                approved.WasPresent, deleted, SetupDataResetPathStatus.Rejected, ex.Message));
        }

        var status = approved.Status == SetupDataResetPreviewPathStatus.Missing
            ? SetupDataResetPathStatus.Missing
            : deleted > 0 ? SetupDataResetPathStatus.Cleared : SetupDataResetPathStatus.Skipped;
        return Task.FromResult(new SetupDataResetCleanupResult(approved.WasPresent, deleted, status, approved.Reason));
    }

    private void RequireUnreferencedScratch(SetupDataResetCleanupTarget target)
    {
        if (target.Kind != SetupDataResetTargetKind.WizardScratch || references is null) return;
        if (references.ListReferencedPlanPaths().Any(plan => IsPathUnder(plan, target.Path)))
            throw new IOException("A submission still references this Review workspace. Preserve its plans and inventories.");
    }

    private static void Capture(
        SetupDataResetPreviewItem entry,
        bool includeChildren,
        Dictionary<string, SetupDataResetEntrySnapshot> snapshot,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!snapshot.TryAdd(entry.Path, new(entry, ReadIdentity(entry))) ||
            !includeChildren || entry.Kind != SetupDataResetPreviewItemKind.Directory)
            return;

        foreach (var path in Directory.EnumerateFileSystemEntries(entry.Path))
        {
            var kind = File.GetAttributes(path).HasFlag(FileAttributes.Directory)
                ? SetupDataResetPreviewItemKind.Directory
                : SetupDataResetPreviewItemKind.File;
            Capture(new SetupDataResetPreviewItem(path, kind), includeChildren: true, snapshot, cancellationToken);
        }
    }

    private static string ReadIdentity(SetupDataResetPreviewItem entry)
    {
        RequirePhysicalPath(entry.Path);
        return SystemFileSystem.InspectSetupEntry(entry);
    }

    private static void RequirePhysicalPath(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if (string.Equals(Path.GetFileName(current), FileSetupWorkGate.StateDirectoryName, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Clear setup cannot remove its maintenance state: {current}");

            try
            {
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException($"Clear setup cannot follow a reparse point: {current}");
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // A missing child can still have an ancestor that is a reparse point.
            }
        }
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

        RequirePhysicalPath(Path.Combine(path, SetupDataOwnershipMarker.FileName));
        return FileSystemSetupDataOwnershipMarkerStore.HasValidMarker(path, target.Kind)
            ? PreviewMarkedOwnedRoot(target, cancellationToken)
            : new SetupDataResetCleanupPreview(
                WasPresent: true, [], SetupDataResetPreviewPathStatus.Rejected, "The ownership marker is unavailable.");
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
            .Concat(PreviewFiles(path, "*.staged-submit.json", cancellationToken))
            .Concat(PreviewFiles(path, "*.processing.json", cancellationToken))
            .Concat(PreviewFiles(path, "*.approved-plan.json", cancellationToken))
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
            if (string.Equals(name, FileTwoWayBaselineStore.DirectoryName, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(Path.Combine(directory, FileTwoWayBaselineStore.MarkerName)))
            {
                entries.Add(DirectoryEntry(directory));
                continue;
            }
            if (string.Equals(name, "_groups", StringComparison.OrdinalIgnoreCase))
            {
                RequirePhysicalPath(directory);
                entries.AddRange(PreviewJobGroupArtifacts(directory, cancellationToken));
                continue;
            }

            if (string.Equals(name, FileSystemJobStore.UnpublishedJobsDirectory, StringComparison.OrdinalIgnoreCase))
            {
                entries.Add(DirectoryEntry(directory));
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
        var failures = Path.Combine(path, FileSystemJobGroupStore.FailureFolder);
        if (Directory.Exists(failures))
        {
            RequirePhysicalPath(failures);
            entries.AddRange(PreviewFiles(failures, "*.submission-failure.json", cancellationToken));
            if (DirectoryContainsOnlyOwnedEntries(failures, entries, cancellationToken))
                entries.Add(DirectoryEntry(failures));
        }
        foreach (var directory in Directory.EnumerateDirectories(path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(Path.Combine(directory, "group.json")) ||
                File.Exists(Path.Combine(directory, "group.preparing.json")))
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
        RequirePhysicalPath(path);
        if (!Directory.Exists(path))
            return [];

        var entries = new List<SetupDataResetPreviewItem>();
        foreach (var directory in Directory.EnumerateDirectories(path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (HasWorkResult(directory, markerFileName, cancellationToken))
                entries.Add(DirectoryEntry(directory));
        }

        return entries;
    }

    private static bool HasWorkResult(string path, string markerFileName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequirePhysicalPath(path);
        return File.Exists(Path.Combine(path, markerFileName)) ||
            Directory.EnumerateDirectories(path).Any(p => HasWorkResult(p, markerFileName, cancellationToken));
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
        entries.AddRange(FileReviewArtifacts.Preview(path, cancellationToken));

        var tasksRoot = Path.Combine(path, "Tasks");
        RequirePhysicalPath(tasksRoot);
        if (Directory.Exists(tasksRoot))
        {
            foreach (var task in new FileSystemWizardTaskStore(tasksRoot).Inspect(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directory = Path.Combine(tasksRoot, task.TaskId);
                if (Directory.EnumerateFileSystemEntries(directory).All(entry => entry == Path.Combine(directory, "task.json")))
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
            if (string.Equals(Path.GetFileName(directory), FileSetupWorkGate.StateDirectoryName, StringComparison.OrdinalIgnoreCase))
                continue;

            if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                continue;
            RequirePhysicalPath(Path.Combine(directory, SetupDataOwnershipMarker.FileName));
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

    // Keeps marked child root preview information together while file system setup data cleaner processes it.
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
        RequirePhysicalPath(directory);
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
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
        RequirePhysicalPath(path);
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

}
