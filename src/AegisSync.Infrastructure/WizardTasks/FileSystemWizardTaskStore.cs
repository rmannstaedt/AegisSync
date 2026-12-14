namespace AegisSync.Infrastructure;

// Stores wizard task snapshots and cancellation records in the configured workspace.
public sealed class FileSystemWizardTaskStore : IWizardTaskStore, IPreparationControlStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private readonly string _tasksRoot;
    private readonly string _scratchRoot;
    private readonly object _gate = new();

    public FileSystemWizardTaskStore(string tasksRoot)
    {
        _tasksRoot = Path.GetFullPath(tasksRoot);
        _scratchRoot = Path.GetDirectoryName(_tasksRoot) ?? _tasksRoot;
    }

    public WizardTaskDto? Read(string taskId)
    {
        lock (_gate)
        {
            if (!TryTaskPath(taskId, out var path))
                return null;

            if (!File.Exists(path))
                return null;

            var task = JsonSerializer.Deserialize<WizardTaskDto>(File.ReadAllText(path), JsonOptions);
            return task is not null && IsPersistedTaskSafe(task, taskId) ? task : null;
        }
    }

    private static readonly JsonSerializerOptions MaintenanceJson = new(JsonOptions)
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    public IReadOnlyList<WizardTaskState> ListForMaintenance(CancellationToken ct)
    {
        lock (_gate)
        {
            if (!MaintenanceRecords.Exists(_tasksRoot, directory: true))
                return [];

            var states = new List<WizardTaskState>();
            foreach (var directory in Directory.EnumerateDirectories(_tasksRoot))
            {
                ct.ThrowIfCancellationRequested();
                var file = Path.Combine(directory, "task.json");
                if (!MaintenanceRecords.Exists(directory, directory: true) || !MaintenanceRecords.Exists(file))
                    throw new InvalidDataException("Task directory has no task record.");
                try
                {
                    using var stream = File.OpenRead(file);
                    var state = JsonSerializer.Deserialize<WizardTaskState>(stream, MaintenanceJson);
                    if (state is null || !EndpointJobLayout.IsSafeSegment(state.TaskId) ||
                        !string.Equals(state.TaskId, Path.GetFileName(directory), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Task identity does not match its directory.");
                    states.Add(state);
                }
                catch (JsonException ex)
                {
                    throw new InvalidDataException("Unreadable task record during maintenance inspection.", ex);
                }
            }
            return states;
        }
    }

    public IReadOnlyList<WizardTaskDto> List()
    {
        lock (_gate)
        {
            if (!Directory.Exists(_tasksRoot))
                return [];

            var tasks = new List<WizardTaskDto>();
            foreach (var directory in Directory.EnumerateDirectories(_tasksRoot))
            {
                var taskId = Path.GetFileName(directory);
                if (!EndpointJobLayout.IsSafeSegment(taskId))
                    continue;

                var file = Path.Combine(directory, "task.json");
                if (!File.Exists(file))
                    continue;

                try
                {
                    var task = JsonSerializer.Deserialize<WizardTaskDto>(File.ReadAllText(file), JsonOptions);
                    if (task is not null && IsPersistedTaskSafe(task, taskId))
                        tasks.Add(task);
                }
                catch
                {
                    // Ignore malformed task records; per-task reads expose them as unavailable.
                }
            }

            return tasks
                .OrderByDescending(t => t.CreatedAt)
                .ToArray();
        }
    }

    public void Save(WizardTaskDto task)
    {
        lock (_gate)
        {
            var path = TaskPath(task.TaskId);
            FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
                _scratchRoot,
                SetupDataResetTargetKind.WizardScratch,
                "Wizard scratch workspace.",
                task.CreatedAt);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            WriteTaskFile(path, JsonSerializer.Serialize(task, JsonOptions));
        }
    }

    public IReadOnlyList<PreparationControlTask> ReadPreparationControls()
    {
        lock (_gate)
        {
            var path = Path.Combine(_tasksRoot, "preparation-controls.json");
            try
            {
                var tasks = JsonSerializer.Deserialize<PreparationControlTask[]>(File.ReadAllText(path), JsonOptions)
                    ?? throw new InvalidDataException("The preparation control ledger is empty.");
                if (tasks.Any(task => !EndpointJobLayout.IsSafeSegment(task.TaskId) || task.Targets is null ||
                    task.Targets.Any(target => !EndpointJobLayout.IsSafeSegment(target.EndpointId) ||
                                               !EndpointJobLayout.IsSafeSegment(target.OperationId))))
                    throw new InvalidDataException("The preparation control ledger has an invalid operation identity.");
                return tasks;
            }
            catch (FileNotFoundException) { return []; }
            catch (DirectoryNotFoundException) { return []; }
        }
    }

    public void SavePreparationControls(IReadOnlyCollection<PreparationControlTask> tasks)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(_tasksRoot);
            WriteTaskFile(
                Path.Combine(_tasksRoot, "preparation-controls.json"), JsonSerializer.Serialize(tasks, JsonOptions), durable: true);
        }
    }

    public bool Delete(string taskId)
    {
        lock (_gate)
        {
            if (!TryTaskDirectory(taskId, out var directory))
                return false;

            if (!Directory.Exists(directory))
                return false;

            try
            {
                Directory.Delete(directory, recursive: true);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public int DeleteAll()
    {
        lock (_gate)
        {
            if (!Directory.Exists(_tasksRoot))
                return 0;

            var deleted = 0;
            foreach (var directory in Directory.EnumerateDirectories(_tasksRoot))
            {
                try
                {
                    Directory.Delete(directory, recursive: true);
                    deleted++;
                }
                catch
                {
                    // Best effort cleanup; remaining records can be retried on the next pass.
                }
            }

            return deleted;
        }
    }

    private static bool IsPersistedTaskSafe(WizardTaskDto task, string expectedTaskId) =>
        EndpointJobLayout.IsSafeSegment(task.TaskId) &&
        string.Equals(task.TaskId, expectedTaskId, StringComparison.OrdinalIgnoreCase);

    private bool TryTaskPath(string taskId, out string path)
    {
        if (TryTaskDirectory(taskId, out var directory))
        {
            path = Path.Combine(directory, "task.json");
            return true;
        }

        path = "";
        return false;
    }

    private bool TryTaskDirectory(string taskId, out string directory)
    {
        if (!EndpointJobLayout.IsSafeSegment(taskId))
        {
            directory = "";
            return false;
        }

        directory = ResolveTaskDirectory(taskId);
        return true;
    }

    private string TaskDirectory(string taskId) => ResolveTaskDirectory(EndpointJobLayout.EnsureSafeSegment(taskId));

    private string TaskPath(string taskId) => Path.Combine(TaskDirectory(taskId), "task.json");

    private string ResolveTaskDirectory(string taskId)
    {
        var directory = Path.GetFullPath(Path.Combine(_tasksRoot, taskId));
        if (!IsUnderTasksRoot(directory))
            throw new InvalidDataException($"Wizard task id '{taskId}' resolves outside the task root.");
        return directory;
    }

    private static void WriteTaskFile(string path, string json, bool durable = false)
    {
        const int MaxAttempts = 5;

        for (var attempt = 1; ; attempt++)
        {
            var temp = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                if (durable)
                {
                    using var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    using var writer = new StreamWriter(stream);
                    writer.Write(json);
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }
                else
                {
                    File.WriteAllText(temp, json);
                }
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (IsTransientWriteFailure(ex) && attempt < MaxAttempts)
            {
                TryDelete(temp);
                Thread.Sleep(TimeSpan.FromMilliseconds(25 * attempt));
            }
            catch
            {
                TryDelete(temp);
                throw;
            }
        }
    }

    private static bool IsTransientWriteFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException;

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best effort cleanup; the next successful save uses a unique temporary file.
        }
    }

    private bool IsUnderTasksRoot(string directory)
    {
        var root = EnsureTrailingSeparator(_tasksRoot);
        var candidate = EnsureTrailingSeparator(directory);
        return candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;
}
