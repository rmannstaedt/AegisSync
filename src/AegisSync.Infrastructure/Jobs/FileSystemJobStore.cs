namespace AegisSync.Infrastructure;

public sealed class FileSystemJobStore : IJobStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private readonly string _root;
    private readonly IClock _clock;
    private readonly JsonSyncPlanWriter _planWriter = new();
    private readonly JsonSyncPlanReader _planReader = new();

    public FileSystemJobStore(string root, IClock clock)
    {
        _root = root;
        _clock = clock;
    }

    public static string DefaultRoot =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "AegisSync", "Jobs");

    public async Task<JobHandle> CreateJobAsync(
        SyncPlan plan,
        string? profileId = null,
        CancellationToken cancellationToken = default)
    {
        var runId = string.IsNullOrWhiteSpace(plan.RunIdCandidate)
            ? Guid.NewGuid().ToString("N")
            : plan.RunIdCandidate;
        EndpointJobLayout.EnsureSafeSegment(runId);

        var jobFolder = Path.Combine(_root, runId);
        Directory.CreateDirectory(jobFolder);
        Directory.CreateDirectory(Path.Combine(jobFolder, "logs"));
        Directory.CreateDirectory(Path.Combine(jobFolder, "reports"));

        var metadata = new JobMetadata
        {
            RunId = runId,
            CreatedAt = _clock.UtcNow,
            ProfileId = profileId
        };

        await WriteJobJsonAsync(jobFolder, metadata, cancellationToken);
        await _planWriter.WriteAsync(plan, Path.Combine(jobFolder, "plan.json"), cancellationToken);

        var eventLogPath = Path.Combine(jobFolder, "action-events.jsonl");
        if (!File.Exists(eventLogPath))
            await File.WriteAllTextAsync(eventLogPath, "", cancellationToken);

        return new JobHandle
        {
            RunId = runId,
            JobFolder = jobFolder,
            Metadata = metadata,
            Plan = plan,
            EventLog = new JsonlActionEventLog(eventLogPath)
        };
    }

    public async Task<JobHandle> LoadJobAsync(string runId, CancellationToken cancellationToken = default)
    {
        EndpointJobLayout.EnsureSafeSegment(runId);
        var jobFolder = Path.Combine(_root, runId);
        if (!Directory.Exists(jobFolder))
            throw new DirectoryNotFoundException($"Job folder not found: {jobFolder}");

        var metadata = await ReadJobJsonAsync(jobFolder, cancellationToken);
        var plan = await _planReader.ReadAsync(Path.Combine(jobFolder, "plan.json"), cancellationToken);
        var eventLogPath = Path.Combine(jobFolder, "action-events.jsonl");

        return new JobHandle
        {
            RunId = runId,
            JobFolder = jobFolder,
            Metadata = metadata,
            Plan = plan,
            EventLog = new JsonlActionEventLog(eventLogPath)
        };
    }

    public Task<IReadOnlyList<JobSummary>> ListJobsAsync(CancellationToken cancellationToken = default)
    {
        var summaries = new List<JobSummary>();
        if (!Directory.Exists(_root))
            return Task.FromResult<IReadOnlyList<JobSummary>>(summaries);

        foreach (var jobFolder in Directory.EnumerateDirectories(_root))
        {
            var jobJsonPath = Path.Combine(jobFolder, "job.json");
            if (!File.Exists(jobJsonPath)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(jobJsonPath));
                var runId = doc.RootElement.GetProperty("runId").GetString()!;
                var createdAt = doc.RootElement.GetProperty("createdAt").GetDateTimeOffset();
                summaries.Add(new JobSummary(runId, createdAt, jobFolder));
            }
            catch
            {
                // Skip unreadable job folders.
            }
        }
        return Task.FromResult<IReadOnlyList<JobSummary>>(summaries);
    }

    public async Task WriteCurrentStateAsync(
        JobHandle job,
        IReadOnlyList<ActionCurrentState> states,
        CancellationToken cancellationToken = default)
    {
        var dto = new
        {
            schemaVersion = "1",
            runId = job.RunId,
            generatedAt = _clock.UtcNow,
            actions = states.Select(s => new
            {
                actionId = s.ActionId,
                state = s.State.ToString(),
                lastTransitionAt = s.LastTransitionAt,
                lastMessage = s.LastMessage
            }).ToArray()
        };

        var path = Path.Combine(job.JobFolder, "current-state.json");
        await using var stream = new FileStream(
            path, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 4096, useAsync: true);
        await JsonSerializer.SerializeAsync(stream, dto, Options, cancellationToken);
    }

    public async Task WriteReportAsync(
        JobHandle job,
        string reportFileName,
        string content,
        CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(job.JobFolder, "reports", reportFileName);
        await File.WriteAllTextAsync(path, content, Encoding.UTF8, cancellationToken);
    }

    private static async Task WriteJobJsonAsync(string jobFolder, JobMetadata metadata, CancellationToken ct)
    {
        var dto = new
        {
            schemaVersion = metadata.SchemaVersion,
            runId = metadata.RunId,
            createdAt = metadata.CreatedAt,
            profileId = metadata.ProfileId
        };
        var path = Path.Combine(jobFolder, "job.json");
        await using var stream = new FileStream(
            path, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 4096, useAsync: true);
        await JsonSerializer.SerializeAsync(stream, dto, Options, ct);
    }

    private static async Task<JobMetadata> ReadJobJsonAsync(string jobFolder, CancellationToken ct)
    {
        var path = Path.Combine(jobFolder, "job.json");
        await using var stream = File.OpenRead(path);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = doc.RootElement;
        return new JobMetadata
        {
            SchemaVersion = root.TryGetProperty("schemaVersion", out var sv) && sv.ValueKind == JsonValueKind.String
                ? sv.GetString()! : "1",
            RunId = root.GetProperty("runId").GetString()!,
            CreatedAt = root.GetProperty("createdAt").GetDateTimeOffset(),
            ProfileId = root.TryGetProperty("profileId", out var pid) && pid.ValueKind == JsonValueKind.String
                ? pid.GetString() : null
        };
    }
}
