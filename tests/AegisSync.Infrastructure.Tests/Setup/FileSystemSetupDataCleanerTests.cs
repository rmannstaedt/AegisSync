namespace AegisSync.Infrastructure.Tests;

public sealed class FileSystemSetupDataCleanerTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task CleanAsync_OwnedRootContents_ClearsContentsButKeepsRoot()
    {
        var root = Path.Combine(_dir.Root, "owned-root");
        Directory.CreateDirectory(Path.Combine(root, "child"));
        await File.WriteAllTextAsync(Path.Combine(root, "file.txt"), "delete me");
        await File.WriteAllTextAsync(Path.Combine(root, "child", "nested.txt"), "delete me");
        var cleaner = new FileSystemSetupDataCleaner();

        var result = await cleaner.CleanAsync(new SetupDataResetCleanupTarget(
            "Jobs",
            root,
            SetupDataResetTargetKind.JobsRoot,
            SetupDataResetCleanupMode.OwnedRootContents));

        Assert.Equal(SetupDataResetPathStatus.Cleared, result.Status);
        Assert.True(result.WasPresent);
        Assert.Equal(2, result.DeletedEntries);
        Assert.True(Directory.Exists(root));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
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

        var result = await cleaner.CleanAsync(new SetupDataResetCleanupTarget(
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
        Assert.Equal(3, result.DeletedEntries);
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

        var result = await cleaner.CleanAsync(new SetupDataResetCleanupTarget(
            "Jobs",
            root,
            SetupDataResetTargetKind.JobsRoot,
            SetupDataResetCleanupMode.OwnedArtifactsOnly));

        Assert.Equal(SetupDataResetPathStatus.Cleared, result.Status);
        Assert.False(Directory.Exists(job));
        Assert.True(File.Exists(Path.Combine(unrelated, "notes.txt")));
        Assert.Equal(1, result.DeletedEntries);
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

        var result = await cleaner.CleanAsync(new SetupDataResetCleanupTarget(
            "Profiles",
            root,
            SetupDataResetTargetKind.Profiles,
            SetupDataResetCleanupMode.OwnedArtifactsOnly));

        Assert.Equal(SetupDataResetPathStatus.Missing, result.Status);
        Assert.False(result.WasPresent);
        Assert.Equal(0, result.DeletedEntries);
        Assert.False(Directory.Exists(root));
    }
}
