namespace AegisSync.Infrastructure;

// Publishes the group receipt that connects queued children to an approved request.
public sealed class FileSystemJobGroupStore : IJobGroupStore
{
    internal const string DirectoryName = "_groups";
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
        _root = Path.Combine(jobsRoot, DirectoryName);
        _clock = clock;
    }

    public async Task<JobGroupAdmission?> FindAdmissionAsync(string groupId, CancellationToken cancellationToken = default)
    {
        var folder = GroupFolder(groupId);
        if (!MaintenanceRecords.Exists(_root, directory: true) || !MaintenanceRecords.Exists(folder, directory: true))
            return null;
        foreach (var (name, committed) in new[] { ("group.json", true), ("group.preparing.json", false) })
        {
            var path = Path.Combine(folder, name);
            if (MaintenanceRecords.Exists(path))
                return new JobGroupAdmission(await ReadAsync(folder, path, cancellationToken), committed);
        }

        return null;
    }

    public async Task<JobGroupRecord> PrepareAdmissionAsync(
        string groupId,
        string fingerprint,
        IReadOnlyList<JobGroupChildRecord> children,
        CancellationToken cancellationToken = default)
    {
        var groupFolder = GroupFolder(groupId);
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
            Children: children.ToArray(),
            AdmissionFingerprint: fingerprint);

        await WriteAsync(record, cancellationToken);
        return record;
    }

    public Task CommitAdmissionAsync(string groupId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var folder = GroupFolder(groupId);
        File.Move(Path.Combine(folder, "group.preparing.json"), Path.Combine(folder, "group.json"));
        return Task.CompletedTask;
    }

    public async Task<JobGroupRecord> LoadAsync(
        string groupId,
        CancellationToken cancellationToken = default)
    {
        var groupFolder = GroupFolder(groupId);
        var path = Path.Combine(groupFolder, "group.json");
        // A missing receipt is an uncommitted group. Access errors must reach the maintenance gate.
        if (Directory.Exists(path))
            throw new DirectoryNotFoundException($"Job group not found: {groupFolder}");
        try { return await ReadAsync(groupFolder, path, cancellationToken); }
        catch (FileNotFoundException ex)
        {
            throw new DirectoryNotFoundException($"Job group not found: {groupFolder}", ex);
        }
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
                groups.Add(await ReadAsync(folder, path, cancellationToken));
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                // Keep the Jobs page resilient if one group artifact is being inspected or repaired.
            }
        }

        return groups;
    }

    private const string FailureSuffix = ".submission-failure.json";
    internal const string FailureFolder = ".failed-submissions";

    private string FailurePath(string runId) =>
        Path.Combine(_root, FailureFolder, EndpointJobLayout.EnsureSafeSegment(runId) + FailureSuffix);

    public async Task RecordFailureAsync(SubmissionFailure failure, CancellationToken ct)
    {
        if (await ReadFailureAsync(failure.RunId, ct) is not null)
            return;
        // The envelope can be unreadable. Use the committed membership for display metadata.
        var child = (await ListAsync(ct)).SelectMany(g => g.Children)
            .FirstOrDefault(c => c.RunId == failure.RunId);
        await WriteJsonAtomicallyAsync(FailurePath(failure.RunId), failure with
        {
            DisplayName = child?.JobName ?? child?.DisplayName,
            Definition = child?.JobDefinitionName,
            DefinitionId = child?.JobDefinitionId
        }, ct);
    }

    public async Task<SubmissionFailure?> ReadFailureAsync(string runId, CancellationToken ct)
    {
        try
        {
            await using var stream = OpenReadCooperatively(FailurePath(runId));
            var failure = await JsonSerializer.DeserializeAsync<SubmissionFailure>(stream, Options, ct);
            if (failure?.RunId != runId || failure.FailedAt == default || string.IsNullOrWhiteSpace(failure.Message))
                throw new InvalidDataException("Invalid retained submission failure.");
            return failure;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<SubmissionFailure>> ListFailuresAsync(CancellationToken ct)
    {
        var folder = Path.Combine(_root, FailureFolder);
        var results = new List<SubmissionFailure>();
        if (Directory.Exists(folder))
            foreach (var path in Directory.EnumerateFiles(folder, "*" + FailureSuffix))
            {
                ct.ThrowIfCancellationRequested();
                if (await ReadFailureAsync(Path.GetFileName(path)[..^FailureSuffix.Length], ct) is { } failure)
                    results.Add(failure);
            }
        return results;
    }

    private string GroupFolder(string groupId) => Path.Combine(_root, EndpointJobLayout.EnsureSafeSegment(groupId));

    private static async Task<JobGroupRecord> ReadAsync(string folder, string path, CancellationToken ct)
    {
        await using var stream = OpenReadCooperatively(path);
        JobGroupFileDto? dto;
        try
        {
            dto = await JsonSerializer.DeserializeAsync<JobGroupFileDto>(stream, Options, ct);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Could not read group admission: {path}", ex);
        }

        if (dto is null || dto.SchemaVersion != "2" || dto.GroupId != Path.GetFileName(folder) ||
            string.IsNullOrWhiteSpace(dto.AdmissionFingerprint) || dto.Children is not { Length: > 0 } ||
            dto.Children.Any(child => child is null || !EndpointJobLayout.IsSafeSegment(child.RunId) ||
                string.IsNullOrWhiteSpace(child.PlanPath) || string.IsNullOrWhiteSpace(child.PlanRevision)))
            throw new InvalidDataException($"Could not read a valid group admission: {path}");

        return ToRecord(folder, dto);
    }

    private async Task WriteAsync(JobGroupRecord record, CancellationToken ct)
    {
        var dto = new JobGroupFileDto
        {
            SchemaVersion = "2",
            GroupId = record.GroupId,
            CreatedAt = record.CreatedAt,
            LastUpdatedAt = record.LastUpdatedAt,
            AdmissionFingerprint = record.AdmissionFingerprint,
            Children = record.Children.Select(c => new JobGroupChildFileDto
            {
                RunId = c.RunId,
                RecoveryHours = c.RecoveryHours,
                Waits = c.Waits,
                PlanPath = c.PlanPath,
                FolderPairId = c.FolderPairId,
                DisplayName = c.DisplayName,
                JobDefinitionName = c.JobDefinitionName,
                JobDefinitionId = c.JobDefinitionId,
                JobName = c.JobName,
                PlanRevision = c.PlanRevision,
                SafetyAssessmentRevision = c.SafetyAssessmentRevision,
                QueuedProgress = c.QueuedProgress
            }).ToArray()
        };

        var path = Path.Combine(record.GroupFolder, "group.preparing.json");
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
                stream.Flush(flushToDisk: true);
            }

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
                JobDefinitionName: c.JobDefinitionName,
                JobName: c.JobName,
                PlanRevision: c.PlanRevision,
                SafetyAssessmentRevision: c.SafetyAssessmentRevision,
                QueuedProgress: c.QueuedProgress,
                JobDefinitionId: c.JobDefinitionId)
                { RecoveryHours = AutomaticRecovery.ValidateHours(c.RecoveryHours), Waits = c.Waits.Validate() }).ToArray(),
            AdmissionFingerprint: dto.AdmissionFingerprint);

    // Carries the job group file fields exchanged through this contract.
    private sealed class JobGroupFileDto
    {
        public string SchemaVersion { get; init; } = "";
        public string GroupId { get; init; } = "";
        public DateTimeOffset CreatedAt { get; init; }
        public DateTimeOffset? LastUpdatedAt { get; init; }
        public string AdmissionFingerprint { get; init; } = "";
        public JobGroupChildFileDto[] Children { get; init; } = [];
    }

    // Carries the job group child file fields exchanged through this contract.
    private sealed class JobGroupChildFileDto
    {
        public int RecoveryHours { get; init; } = AutomaticRecovery.DefaultHours;
        public WaitLimits Waits { get; init; } = WaitLimits.Defaults;
        public string RunId { get; init; } = "";
        public string PlanPath { get; init; } = "";
        public string? FolderPairId { get; init; }
        public string? DisplayName { get; init; }
        public string? JobDefinitionName { get; init; }
        public string? JobDefinitionId { get; init; }
        public string? JobName { get; init; }
        public string PlanRevision { get; init; } = "";
        public string? SafetyAssessmentRevision { get; init; }
        public QueuedJobProgress? QueuedProgress { get; init; }
    }
}
