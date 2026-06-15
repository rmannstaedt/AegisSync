namespace AegisSync.Infrastructure;

public sealed class FileSystemJobGroupStore : IJobGroupStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _jobsRoot;
    private readonly string _root;
    private readonly IClock _clock;

    public FileSystemJobGroupStore(string jobsRoot, IClock clock)
    {
        _jobsRoot = jobsRoot;
        _root = Path.Combine(jobsRoot, "_groups");
        _clock = clock;
    }

    public async Task<JobGroupRecord> CreateAsync(
        IReadOnlyList<JobGroupChildRecord> children,
        CancellationToken cancellationToken = default)
    {
        var groupId = $"group-{_clock.UtcNow:yyyyMMddTHHmmssfff}-{Guid.NewGuid():N}"[..47];
        EndpointJobLayout.EnsureSafeSegment(groupId);

        var groupFolder = Path.Combine(_root, groupId);
        FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
            _jobsRoot,
            SetupDataResetTargetKind.JobsRoot,
            "Orchestrator durable job root.",
            _clock.UtcNow);
        Directory.CreateDirectory(groupFolder);

        var record = new JobGroupRecord(
            GroupId: groupId,
            CreatedAt: _clock.UtcNow,
            LastUpdatedAt: _clock.UtcNow,
            GroupFolder: groupFolder,
            Children: children.ToArray());

        await WriteAsync(record, cancellationToken);
        return record;
    }

    public async Task<JobGroupRecord> LoadAsync(
        string groupId,
        CancellationToken cancellationToken = default)
    {
        EndpointJobLayout.EnsureSafeSegment(groupId);
        var groupFolder = Path.Combine(_root, groupId);
        var path = Path.Combine(groupFolder, "group.json");
        if (!File.Exists(path))
            throw new DirectoryNotFoundException($"Job group not found: {groupFolder}");

        await using var stream = OpenReadCooperatively(path);
        var dto = await JsonSerializer.DeserializeAsync<JobGroupFileDto>(stream, Options, cancellationToken)
            ?? throw new InvalidDataException($"Could not read job group: {path}");

        return ToRecord(groupFolder, dto);
    }

    public async Task<IReadOnlyList<JobGroupRecord>> ListAsync(CancellationToken cancellationToken = default)
    {
        var groups = new List<JobGroupRecord>();
        if (!Directory.Exists(_root))
            return groups;

        foreach (var folder in Directory.EnumerateDirectories(_root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(folder, "group.json");
            if (!File.Exists(path))
                continue;

            try
            {
                await using var stream = OpenReadCooperatively(path);
                var dto = await JsonSerializer.DeserializeAsync<JobGroupFileDto>(stream, Options, cancellationToken);
                if (dto is not null)
                    groups.Add(ToRecord(folder, dto));
            }
            catch
            {
                // Keep the Jobs page resilient if one group artifact is being inspected or repaired.
            }
        }

        return groups;
    }

    private async Task WriteAsync(JobGroupRecord record, CancellationToken ct)
    {
        var dto = new JobGroupFileDto
        {
            SchemaVersion = "1",
            GroupId = record.GroupId,
            CreatedAt = record.CreatedAt,
            LastUpdatedAt = record.LastUpdatedAt,
            Children = record.Children.Select(c => new JobGroupChildFileDto
            {
                RunId = c.RunId,
                PlanPath = c.PlanPath,
                FolderPairId = c.FolderPairId,
                DisplayName = c.DisplayName,
                JobDefinitionName = c.JobDefinitionName
            }).ToArray()
        };

        var path = Path.Combine(record.GroupFolder, "group.json");
        await WriteJsonAtomicallyAsync(path, dto, ct);
    }

    private static FileStream OpenReadCooperatively(string path) =>
        new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            useAsync: true);

    private static async Task WriteJsonAtomicallyAsync(string path, object dto, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException($"Path has no directory: {path}");
        Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, dto, Options, ct);
                await stream.FlushAsync(ct);
            }

            if (File.Exists(path))
                File.Replace(tempPath, path, destinationBackupFileName: null);
            else
                File.Move(tempPath, path);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    private static JobGroupRecord ToRecord(string groupFolder, JobGroupFileDto dto) =>
        new(
            GroupId: dto.GroupId,
            CreatedAt: dto.CreatedAt,
            LastUpdatedAt: dto.LastUpdatedAt,
            GroupFolder: groupFolder,
            Children: dto.Children.Select(c => new JobGroupChildRecord(
                RunId: c.RunId,
                PlanPath: c.PlanPath,
                FolderPairId: c.FolderPairId,
                DisplayName: c.DisplayName,
                JobDefinitionName: c.JobDefinitionName)).ToArray());

    private sealed class JobGroupFileDto
    {
        public string SchemaVersion { get; init; } = "1";
        public string GroupId { get; init; } = "";
        public DateTimeOffset CreatedAt { get; init; }
        public DateTimeOffset? LastUpdatedAt { get; init; }
        public JobGroupChildFileDto[] Children { get; init; } = [];
    }

    private sealed class JobGroupChildFileDto
    {
        public string RunId { get; init; } = "";
        public string PlanPath { get; init; } = "";
        public string? FolderPairId { get; init; }
        public string? DisplayName { get; init; }
        public string? JobDefinitionName { get; init; }
    }
}
