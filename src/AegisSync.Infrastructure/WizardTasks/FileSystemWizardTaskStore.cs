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

            if (!MaintenanceRecords.Exists(_tasksRoot, directory: true) ||
                !MaintenanceRecords.Exists(Path.GetDirectoryName(path)!, directory: true))
                return null;
            if (!MaintenanceRecords.Exists(path))
                throw new InvalidDataException($"Preparation '{taskId}' has no task record.");
            var task = ReadTask(path);
            ValidateTask(task, taskId);
            return task;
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
        ct.ThrowIfCancellationRequested();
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
                catch (IOException ex) when (FileContention.IsLock(ex)) { throw new FileBusyException(file, ex); }
                catch (JsonException ex)
                {
                    throw new InvalidDataException("Unreadable task record during maintenance inspection.", ex);
                }
            }
            return states;
        }
    }

    public IReadOnlyList<WizardTaskDto> Inspect(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!MaintenanceRecords.Exists(_tasksRoot, directory: true))
                return [];
            var tasks = new List<WizardTaskDto>();
            foreach (var directory in Directory.EnumerateDirectories(_tasksRoot))
            {
                ct.ThrowIfCancellationRequested();
                var taskId = Path.GetFileName(directory);
                var path = Path.Combine(directory, "task.json");
                if (!MaintenanceRecords.Exists(directory, directory: true) || !MaintenanceRecords.Exists(path))
                    throw new InvalidDataException($"Preparation '{taskId}' has no task record.");
                var task = ReadTask(path);
                ValidateTask(task, taskId);
                tasks.Add(task);
            }

            return tasks.OrderByDescending(t => t.CreatedAt).ToArray();
        }
    }

    private static void ValidateTask(WizardTaskDto task, string taskId)
    {
        if (!IsPersistedTaskSafe(task, taskId) || task.TaskId != taskId ||
            task.Status is not ("Queued" or "Running" or "Cancelling" or "Succeeded" or "Failed" or "Cancelled") ||
            task.Kind is not ("Plan" or "Preflight" or "DeepVerification" or "RunPreparation" or "ReviewDirectionChange" or "Scan") ||
            task.Progress is null ||
            task is { Kind: "RunPreparation", Status: "Succeeded", RunPreparationResult: null } ||
            task.Review is { } lease && (lease.Desktop.ProcessId <= 0 || lease.Desktop.StartedUtcTicks <= 0 ||
                lease.Desktop.Instance == Guid.Empty || lease.Closed is not (null or ReviewLease.Accepted or ReviewLease.Exited or ReviewLease.Discarded)))
            throw new InvalidDataException($"Preparation '{taskId}' has an invalid identity, kind or status.");
    }

    private static WizardTaskDto ReadTask(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<WizardTaskDto>(stream, MaintenanceJson)
                ?? throw new InvalidDataException($"Empty preparation record '{path}'.");
        }
        catch (IOException ex) when (FileContention.IsLock(ex)) { throw new FileBusyException(path, ex); }
        catch (JsonException ex) { throw new InvalidDataException($"Unreadable preparation record '{path}'.", ex); }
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
            WriteTaskFile(path, JsonSerializer.Serialize(task, JsonOptions), durable: task.Review is not null && task.Status is "Queued" or "Succeeded");
        }
    }

    public IReadOnlyList<PreparationControlTask> ReadPreparationControls()
    {
        lock (_gate)
        {
            var path = Path.Combine(_tasksRoot, "preparation-controls.json");
            try
            {
                var tasks = JsonSerializer.Deserialize<PreparationControlTask[]>(File.ReadAllText(path), MaintenanceJson)
                    ?? throw new InvalidDataException("The preparation control ledger is empty.");
                if (tasks.Any(task => task is null) ||
                    tasks.Select(task => task.TaskId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != tasks.Length ||
                    tasks.Any(task => !EndpointJobLayout.IsSafeSegment(task.TaskId) || task.Targets is null ||
                    task.Targets.Any(target => target is null || !EndpointJobLayout.IsSafeSegment(target.EndpointId) ||
                                               !EndpointJobLayout.IsSafeSegment(target.OperationId))))
                    throw new InvalidDataException("The preparation control ledger has an invalid operation identity.");
                return tasks;
            }
            catch (IOException ex) when (FileContention.IsLock(ex)) { throw new FileBusyException(path, ex); }
            catch (JsonException ex) { throw new InvalidDataException("Malformed preparation controls.", ex); }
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

            if (!MaintenanceRecords.Exists(directory, directory: true))
                return false;

            var file = Path.Combine(directory, "task.json");
            if (!MaintenanceRecords.Exists(file) ||
                Directory.EnumerateFileSystemEntries(directory).Any(entry => entry != file))
                return false;

            var record = new SetupDataResetPreviewItem(file, SetupDataResetPreviewItemKind.File);
            var folder = new SetupDataResetPreviewItem(directory, SetupDataResetPreviewItemKind.Directory);
            var folderIdentity = SystemFileSystem.InspectSetupEntry(folder);
            var recordIdentity = SystemFileSystem.InspectSetupEntry(record);
            var task = ReadTask(file);
            if (!IsPersistedTaskSafe(task, taskId) || task.Status is not ("Succeeded" or "Failed" or "Cancelled"))
                return false;
            SystemFileSystem.InspectSetupEntry(record, recordIdentity);
            SystemFileSystem.InspectSetupEntry(folder, folderIdentity);
            return true;
        }
    }

    public int DeleteAll()
    {
        lock (_gate)
            return Inspect(default).Count(task => Delete(task.TaskId));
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
