namespace AegisSync.Infrastructure;

public sealed class FileSystemWizardTaskStore : IWizardTaskStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private readonly string _tasksRoot;
    private readonly object _gate = new();

    public FileSystemWizardTaskStore(string tasksRoot) => _tasksRoot = tasksRoot;

    public WizardTaskDto? Read(string taskId)
    {
        lock (_gate)
        {
            var path = TaskPath(taskId);
            if (!File.Exists(path))
                return null;

            return JsonSerializer.Deserialize<WizardTaskDto>(File.ReadAllText(path), JsonOptions);
        }
    }

    public IReadOnlyList<WizardTaskDto> List()
    {
        lock (_gate)
        {
            if (!Directory.Exists(_tasksRoot))
                return [];

            var tasks = new List<WizardTaskDto>();
            foreach (var file in Directory.EnumerateFiles(_tasksRoot, "task.json", SearchOption.AllDirectories))
            {
                try
                {
                    var task = JsonSerializer.Deserialize<WizardTaskDto>(File.ReadAllText(file), JsonOptions);
                    if (task is not null)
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
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(task, JsonOptions));
            File.Move(temp, path, overwrite: true);
        }
    }

    public bool Delete(string taskId)
    {
        lock (_gate)
        {
            var directory = TaskDirectory(taskId);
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

    private string TaskDirectory(string taskId) => Path.Combine(_tasksRoot, taskId);

    private string TaskPath(string taskId) => Path.Combine(TaskDirectory(taskId), "task.json");
}
