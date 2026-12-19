namespace AegisSync.Infrastructure;

// Describes the sealed plan and reviewed revision admitted by the orchestrator queue.
/// <summary>
/// File-based submit protocol: the CLI drops a *.submit.json in the submit folder;
/// the orchestrator service picks it up and executes the plan.
/// </summary>
public sealed record SubmitRequest
{
    public string SchemaVersion { get; init; } = SubmitProtocol.ApprovedSchemaVersion;
    public required string RunId { get; init; }
    public required string PlanPath { get; init; }
    public DateTimeOffset SubmittedAt { get; init; }
    public bool RecoveredClaim { get; init; }
    public int RecoveryHours { get; init; } = AutomaticRecovery.DefaultHours;
    public WaitLimits Waits { get; init; } = WaitLimits.Defaults;
    public bool SafetyOverrideApproved { get; init; }
    public string? PlanRevision { get; init; }
    public string? SafetyAssessmentRevision { get; init; }
    public string? JobDefinitionName { get; init; }
    public string? JobName { get; init; }
    public string? FolderPairId { get; init; }
    public string? GroupId { get; init; }
}

// Seals reviewed plans and reads the durable envelopes used by the orchestrator queue.
public static class SubmitProtocol
{
    public const string ApprovedSchemaVersion = "2";

    internal static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>Default submit folder: %ProgramData%\AegisSync\Submit\</summary>
    public static string DefaultSubmitFolder =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "AegisSync", "Submit");

    public static string SubmitFileName(string runId, bool groupChild = false)
    {
        EndpointJobLayout.EnsureSafeSegment(runId);
        return $"{runId}{(groupChild ? ".staged-submit.json" : ".submit.json")}";
    }

    public static string ApprovedPlanPath(string submitFolder, string runId) =>
        Path.Combine(Path.GetFullPath(submitFolder), $"{EndpointJobLayout.EnsureSafeSegment(runId)}.approved-plan.json");

    public static async Task<SubmitRequest> SealPlanAsync(
        SubmitRequest request,
        SyncPlan plan,
        string submitFolder,
        CancellationToken cancellationToken = default)
    {
        var path = ApprovedPlanPath(submitFolder, request.RunId);
        var revision = PlanRevision.Compute(plan);
        EnsureSubmitFolder(submitFolder);
        await new JsonSyncPlanWriter().WriteNewAsync(plan, path, cancellationToken);
        return request with
        {
            SchemaVersion = ApprovedSchemaVersion,
            PlanPath = path,
            PlanRevision = revision
        };
    }

    /// <summary>Write a submit request file atomically (temp + rename).</summary>
    public static async Task WriteAsync(
        SubmitRequest request,
        string submitFolder,
        CancellationToken cancellationToken = default)
    {
        EndpointJobLayout.EnsureSafeSegment(request.RunId);
        EnsureSubmitFolder(submitFolder);
        var finalPath = Path.Combine(submitFolder, SubmitFileName(request.RunId, request.GroupId is not null));
        var processingPath = Path.Combine(submitFolder, $"{request.RunId}.processing.json");
        if (File.Exists(finalPath) || File.Exists(processingPath))
            throw new IOException($"A submit request already exists for run id '{request.RunId}'.");

        await WriteEnvelopeAsync(request, finalPath, replaceClaim: false, cancellationToken);
    }

    internal static async Task WriteEnvelopeAsync(
        SubmitRequest request, string finalPath, bool replaceClaim, CancellationToken cancellationToken)
    {
        var tmpPath = finalPath + $".{Guid.NewGuid():N}.tmp";

        try
        {
            await using (var stream = new FileStream(
                tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, request, WriteOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            if (replaceClaim)
                File.Replace(tmpPath, finalPath, null);
            else
                File.Move(tmpPath, finalPath, overwrite: false);
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { /* best-effort cleanup */ }
            throw;
        }
    }

    /// <summary>Missing or malformed requests return null. Access failures and cancellation propagate.</summary>
    public static async Task<SubmitRequest?> TryReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = doc.RootElement;

            if (ReadOptionalString(root, "schemaVersion") != ApprovedSchemaVersion)
                return null;

            var runId = root.GetProperty("runId").GetString();
            var planPath = root.GetProperty("planPath").GetString();
            var groupId = ReadOptionalString(root, "groupId");
            if (groupId is not null && !EndpointJobLayout.IsSafeSegment(groupId))
                return null;
            if (string.IsNullOrWhiteSpace(runId) || string.IsNullOrWhiteSpace(planPath))
                return null;
            EndpointJobLayout.EnsureSafeSegment(runId);

            return new SubmitRequest
            {
                RunId = runId,
                PlanPath = planPath,
                SubmittedAt = root.TryGetProperty("submittedAt", out var sat) && sat.ValueKind != JsonValueKind.Null
                    ? sat.GetDateTimeOffset() : DateTimeOffset.MinValue,
                RecoveredClaim = root.TryGetProperty("recoveredClaim", out var recovered) && recovered.GetBoolean(),
                Waits = root.TryGetProperty("waits", out var waits)
                    ? (waits.Deserialize<WaitLimits>(WriteOptions) ?? throw new InvalidDataException("Missing wait limits.")).Validate()
                    : WaitLimits.Defaults,
                RecoveryHours = root.TryGetProperty("recoveryHours", out var hours)
                    ? AutomaticRecovery.ValidateHours(hours.GetInt32()) : AutomaticRecovery.DefaultHours,
                SafetyOverrideApproved = root.TryGetProperty("safetyOverrideApproved", out var soa) &&
                    soa.ValueKind == JsonValueKind.True,
                PlanRevision = ReadOptionalString(root, "planRevision"),
                SafetyAssessmentRevision = ReadOptionalString(root, "safetyAssessmentRevision"),
                JobDefinitionName = root.TryGetProperty("jobDefinitionName", out var jdn) && jdn.ValueKind == JsonValueKind.String
                    ? jdn.GetString() : null,
                JobName = root.TryGetProperty("jobName", out var jn) && jn.ValueKind == JsonValueKind.String
                    ? jn.GetString() : null,
                FolderPairId = ReadOptionalString(root, "folderPairId"),
                GroupId = groupId
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is not IOException and not UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? ReadOptionalString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static void EnsureSubmitFolder(string submitFolder)
    {
        FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
            submitFolder,
            SetupDataResetTargetKind.SubmitQueue,
            "Orchestrator submit queue.",
            DateTimeOffset.UtcNow);
        Directory.CreateDirectory(submitFolder);
    }
}

// Associates a queue claim with the request recovered from its processing artifact.
public sealed record ClaimedSubmitRequest(SubmitRequest Request, string ProcessingPath);

// Owns staging, claim, acknowledgement and recovery paths for file-based submissions.
public sealed class FileSubmitQueue : ISubmitPlanReferenceReader, IJobAdmissionQueue
{
    private const string FailedSubmissionsDir = "failed-submissions";

    private readonly string _submitFolder;
    private readonly IJobGroupStore? _groups;

    public FileSubmitQueue(string submitFolder, IJobGroupStore? groups = null)
    {
        _submitFolder = submitFolder;
        _groups = groups;
    }

    public string ApprovedPlanPath(string runId) => SubmitProtocol.ApprovedPlanPath(_submitFolder, runId);

    public string SubmitPath(string runId, bool groupChild) =>
        Path.Combine(_submitFolder, SubmitProtocol.SubmitFileName(runId, groupChild));

    public Task<IAsyncDisposable> EnterWorkerAsync(CancellationToken cancellationToken) =>
        FileSetupWorkGate.OpenAsync(_submitFolder, "worker.lock", TimeSpan.FromSeconds(1), cancellationToken);

    public async Task StageAsync(
        SyncPlan plan,
        OrchestratorPlanSubmissionRequest request,
        CancellationToken cancellationToken = default)
    {
        var submit = new SubmitRequest
        {
            RunId = request.RunId,
            PlanPath = ApprovedPlanPath(request.RunId),
            PlanRevision = request.PlanRevision,
            SubmittedAt = request.SubmittedAt,
            RecoveryHours = request.RecoveryHours,
            Waits = request.Waits,
            SafetyOverrideApproved = request.SafetyOverrideApproved,
            SafetyAssessmentRevision = request.SafetyAssessmentRevision,
            JobDefinitionName = request.JobDefinitionName,
            JobName = request.JobName,
            FolderPairId = request.FolderPairId,
            GroupId = request.GroupId
        };
        var path = SubmitPath(request.RunId, request.GroupId is not null);
        if (request.GroupId is not null && File.Exists(submit.PlanPath))
        {
            var stagedPlan = await new JsonSyncPlanReader().ReadForAdmissionAsync(submit.PlanPath, cancellationToken);
            if (PlanExecutionAdmission.CheckRevision(stagedPlan, submit.PlanRevision) is not null)
                throw new InvalidDataException($"Staged plan diverges for run '{request.RunId}'.");

        }
        else
        {
            submit = await SubmitProtocol.SealPlanAsync(submit, plan, _submitFolder, cancellationToken);
        }

        if (request.GroupId is not null && File.Exists(path))
        {
            var existing = await SubmitProtocol.TryReadAsync(path, cancellationToken);
            if (existing is null || existing with { RecoveredClaim = false } != submit)
                throw new InvalidDataException($"Staged request diverges for run '{request.RunId}'.");
            return;
        }

        await SubmitProtocol.WriteAsync(submit, _submitFolder, cancellationToken);
    }

    public async Task<IReadOnlyList<string>> ListAcceptedRunIdsAsync(CancellationToken cancellationToken = default) =>
        (await InspectSubmissionsAsync(cancellationToken)).AcceptedRunIds;

    public async Task<SubmissionActivity> InspectSubmissionsAsync(CancellationToken cancellationToken)
    {
        var runs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var committed = new Dictionary<string, bool>(StringComparer.Ordinal);
        var awaitingReceipt = 0;
        foreach (var path in EnumeratePendingFiles())
        {
            var request = await SubmitProtocol.TryReadAsync(path, cancellationToken);
            if (request?.GroupId is { } groupId)
            {
                if (!committed.TryGetValue(groupId, out var ready))
                {
                    ready = await ReadCommittedGroupAsync(groupId, cancellationToken) is not null;
                    committed[groupId] = ready;
                }
                if (!ready)
                {
                    awaitingReceipt++;
                    continue;
                }
            }
            runs.Add(request?.RunId ?? Path.GetFileName(path));
        }

        // Follow the pending -> processing rename so an in-flight claim cannot slip between both reads.
        foreach (var processing in ListOrphanedProcessingFiles())
        {
            cancellationToken.ThrowIfCancellationRequested();
            runs.Add(Path.GetFileName(processing)[..^".processing.json".Length]);
        }
        return new SubmissionActivity(runs.Order(StringComparer.OrdinalIgnoreCase).ToArray(), awaitingReceipt);
    }

    public IReadOnlySet<string> ListReferencedPlanPaths()
    {
        var planPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!MaintenanceRecords.Exists(_submitFolder, directory: true))
            return planPaths;

        foreach (var path in EnumerateSubmitReferenceFiles())
            AddReferencedPlanPath(path, planPaths);

        return planPaths;
    }

    public IReadOnlyList<string> ListPendingSubmitFiles()
    {
        FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
            _submitFolder,
            SetupDataResetTargetKind.SubmitQueue,
            "Orchestrator submit queue.",
            DateTimeOffset.UtcNow);
        Directory.CreateDirectory(_submitFolder);
        return EnumeratePendingFiles().Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private IEnumerable<string> EnumeratePendingFiles() => Directory.Exists(_submitFolder)
        ? Directory.EnumerateFiles(_submitFolder, "*.submit.json")
            .Concat(Directory.EnumerateFiles(_submitFolder, "*.staged-submit.json"))
        : [];

    // Startup and live polling reconcile inactive claims against durable jobs and failure receipts.
    public IReadOnlyList<string> ListOrphanedProcessingFiles()
    {
        if (!Directory.Exists(_submitFolder)) return [];
        return Directory
            .EnumerateFiles(_submitFolder, "*.processing.json")
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    // A grouped child is eligible for a claim only after the group receipt makes its staged submission visible.
    public async Task<ClaimedSubmitRequest?> TryClaimAsync(
        string submitFilePath,
        CancellationToken cancellationToken = default)
    {
        var processingPath = ToProcessingPath(submitFilePath);
        var pending = await SubmitProtocol.TryReadAsync(submitFilePath, cancellationToken);
        if (pending?.GroupId is { } groupId && await ReadCommittedGroupAsync(groupId, cancellationToken) is null)
            return null;

        try
        {
            File.Move(submitFilePath, processingPath, overwrite: false);
        }
        catch (IOException)
        {
            return null;
        }

        return await ReadClaimAsync(processingPath, cancellationToken);
    }

    public async Task<ClaimedSubmitRequest?> ReadClaimAsync(string processingPath, CancellationToken cancellationToken)
    {
        var request = await SubmitProtocol.TryReadAsync(processingPath, cancellationToken);
        if (request is null)
            return null;
        if (!OwnsApprovedPlan(request) ||
            !string.Equals(Path.GetFileName(processingPath), $"{request.RunId}.processing.json",
                StringComparison.OrdinalIgnoreCase) ||
            (request.GroupId is not null && !await IsAuthorizedGroupChildAsync(request, cancellationToken)))
            return null;
        return new ClaimedSubmitRequest(request, processingPath);
    }

    private async Task<JobGroupRecord?> ReadCommittedGroupAsync(string groupId, CancellationToken ct)
    {
        if (_groups is null)
            return null;
        try { return await _groups.LoadAsync(groupId, ct); }
        catch (DirectoryNotFoundException) { return null; }
        catch (FileNotFoundException) { return null; }
    }

    private async Task<bool> IsAuthorizedGroupChildAsync(SubmitRequest request, CancellationToken ct)
    {
        var group = await ReadCommittedGroupAsync(request.GroupId!, ct);
        return group is not null && group.Children.Any(child =>
            child.RunId == request.RunId &&
            child.RecoveryHours == request.RecoveryHours && child.Waits == request.Waits &&
            child.PlanPath == request.PlanPath &&
            child.PlanRevision == request.PlanRevision &&
            child.SafetyAssessmentRevision == request.SafetyAssessmentRevision &&
            request.SafetyOverrideApproved == (child.SafetyAssessmentRevision is not null) &&
            child.JobDefinitionName == request.JobDefinitionName &&
            child.JobName == request.JobName &&
            child.FolderPairId == request.FolderPairId);
    }

    public void Complete(ClaimedSubmitRequest claim)
    {
        File.Delete(claim.ProcessingPath);
        if (!OwnsApprovedPlan(claim.Request))
            return;

        try
        {
            File.Delete(claim.Request.PlanPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The job already owns its durable plan. A reader may still hold the queue snapshot.
            // Leave it for owned submit-queue cleanup.
        }
    }

    private bool OwnsApprovedPlan(SubmitRequest request) =>
        !string.IsNullOrWhiteSpace(request.PlanRevision) &&
        string.Equals(request.PlanPath, ApprovedPlanPath(request.RunId), StringComparison.OrdinalIgnoreCase);

    public Task<string> FailAsync(
        ClaimedSubmitRequest claim,
        string message,
        CancellationToken cancellationToken = default) =>
        MoveToFailedSubmissionsAsync(
            claim.ProcessingPath,
            claim.Request.RunId,
            claim.Request.PlanPath,
            message,
            cancellationToken);

    public Task<string> FailProcessingFileAsync(
        string processingFilePath,
        string message,
        CancellationToken cancellationToken = default) =>
        MoveToFailedSubmissionsAsync(
            processingFilePath,
            runId: null,
            planPath: null,
            message,
            cancellationToken);

    public async Task<string?> TryFailUnreadableClaimAsync(
        string submitFilePath,
        string message,
        CancellationToken cancellationToken = default)
    {
        var processingPath = ToProcessingPath(submitFilePath);
        if (!File.Exists(processingPath) || File.Exists(submitFilePath) ||
            await ReadClaimAsync(processingPath, cancellationToken) is not null)
            return null;

        return await MoveToFailedSubmissionsAsync(
            processingPath,
            runId: null,
            planPath: null,
            message,
            cancellationToken);
    }

    public async Task<string> RequeueInterruptedAsync(ClaimedSubmitRequest claim, CancellationToken ct)
    {
        // Mark the claim while still owned. A crash on either side of the final move
        // leaves its original submission time and recovery obligation intact.
        if (!claim.Request.RecoveredClaim)
            await SubmitProtocol.WriteEnvelopeAsync(claim.Request with { RecoveredClaim = true },
                claim.ProcessingPath, replaceClaim: true, ct);
        var path = SubmitPath(claim.Request.RunId, claim.Request.GroupId is not null);
        File.Move(claim.ProcessingPath, path, overwrite: false);
        return path;
    }

    public bool HasFailedSubmission(string runId) =>
        File.Exists(Path.Combine(FailureDirectory(runId), "failure.json"));

    public bool HasPendingSubmission(string runId) =>
        File.Exists(SubmitPath(runId, groupChild: true)) || File.Exists(SubmitPath(runId, groupChild: false)) ||
        File.Exists(Path.Combine(_submitFolder, EndpointJobLayout.EnsureSafeSegment(runId) + ".processing.json"));

    public async Task<bool> IsFailedAsync(string runId, CancellationToken ct) =>
        HasFailedSubmission(runId) || _groups is not null && await _groups.ReadFailureAsync(runId, ct) is not null;

    public Task AcknowledgeFailedClaimAsync(ClaimedSubmitRequest claim, CancellationToken ct) =>
        FinishFailedClaimAsync(claim.ProcessingPath, claim.Request.RunId, ct);

    private async Task FinishFailedClaimAsync(string path, string runId, CancellationToken ct)
    {
        // If publication is interrupted, the processing claim remains the startup retry owner.
        if (_groups is not null && await _groups.ReadFailureAsync(runId, ct) is null)
        {
            await using var stream = File.OpenRead(Path.Combine(FailureDirectory(runId), "failure.json"));
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var record = json.RootElement;
            if (record.GetProperty("runId").GetString() != runId)
                throw new InvalidDataException("Failed claim identity changed.");
            await _groups.RecordFailureAsync(new(runId, record.GetProperty("failedAt").GetDateTimeOffset(),
                record.GetProperty("message").GetString() ?? "Submission failed."), ct);
        }
        File.Delete(path);
    }

    private string FailureDirectory(string runId) =>
        Path.Combine(_submitFolder, FailedSubmissionsDir, EndpointJobLayout.EnsureSafeSegment(runId));

    private async Task<string> MoveToFailedSubmissionsAsync(
        string processingFilePath,
        string? runId,
        string? planPath,
        string message,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(processingFilePath))
            throw new FileNotFoundException("Submit claim processing file was not found.", processingFilePath);

        var claimFileName = Path.GetFileName(processingFilePath);
        runId ??= claimFileName[..^".processing.json".Length];
        var failureDir = FailureDirectory(runId);
        if (HasFailedSubmission(runId))
        {
            await FinishFailedClaimAsync(processingFilePath, runId, cancellationToken);
            return failureDir;
        }

        var pendingDirectory = Path.Combine(_submitFolder, FailedSubmissionsDir, $".preparing-{Guid.NewGuid():N}");
        Directory.CreateDirectory(pendingDirectory);
        await using (var source = File.OpenRead(processingFilePath))
        await using (var copy = new FileStream(
            Path.Combine(pendingDirectory, claimFileName), FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 4096, useAsync: true))
        {
            await source.CopyToAsync(copy, cancellationToken);
            await copy.FlushAsync(cancellationToken);
            copy.Flush(flushToDisk: true);
        }
        var failure = new
        {
            schemaVersion = "1",
            failedAt = DateTimeOffset.UtcNow,
            runId,
            planPath,
            message,
            claimFileName,
            claimPath = Path.Combine(failureDir, claimFileName)
        };

        await using (var stream = new FileStream(
            Path.Combine(pendingDirectory, "failure.json"),
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            useAsync: true))
        {
            await JsonSerializer.SerializeAsync(stream, failure, SubmitProtocol.WriteOptions, cancellationToken);
            await stream.FlushAsync(cancellationToken);
            stream.Flush(flushToDisk: true);
        }

        Directory.Move(pendingDirectory, failureDir);
        await FinishFailedClaimAsync(processingFilePath, runId, cancellationToken);
        return failureDir;
    }

    private IEnumerable<string> EnumerateSubmitReferenceFiles()
    {
        foreach (var path in EnumeratePendingFiles())
            yield return path;
        foreach (var path in Directory.EnumerateFiles(_submitFolder, "*.processing.json"))
            yield return path;

        var failedRoot = Path.Combine(_submitFolder, FailedSubmissionsDir);
        if (!MaintenanceRecords.Exists(failedRoot, directory: true))
            yield break;

        foreach (var folder in Directory.EnumerateDirectories(failedRoot))
        {
            var failurePath = Path.Combine(folder, "failure.json");
            if (!Path.GetFileName(folder).StartsWith('.') && MaintenanceRecords.Exists(failurePath))
                yield return failurePath;
        }
    }

    private static void AddReferencedPlanPath(string jsonPath, ISet<string> planPaths)
    {
        try
        {
            using var stream = File.OpenRead(jsonPath);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = document.RootElement;
            // An archived unreadable claim has no recoverable plan path. A live claim must always carry one.
            if (Path.GetFileName(jsonPath) == "failure.json" && root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("planPath", out var path) && path.ValueKind == JsonValueKind.Null &&
                root.TryGetProperty("schemaVersion", out var version) && version.ValueKind == JsonValueKind.String && version.ValueEquals("1") &&
                root.TryGetProperty("runId", out var run) && run.ValueKind == JsonValueKind.String &&
                run.ValueEquals(Path.GetFileName(Path.GetDirectoryName(jsonPath))) &&
                root.TryGetProperty("claimFileName", out var claim) && claim.ValueKind == JsonValueKind.String &&
                claim.GetString()!.EndsWith(".processing.json", StringComparison.OrdinalIgnoreCase))
                return;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("planPath", out var element) ||
                element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString()))
                throw new InvalidDataException($"Missing plan reference in '{jsonPath}'.");
            planPaths.Add(Path.GetFullPath(element.GetString()!));
        }
        catch (IOException ex) when (FileContention.IsLock(ex)) { throw new FileBusyException(jsonPath, ex); }
        catch (JsonException ex) { throw new InvalidDataException($"Unreadable plan reference '{jsonPath}'.", ex); }
    }

    public static string ToProcessingPath(string submitFilePath)
    {
        var fileName = Path.GetFileName(submitFilePath);
        var suffix = fileName.EndsWith(".staged-submit.json", StringComparison.OrdinalIgnoreCase)
            ? ".staged-submit.json" : ".submit.json";
        if (!fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Unrecognized submit filename: {submitFilePath}", nameof(submitFilePath));

        var directory = Path.GetDirectoryName(submitFilePath) ?? "";
        var processingFileName = fileName[..^suffix.Length] + ".processing.json";
        return Path.Combine(directory, processingFileName);
    }

}
