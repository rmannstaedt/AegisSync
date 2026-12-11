namespace AegisSync.Infrastructure;

public sealed class FileSystemJobStore : IJobStore
{
    private const string SupportedJobSchemaVersion = "2";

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
        string? displayName = null,
        CancellationToken cancellationToken = default,
        string? folderPairId = null)
    {
        var runId = string.IsNullOrWhiteSpace(plan.RunIdCandidate)
            ? Guid.NewGuid().ToString("N")
            : plan.RunIdCandidate;
        EndpointJobLayout.EnsureSafeSegment(runId);

        var jobFolder = Path.Combine(_root, runId);
        if (Directory.Exists(jobFolder))
            throw new IOException($"Job folder already exists for run id '{runId}'. Use recovery/resume instead of creating a new job with the same run id.");

        FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
            _root,
            SetupDataResetTargetKind.JobsRoot,
            "Orchestrator durable job root.",
            _clock.UtcNow);
        Directory.CreateDirectory(jobFolder);
        Directory.CreateDirectory(Path.Combine(jobFolder, "logs"));
        Directory.CreateDirectory(Path.Combine(jobFolder, "reports"));

        var metadata = new JobMetadata
        {
            RunId = runId,
            CreatedAt = _clock.UtcNow,
            ProfileId = profileId,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim(),
            FolderPairId = string.IsNullOrWhiteSpace(folderPairId) ? null : folderPairId.Trim(),
            Status = JobStatus.Created,
            LastUpdatedAt = _clock.UtcNow
        };

        await _planWriter.WriteAsync(plan, Path.Combine(jobFolder, "plan.json"), cancellationToken);

        var eventLogPath = Path.Combine(jobFolder, "action-events.jsonl");
        if (!File.Exists(eventLogPath))
            await File.WriteAllTextAsync(eventLogPath, "", cancellationToken);

        await WriteJobJsonAsync(jobFolder, metadata, cancellationToken);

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

    public Task<IReadOnlyList<JobSummary>> ListJobsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(EnumerateSummaries(filter: null));

    public Task<IReadOnlyList<JobSummary>> ListNonTerminalJobsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(EnumerateSummaries(filter: s => !JobStatuses.IsTerminal(s.Status)));

    public async Task UpdateStatusAsync(
        JobHandle job,
        JobStatus status,
        CancellationToken cancellationToken = default)
    {
        var current = await ReadJobJsonAsync(job.JobFolder, cancellationToken);
        var updated = current with { Status = status, LastUpdatedAt = _clock.UtcNow };
        await WriteJobJsonAsync(job.JobFolder, updated, cancellationToken);
        // JobHandle.Metadata is init-only; callers that need the fresh value should reload.
        // We don't mutate the in-memory record on purpose — recovery and status callers
        // always read job.json directly.
    }

    public async Task UpdateStatusAsync(
        JobHandle job,
        JobStatus status,
        JobActionFailureSummary failureSummary,
        CancellationToken cancellationToken = default)
    {
        var current = await ReadJobJsonAsync(job.JobFolder, cancellationToken);
        var updated = current with
        {
            Status = status,
            LastUpdatedAt = _clock.UtcNow,
            FailedActions = Math.Max(0, failureSummary.FailedActions),
            VerificationFailedActions = Math.Max(0, failureSummary.VerificationFailedActions)
        };
        await WriteJobJsonAsync(job.JobFolder, updated, cancellationToken);
        // JobHandle.Metadata is init-only; callers that need the fresh value should reload.
    }

    public async Task UpdateExecutionDispatchProofAsync(
        JobHandle job,
        JobExecutionDispatchProof proof,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proof);
        proof.Validate();

        var current = await ReadJobJsonAsync(job.JobFolder, cancellationToken);
        var updated = current with
        {
            ExecutionDispatchProof = proof,
            LastUpdatedAt = _clock.UtcNow
        };
        await WriteJobJsonAsync(job.JobFolder, updated, cancellationToken);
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

        await WriteJsonAtomicallyAsync(
            Path.Combine(job.JobFolder, "current-state.json"),
            dto,
            cancellationToken);
    }

    public Task WriteReportAsync(
        JobHandle job,
        string reportFileName,
        string content,
        CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(job.JobFolder, "reports", reportFileName);
        return WriteAtomicallyAsync(
            path,
            tempPath => File.WriteAllTextAsync(tempPath, content, Encoding.UTF8, cancellationToken),
            cancellationToken);
    }

    private IReadOnlyList<JobSummary> EnumerateSummaries(Func<JobSummary, bool>? filter)
    {
        var summaries = new List<JobSummary>();
        if (!Directory.Exists(_root)) return summaries;

        foreach (var jobFolder in Directory.EnumerateDirectories(_root))
        {
            var jobJsonPath = Path.Combine(jobFolder, "job.json");
            if (!File.Exists(jobJsonPath)) continue;
            try
            {
                using var doc = ReadJobJsonDocument(jobJsonPath);
                var root = doc.RootElement;
                ValidateJobSchema(root);
                var runId = root.GetProperty("runId").GetString()!;
                var createdAt = root.GetProperty("createdAt").GetDateTimeOffset();
                var status = ReadRequiredJobStatus(root);
                var lastUpdatedAt = root.TryGetProperty("lastUpdatedAt", out var lu) && lu.ValueKind != JsonValueKind.Null
                    ? lu.GetDateTimeOffset()
                    : (DateTimeOffset?)null;
                var displayName = root.TryGetProperty("displayName", out var dn) && dn.ValueKind == JsonValueKind.String
                    ? dn.GetString()
                    : null;
                var profileId = root.TryGetProperty("profileId", out var pid) && pid.ValueKind == JsonValueKind.String
                    ? pid.GetString()
                    : null;
                var failedActions = ReadOptionalNonNegativeInt(root, "failedActions");
                var verificationFailedActions = ReadOptionalNonNegativeInt(root, "verificationFailedActions");
                var summary = new JobSummary(
                    runId,
                    createdAt,
                    jobFolder,
                    status,
                    lastUpdatedAt,
                    displayName,
                    profileId,
                    failedActions,
                    verificationFailedActions);
                if (filter is null || filter(summary))
                    summaries.Add(summary);
            }
            catch
            {
                // Skip unreadable job folders.
            }
        }
        return summaries;
    }

    private static async Task WriteJobJsonAsync(string jobFolder, JobMetadata metadata, CancellationToken ct)
    {
        var dto = new
        {
            schemaVersion = metadata.SchemaVersion,
            runId = metadata.RunId,
            createdAt = metadata.CreatedAt,
            profileId = metadata.ProfileId,
            displayName = metadata.DisplayName,
            folderPairId = metadata.FolderPairId,
            status = metadata.Status.ToString(),
            lastUpdatedAt = metadata.LastUpdatedAt,
            failedActions = metadata.FailedActions,
            verificationFailedActions = metadata.VerificationFailedActions,
            executionDispatchProof = metadata.ExecutionDispatchProof is null
                ? null
                : new
                {
                    proofId = metadata.ExecutionDispatchProof.ProofId,
                    createdAt = metadata.ExecutionDispatchProof.CreatedAt,
                    destinationSpaceProofSatisfied = metadata.ExecutionDispatchProof.DestinationSpaceProofSatisfied,
                    planSafetyProofSatisfied = metadata.ExecutionDispatchProof.PlanSafetyProofSatisfied,
                    executorKind = metadata.ExecutionDispatchProof.ExecutorKind,
                    endpointOperationIds = metadata.ExecutionDispatchProof.EndpointOperationIds
                }
        };
        await WriteJsonAtomicallyAsync(Path.Combine(jobFolder, "job.json"), dto, ct);
    }

    private static Task WriteJsonAtomicallyAsync(string path, object dto, CancellationToken ct) =>
        WriteAtomicallyAsync(path, async tempPath =>
        {
            await using var stream = new FileStream(
                tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096, useAsync: true);
            await JsonSerializer.SerializeAsync(stream, dto, Options, ct);
            await stream.FlushAsync(ct);
        }, ct);

    private static async Task WriteAtomicallyAsync(
        string path,
        Func<string, Task> writeTempFileAsync,
        CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException($"Path has no directory: {path}");
        Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await writeTempFileAsync(tempPath);
            ct.ThrowIfCancellationRequested();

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

    private static JsonDocument ReadJobJsonDocument(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        return JsonDocument.Parse(stream);
    }

    private static async Task<JsonDocument> ReadJobJsonDocumentAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            useAsync: true);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    private static async Task<JobMetadata> ReadJobJsonAsync(string jobFolder, CancellationToken ct)
    {
        var path = Path.Combine(jobFolder, "job.json");
        using var doc = await ReadJobJsonDocumentAsync(path, ct);
        var root = doc.RootElement;
        ValidateJobSchema(root);
        return new JobMetadata
        {
            SchemaVersion = root.GetProperty("schemaVersion").GetString()!,
            RunId = root.GetProperty("runId").GetString()!,
            CreatedAt = root.GetProperty("createdAt").GetDateTimeOffset(),
            ProfileId = root.TryGetProperty("profileId", out var pid) && pid.ValueKind == JsonValueKind.String
                ? pid.GetString() : null,
            DisplayName = root.TryGetProperty("displayName", out var dn) && dn.ValueKind == JsonValueKind.String
                ? dn.GetString() : null,
            FolderPairId = root.TryGetProperty("folderPairId", out var fpid) && fpid.ValueKind == JsonValueKind.String
                ? fpid.GetString() : null,
            Status = ReadRequiredJobStatus(root),
            LastUpdatedAt = root.TryGetProperty("lastUpdatedAt", out var lu) && lu.ValueKind != JsonValueKind.Null
                ? lu.GetDateTimeOffset() : null,
            FailedActions = ReadOptionalNonNegativeInt(root, "failedActions"),
            VerificationFailedActions = ReadOptionalNonNegativeInt(root, "verificationFailedActions"),
            ExecutionDispatchProof = ReadExecutionDispatchProof(root)
        };
    }

    private static int ReadOptionalNonNegativeInt(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var property) ||
            property.ValueKind == JsonValueKind.Null)
            return 0;

        if (property.ValueKind != JsonValueKind.Number ||
            !property.TryGetInt32(out var value))
            return 0;

        return Math.Max(0, value);
    }

    private static void ValidateJobSchema(JsonElement root)
    {
        if (!root.TryGetProperty("schemaVersion", out var schema) ||
            schema.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException("Job metadata is missing required 'schemaVersion'.");
        }

        var schemaVersion = schema.GetString();
        if (!string.Equals(schemaVersion, SupportedJobSchemaVersion, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Job metadata schemaVersion '{schemaVersion}' is not supported.");
        }
    }

    private static JobStatus ReadRequiredJobStatus(JsonElement root)
    {
        if (!root.TryGetProperty("status", out var status) ||
            status.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException("Job metadata is missing required 'status'.");
        }

        return StrictEnumParser.Parse<JobStatus>(status.GetString(), "status");
    }

    private static JobExecutionDispatchProof? ReadExecutionDispatchProof(JsonElement root)
    {
        if (!root.TryGetProperty("executionDispatchProof", out var proofElement) ||
            proofElement.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;

        var proof = new JobExecutionDispatchProof
        {
            ProofId = proofElement.GetProperty("proofId").GetString()!,
            CreatedAt = proofElement.GetProperty("createdAt").GetDateTimeOffset(),
            DestinationSpaceProofSatisfied = proofElement.GetProperty("destinationSpaceProofSatisfied").GetBoolean(),
            PlanSafetyProofSatisfied = proofElement.GetProperty("planSafetyProofSatisfied").GetBoolean(),
            ExecutorKind = proofElement.TryGetProperty("executorKind", out var kind) && kind.ValueKind == JsonValueKind.String
                ? kind.GetString()
                : null,
            EndpointOperationIds = ReadEndpointOperationIds(proofElement)
        };

        return proof.Validate();
    }

    private static IReadOnlyList<string> ReadEndpointOperationIds(JsonElement proofElement)
    {
        if (!proofElement.TryGetProperty("endpointOperationIds", out var ids) ||
            ids.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return Array.Empty<string>();
        }

        if (ids.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();

        return ids.EnumerateArray()
            .Where(id => id.ValueKind == JsonValueKind.String)
            .Select(id => id.GetString()!)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToArray();
    }
}
