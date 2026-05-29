using System.Text.Json;

namespace AegisSync.Infrastructure.Tests;

public sealed class FileSystemWizardTaskStoreTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Save_UnsafeTaskId_ThrowsAndDoesNotWriteOutsideTaskRoot()
    {
        var store = Store();

        Assert.Throws<InvalidDataException>(() => store.Save(Task(@"..\outside")));

        Assert.False(Directory.Exists(Path.Combine(_dir.Root, "outside")));
    }

    [Fact]
    public void Read_UnsafeTaskId_ReturnsNullAndDoesNotReadOutsideTaskRoot()
    {
        var outside = Path.Combine(_dir.Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "task.json"), Serialize(Task(@"..\outside")));
        var store = Store();

        var task = store.Read(@"..\outside");

        Assert.Null(task);
        Assert.True(File.Exists(Path.Combine(outside, "task.json")));
    }

    [Fact]
    public void Delete_UnsafeTaskId_ReturnsFalseAndDoesNotDeleteOutsideTaskRoot()
    {
        var outside = Path.Combine(_dir.Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "do not delete");
        var store = Store();

        var deleted = store.Delete(@"..\outside");

        Assert.False(deleted);
        Assert.True(File.Exists(Path.Combine(outside, "keep.txt")));
    }

    [Fact]
    public void Read_WhenPersistedTaskIdDoesNotMatchDirectory_ReturnsNull()
    {
        var safeDirectory = Path.Combine(TasksRoot, "safe-task");
        Directory.CreateDirectory(safeDirectory);
        File.WriteAllText(Path.Combine(safeDirectory, "task.json"), Serialize(Task(@"..\outside")));
        var store = Store();

        var task = store.Read("safe-task");

        Assert.Null(task);
    }

    [Fact]
    public void List_SkipsPersistedTaskIdThatDoesNotMatchDirectory()
    {
        var safeDirectory = Path.Combine(TasksRoot, "safe-task");
        Directory.CreateDirectory(safeDirectory);
        File.WriteAllText(Path.Combine(safeDirectory, "task.json"), Serialize(Task(@"..\outside")));
        var store = Store();

        var tasks = store.List();

        Assert.Empty(tasks);
    }

    [Fact]
    public void SaveReadListDelete_SafeTaskId_RoundTripsWithinTaskRoot()
    {
        var store = Store();
        var original = Task("safe-task");

        store.Save(original);
        var read = store.Read(original.TaskId);
        var listed = Assert.Single(store.List());
        var deleted = store.Delete(original.TaskId);

        Assert.NotNull(read);
        Assert.Equal(original.TaskId, read!.TaskId);
        Assert.Equal(original.TaskId, listed.TaskId);
        Assert.True(deleted);
        Assert.False(Directory.Exists(Path.Combine(TasksRoot, original.TaskId)));
    }

    [Fact]
    public void Save_RepeatedUpdates_ReplacesTaskAndLeavesNoTemporaryFiles()
    {
        var store = Store();

        store.Save(Task("safe-task", "Queued"));
        store.Save(Task("safe-task", "Running"));

        var read = store.Read("safe-task");
        var taskDirectory = Path.Combine(TasksRoot, "safe-task");

        Assert.NotNull(read);
        Assert.Equal("Running", read!.Status);
        Assert.Empty(Directory.EnumerateFiles(taskDirectory, "*.tmp"));
    }

    private string TasksRoot => Path.Combine(_dir.Root, "Tasks");

    private FileSystemWizardTaskStore Store() => new(TasksRoot);

    private static WizardTaskDto Task(string taskId, string status = "Succeeded") => new(
        TaskId: taskId,
        Kind: "Scan",
        Status: status,
        CreatedAt: new DateTimeOffset(2026, 5, 26, 12, 0, 0, TimeSpan.Zero),
        StartedAt: null,
        CompletedAt: status is "Succeeded" or "Failed" or "Cancelled"
            ? new DateTimeOffset(2026, 5, 26, 12, 1, 0, TimeSpan.Zero)
            : null,
        Progress: new WizardTaskProgressDto("Done.", 0, 0, 0, null),
        ScanResult: null,
        PlanResult: null,
        PreflightResult: null,
        ErrorMessage: null);

    private static string Serialize(WizardTaskDto task) =>
        JsonSerializer.Serialize(task, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        });
}
