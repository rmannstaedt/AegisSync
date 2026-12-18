namespace AegisSync.Infrastructure.Tests;

// Checks previewed cleanup scope and preservation of foreign or replaced entries.
public sealed class FileSystemSetupDataCleanerTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task CleanAsync_OwnedRootContents_RequiresOwnershipMarker()
    {
        var root = Path.Combine(_dir.Root, "owned-root");
        Directory.CreateDirectory(Path.Combine(root, "child"));
        await File.WriteAllTextAsync(Path.Combine(root, "file.txt"), "delete me");
        await File.WriteAllTextAsync(Path.Combine(root, "child", "nested.txt"), "delete me");
        var cleaner = new FileSystemSetupDataCleaner();

        var result = await CleanConfirmedAsync(cleaner, new SetupDataResetCleanupTarget(
            "Jobs",
            root,
            SetupDataResetTargetKind.JobsRoot,
            SetupDataResetCleanupMode.OwnedRootContents));

        Assert.Equal(SetupDataResetPathStatus.Rejected, result.Status);
        Assert.True(result.WasPresent);
        Assert.Equal(0, result.DeletedEntries);
        Assert.True(File.Exists(Path.Combine(root, "file.txt")));
        Assert.True(File.Exists(Path.Combine(root, "child", "nested.txt")));
    }

    [Fact]
    public async Task CleanAsync_MarkedOwnedRoot_DeletesRootAfterOwnedArtifactsAreRemoved()
    {
        var root = Path.Combine(_dir.Root, "marked-submit-root");
        FileSystemSetupDataOwnershipMarkerStore.WriteMarker(
            root,
            SetupDataResetTargetKind.SubmitQueue,
            "Test submit queue.",
            DateTimeOffset.UtcNow);
        await File.WriteAllTextAsync(Path.Combine(root, "queued.submit.json"), "{}");
        var cleaner = new FileSystemSetupDataCleaner();

        var preview = await cleaner.PreviewAsync(new SetupDataResetCleanupTarget(
            "Submit queue",
            root,
            SetupDataResetTargetKind.SubmitQueue,
            SetupDataResetCleanupMode.OwnedRootContents));

        Assert.Contains(preview.Entries, e => e.Path == root && e.Kind == SetupDataResetPreviewItemKind.Directory);

        var result = await CleanConfirmedAsync(cleaner, new SetupDataResetCleanupTarget(
            "Submit queue",
            root,
            SetupDataResetTargetKind.SubmitQueue,
            SetupDataResetCleanupMode.OwnedRootContents));

        Assert.Equal(SetupDataResetPathStatus.Cleared, result.Status);
        Assert.Equal(3, result.DeletedEntries);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public async Task CleanAsync_MarkedOwnedRoot_KeepsRootWhenUnrecognizedEntriesRemain()
    {
        var root = Path.Combine(_dir.Root, "marked-jobs-root");
        FileSystemSetupDataOwnershipMarkerStore.WriteMarker(
            root,
            SetupDataResetTargetKind.JobsRoot,
            "Test jobs root.",
            DateTimeOffset.UtcNow);
        var job = Path.Combine(root, "run-1");
        Directory.CreateDirectory(job);
        await File.WriteAllTextAsync(Path.Combine(job, "job.json"), "{}");
        var keep = Path.Combine(root, "keep.txt");
        await File.WriteAllTextAsync(keep, "keep");
        var cleaner = new FileSystemSetupDataCleaner();

        var result = await CleanConfirmedAsync(cleaner, new SetupDataResetCleanupTarget(
            "Jobs",
            root,
            SetupDataResetTargetKind.JobsRoot,
            SetupDataResetCleanupMode.OwnedRootContents));

        Assert.Equal(SetupDataResetPathStatus.Cleared, result.Status);
        Assert.True(Directory.Exists(root));
        Assert.False(Directory.Exists(job));
        Assert.True(File.Exists(Path.Combine(root, SetupDataOwnershipMarker.FileName)));
        Assert.True(File.Exists(keep));
        Assert.Equal("Owned root contains unrecognized entries; the root folder will be kept.", result.Reason);

        File.Delete(keep);
        var secondResult = await CleanConfirmedAsync(cleaner, new SetupDataResetCleanupTarget(
            "Jobs",
            root,
            SetupDataResetTargetKind.JobsRoot,
            SetupDataResetCleanupMode.OwnedRootContents));

        Assert.Equal(SetupDataResetPathStatus.Cleared, secondResult.Status);
        Assert.Equal(2, secondResult.DeletedEntries);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public async Task CleanAsync_OwnedArtifactsOnly_PreservesContainerAndUnrelatedFiles()
    {
        var root = Path.Combine(_dir.Root, "container");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "queued.submit.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(root, "claimed.processing.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(root, "keep.txt"), "keep");
        var failed = Path.Combine(root, "failed-submissions", "failed-1");
        Directory.CreateDirectory(failed);
        await File.WriteAllTextAsync(Path.Combine(failed, "failure.json"), "{}");
        var cleaner = new FileSystemSetupDataCleaner();

        var result = await CleanConfirmedAsync(cleaner, new SetupDataResetCleanupTarget(
            "Submit queue",
            root,
            SetupDataResetTargetKind.SubmitQueue,
            SetupDataResetCleanupMode.OwnedArtifactsOnly));

        Assert.Equal(SetupDataResetPathStatus.Cleared, result.Status);
        Assert.True(Directory.Exists(root));
        Assert.False(File.Exists(Path.Combine(root, "queued.submit.json")));
        Assert.False(File.Exists(Path.Combine(root, "claimed.processing.json")));
        Assert.False(Directory.Exists(Path.Combine(root, "failed-submissions")));
        Assert.True(File.Exists(Path.Combine(root, "keep.txt")));
        Assert.Equal(5, result.DeletedEntries);
    }

    [Fact]
    public async Task CleanAsync_OwnedArtifactsOnly_DeletesJobDirectoriesWithJobJsonOnly()
    {
        var root = Path.Combine(_dir.Root, "jobs-container");
        var job = Path.Combine(root, "run-1");
        var unrelated = Path.Combine(root, "user-folder");
        Directory.CreateDirectory(job);
        Directory.CreateDirectory(unrelated);
        await File.WriteAllTextAsync(Path.Combine(job, "job.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(unrelated, "notes.txt"), "keep");
        var cleaner = new FileSystemSetupDataCleaner();

        var result = await CleanConfirmedAsync(cleaner, new SetupDataResetCleanupTarget(
            "Jobs",
            root,
            SetupDataResetTargetKind.JobsRoot,
            SetupDataResetCleanupMode.OwnedArtifactsOnly));

        Assert.Equal(SetupDataResetPathStatus.Cleared, result.Status);
        Assert.False(Directory.Exists(job));
        Assert.True(File.Exists(Path.Combine(unrelated, "notes.txt")));
        Assert.Equal(2, result.DeletedEntries);
    }

    private static async Task RegisterImportAsync(string root)
    {
        var path = Path.Combine(root, "scan.imported.manifest.jsonl");
        await File.WriteAllTextAsync(path, "{}");
        var artifacts = new FileReviewArtifacts(new(root, root, EndpointJobRootMap.FromDictionary(
            new Dictionary<string, string> { ["aegis"] = root, ["firebird"] = root })));
        artifacts.Register(path, "wiz-owned");
    }

    [Fact]
    public async Task ScratchPreviewRejectsReplacedImportAndPreservesUnownedFiles()
    {
        await RegisterImportAsync(_dir.Root);
        var path = Path.Combine(_dir.Root, "scan.imported.manifest.jsonl");
        var lookalike = Path.Combine(_dir.Root, "unknown.plan.json");
        await File.WriteAllTextAsync(lookalike, "keep");
        var target = new SetupDataResetCleanupTarget("Scratch", _dir.Root,
            SetupDataResetTargetKind.WizardScratch, SetupDataResetCleanupMode.OwnedArtifactsOnly);
        var cleaner = new FileSystemSetupDataCleaner();
        var preview = await cleaner.PreviewAsync(target);
        Assert.Contains(preview.Entries, x => x.Path == path);
        Assert.DoesNotContain(preview.Entries, x => x.Path == lookalike);
        File.Move(path, path + ".saved");
        await File.WriteAllTextAsync(path, "{}");
        var result = await cleaner.CleanAsync(target, preview);
        Assert.Equal(SetupDataResetPathStatus.Rejected, result.Status);
        Assert.Equal("{}", await File.ReadAllTextAsync(path));
        Assert.Equal("keep", await File.ReadAllTextAsync(lookalike));
        Assert.DoesNotContain((await cleaner.PreviewAsync(target)).Entries, x => x.Path == path);
    }

    [Fact]
    public async Task CleanAsync_OwnedArtifactsOnly_DeletesMarkedChildRootButKeepsContainer()
    {
        var root = Path.Combine(_dir.Root, "container-with-child-root");
        var child = Path.Combine(root, "owned-child");
        FileSystemSetupDataOwnershipMarkerStore.WriteMarker(
            child,
            SetupDataResetTargetKind.WizardScratch,
            "Test scratch root.",
            DateTimeOffset.UtcNow);
        await RegisterImportAsync(child);
        await File.WriteAllTextAsync(Path.Combine(root, "keep.txt"), "keep");
        var cleaner = new FileSystemSetupDataCleaner();

        var result = await CleanConfirmedAsync(cleaner, new SetupDataResetCleanupTarget(
            "Scratch",
            root,
            SetupDataResetTargetKind.WizardScratch,
            SetupDataResetCleanupMode.OwnedArtifactsOnly));

        Assert.Equal(SetupDataResetPathStatus.Cleared, result.Status);
        Assert.True(Directory.Exists(root));
        Assert.False(Directory.Exists(child));
        Assert.True(File.Exists(Path.Combine(root, "keep.txt")));
        Assert.Equal(4, result.DeletedEntries);
    }

    [Fact]
    public async Task CleanAsync_OwnedArtifactsOnly_KeepsMarkedChildRootWhenUnrecognizedEntriesRemain()
    {
        var root = Path.Combine(_dir.Root, "container-with-kept-child-root");
        var child = Path.Combine(root, "owned-child");
        FileSystemSetupDataOwnershipMarkerStore.WriteMarker(
            child,
            SetupDataResetTargetKind.WizardScratch,
            "Test scratch root.",
            DateTimeOffset.UtcNow);
        await RegisterImportAsync(child);
        await File.WriteAllTextAsync(Path.Combine(child, "keep.txt"), "keep");
        var cleaner = new FileSystemSetupDataCleaner();

        var result = await CleanConfirmedAsync(cleaner, new SetupDataResetCleanupTarget(
            "Scratch",
            root,
            SetupDataResetTargetKind.WizardScratch,
            SetupDataResetCleanupMode.OwnedArtifactsOnly));

        Assert.Equal(SetupDataResetPathStatus.Cleared, result.Status);
        Assert.True(Directory.Exists(root));
        Assert.True(Directory.Exists(child));
        Assert.False(File.Exists(Path.Combine(child, "scan.imported.manifest.jsonl")));
        Assert.True(File.Exists(Path.Combine(child, SetupDataOwnershipMarker.FileName)));
        Assert.True(File.Exists(Path.Combine(child, "keep.txt")));
        Assert.Equal("Owned root contains unrecognized entries; the root folder will be kept.", result.Reason);
    }

    [Fact]
    public async Task CleanAsync_InvalidMarkerDoesNotDeleteOwnedRoot()
    {
        var root = Path.Combine(_dir.Root, "invalid-marker-root");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, SetupDataOwnershipMarker.FileName), "{}");
        var cleaner = new FileSystemSetupDataCleaner();

        var result = await CleanConfirmedAsync(cleaner, new SetupDataResetCleanupTarget(
            "Scratch",
            root,
            SetupDataResetTargetKind.WizardScratch,
            SetupDataResetCleanupMode.OwnedRootContents));

        Assert.Equal(SetupDataResetPathStatus.Rejected, result.Status);
        Assert.True(File.Exists(Path.Combine(root, SetupDataOwnershipMarker.FileName)));
        Assert.False(await cleaner.HasValidOwnershipMarkerAsync(root, SetupDataResetTargetKind.WizardScratch));
    }

    [Fact]
    public async Task PreviewAsync_OwnedArtifactsOnly_ListsExactEntriesWithoutDeleting()
    {
        var root = Path.Combine(_dir.Root, "preview-container");
        Directory.CreateDirectory(root);
        var queued = Path.Combine(root, "queued.submit.json");
        var processing = Path.Combine(root, "claimed.processing.json");
        var keep = Path.Combine(root, "keep.txt");
        var failed = Path.Combine(root, "failed-submissions");
        await File.WriteAllTextAsync(queued, "{}");
        await File.WriteAllTextAsync(processing, "{}");
        await File.WriteAllTextAsync(keep, "keep");
        Directory.CreateDirectory(failed);
        var cleaner = new FileSystemSetupDataCleaner();

        var preview = await cleaner.PreviewAsync(new SetupDataResetCleanupTarget(
            "Submit queue",
            root,
            SetupDataResetTargetKind.SubmitQueue,
            SetupDataResetCleanupMode.OwnedArtifactsOnly));

        Assert.Equal(SetupDataResetPreviewPathStatus.WouldDelete, preview.Status);
        Assert.Equal(
            [processing, failed, queued],
            preview.Entries.Select(e => e.Path).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray());
        Assert.True(File.Exists(queued));
        Assert.True(File.Exists(processing));
        Assert.True(File.Exists(keep));
        Assert.True(Directory.Exists(failed));
    }

    [Fact]
    public async Task CleanAsync_MissingContainer_IsNonErrorAndDoesNotCreateRoot()
    {
        var root = Path.Combine(_dir.Root, "missing");
        var cleaner = new FileSystemSetupDataCleaner();

        var result = await CleanConfirmedAsync(cleaner, new SetupDataResetCleanupTarget(
            "Profiles",
            root,
            SetupDataResetTargetKind.Profiles,
            SetupDataResetCleanupMode.OwnedArtifactsOnly));

        Assert.Equal(SetupDataResetPathStatus.Missing, result.Status);
        Assert.False(result.WasPresent);
        Assert.Equal(0, result.DeletedEntries);
        Assert.False(Directory.Exists(root));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplacedObjectWithIdenticalMetadataSurvivesCleanup(bool directory)
    {
        var path = Path.Combine(_dir.Root, directory ? "failed-submissions" : "test.submit.json");
        var saved = Path.Combine(_dir.Root, "saved");
        var cleaner = new FileSystemSetupDataCleaner();
        var target = new SetupDataResetCleanupTarget("Queue", _dir.Root,
            SetupDataResetTargetKind.SubmitQueue, SetupDataResetCleanupMode.OwnedArtifactsOnly);
        if (directory)
            Directory.CreateDirectory(path);
        else
            await File.WriteAllTextAsync(path, "old");
        var preview = await cleaner.PreviewAsync(target);
        var created = File.GetCreationTimeUtc(path);
        var modified = File.GetLastWriteTimeUtc(path);
        if (directory)
        {
            Directory.Move(path, saved);
            Directory.CreateDirectory(path);
            Directory.SetCreationTimeUtc(path, created);
        }
        else
        {
            File.Move(path, saved);
            await File.WriteAllTextAsync(path, "new");
            File.SetCreationTimeUtc(path, created);
            File.SetLastWriteTimeUtc(path, modified);
        }

        Assert.NotEqual(Assert.Single(preview.Snapshot!).Identity,
            Assert.Single((await cleaner.PreviewAsync(target)).Snapshot!).Identity);
        var result = await cleaner.CleanAsync(target, preview);
        Assert.Equal(SetupDataResetPathStatus.Rejected, result.Status);
        Assert.Equal(0, result.DeletedEntries);
        Assert.True(Path.Exists(path));
    }

    [Fact]
    public async Task CleanAsync_AFileAddedAfterConfirmationSurvivesDirectoryCleanup()
    {
        var job = Path.Combine(_dir.Root, "run-1");
        Directory.CreateDirectory(job);
        await File.WriteAllTextAsync(Path.Combine(job, "job.json"), "{}");
        var cleaner = new FileSystemSetupDataCleaner();
        var target = new SetupDataResetCleanupTarget(
            "Jobs", _dir.Root, SetupDataResetTargetKind.JobsRoot, SetupDataResetCleanupMode.OwnedArtifactsOnly);
        var preview = await cleaner.PreviewAsync(target);
        var newFile = Path.Combine(job, "new.txt");
        await File.WriteAllTextAsync(newFile, "keep");

        var result = await cleaner.CleanAsync(target, preview);

        Assert.Equal(SetupDataResetPathStatus.Rejected, result.Status);
        Assert.Equal(1, result.DeletedEntries);
        Assert.Equal("keep", await File.ReadAllTextAsync(newFile));
    }

    private static async Task<SetupDataResetCleanupResult> CleanConfirmedAsync(
        FileSystemSetupDataCleaner cleaner, SetupDataResetCleanupTarget target) =>
        await cleaner.CleanAsync(target, await cleaner.PreviewAsync(target));
}
