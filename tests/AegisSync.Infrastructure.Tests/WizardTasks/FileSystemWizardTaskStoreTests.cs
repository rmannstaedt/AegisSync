using System.Text.Json;

namespace AegisSync.Infrastructure.Tests;

// Verifies file system wizard task store behavior against its callers' expectations.
public sealed class FileSystemWizardTaskStoreTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task ReviewInventoryDistinguishesAbsenceFromAnUnreadableBinding()
    {
        var roots = EndpointJobRootMap.FromDictionary(new Dictionary<string, string> { ["firebird"] = _dir.Root });
        var store = new FileReviewInventoryStore(new WizardWorkspaceOptions(_dir.Root, _dir.Root, roots));
        var plan = Path.Combine(_dir.Root, "draft.plan.json");
        var revision = new string('A', 64);
        Assert.Null(await store.ReadAsync(plan, revision, default));
        await File.WriteAllTextAsync(Path.Combine(_dir.Root, $"draft.plan.{revision}.review-inventory.json"), "null");
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAsync(plan, revision, default));
    }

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
    public void Read_WhenPersistedTaskIdDoesNotMatchDirectory_RejectsInvalidRecord()
    {
        var safeDirectory = Path.Combine(TasksRoot, "safe-task");
        Directory.CreateDirectory(safeDirectory);
        File.WriteAllText(Path.Combine(safeDirectory, "task.json"), Serialize(Task(@"..\outside")));
        var store = Store();

        Assert.Throws<InvalidDataException>(() => store.Read("safe-task"));
    }

    [Fact]
    public void Inspect_RefusesPersistedTaskIdThatDoesNotMatchDirectory()
    {
        var safeDirectory = Path.Combine(TasksRoot, "safe-task");
        Directory.CreateDirectory(safeDirectory);
        File.WriteAllText(Path.Combine(safeDirectory, "task.json"), Serialize(Task(@"..\outside")));
        var store = Store();

        Assert.Throws<InvalidDataException>(() => store.Inspect(default));
        Assert.True(File.Exists(Path.Combine(safeDirectory, "task.json")));
    }

    [Fact]
    public void SaveReadListDelete_SafeTaskId_RoundTripsWithinTaskRoot()
    {
        var store = Store();
        var original = Task("safe-task");

        store.Save(original);
        var read = store.Read(original.TaskId);
        var listed = Assert.Single(store.Inspect(default));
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

    [Fact]
    public void PreparationCancellation_RecoversOutstandingEndpointAfterTaskRecordsAreCleared()
    {
        const string taskId = "prepare-task";
        var store = Store();
        store.Save(Task(taskId, "Cancelling"));
        var clock = new SystemClock();
        var controls = new PreparationControlLedger(store, clock);
        var source = new PreparationControlTarget("firebird", "prepare-source");
        var destination = new PreparationControlTarget("aegis", "prepare-destination");
        foreach (var target in new[] { source, destination })
        {
            controls.Register(
                taskId, EndpointIdentity.Parse(target.EndpointId), EndpointOperationId.Parse(target.OperationId), default);
        }
        controls.RequestCancellation(taskId);
        controls.Acknowledge(taskId, source);
        Assert.Equal(0, store.DeleteAll());
        Assert.Equal("Cancelling", store.Read(taskId)!.Status);
        // Simulate external loss of the task. Operator cleanup must never cause it.
        Directory.Move(Path.Combine(TasksRoot, taskId), Path.Combine(_dir.Root, "withheld"));
        Assert.Null(store.Read(taskId));

        var restarted = new PreparationControlLedger(Store(), clock);
        var pending = Assert.Single(restarted.Pending());
        Assert.Equal(taskId, pending.TaskId);
        Assert.NotNull(pending.CancellationRequestedAt);
        Assert.Equal(destination, Assert.Single(pending.Targets, target => !target.Acknowledged));
        Assert.False(restarted.IsSettled(taskId));
        Assert.Throws<OperationCanceledException>(() => restarted.Register(
            taskId, EndpointIdentity.Parse("aegis"), EndpointOperationId.Parse("late-preparation"), default));

        restarted.Acknowledge(taskId, destination);
        Assert.True(new PreparationControlLedger(Store(), clock).IsSettled(taskId));
        restarted.Complete(taskId);
        Assert.Empty(new PreparationControlLedger(Store(), clock).Pending());
    }

    [Fact]
    public void Inspection_StopsOnLockedMissingOrMalformedRecordsAndHonorsCancellation()
    {
        var store = Store();
        store.Save(Task("visible"));
        store.Save(Task("locked", "Running"));
        var file = Path.Combine(TasksRoot, "locked", "task.json");
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<FileBusyException>(() => store.Inspect(default));
            Assert.Throws<FileBusyException>(() => store.ListForMaintenance(default));
            Assert.Throws<FileBusyException>(() => store.Read("locked"));
            Assert.Throws<OperationCanceledException>(() => store.Inspect(new CancellationToken(true)));
        }
        Assert.Equal(2, store.Inspect(default).Count);
        File.WriteAllText(file, "{}");
        Assert.Throws<InvalidDataException>(() => store.Inspect(default));
        File.Delete(file);
        Assert.Throws<InvalidDataException>(() => store.Inspect(default));
        Assert.Throws<InvalidDataException>(() => store.Read("locked"));
        Assert.NotNull(store.Read("visible"));
    }

    [Fact]
    public void DeleteAll_CannotReclaimADirectoryWithUnrecognizedContents()
    {
        var store = Store();
        store.Save(Task("known"));
        var file = Path.Combine(TasksRoot, "known", "operator.txt");
        File.WriteAllText(file, "keep me");
        Assert.Equal(0, store.DeleteAll());
        Assert.Equal("keep me", File.ReadAllText(file));
        Assert.NotNull(store.Read("known"));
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
