namespace AegisSync.Infrastructure;

/// <summary>
/// File-based submit protocol: the CLI drops a *.submit.json in the submit folder;
/// the master service picks it up and executes the plan.  (Phase 6)
/// </summary>
public sealed record SubmitRequest
{
    public string SchemaVersion { get; init; } = "1";
    public required string RunId { get; init; }
    public required string PlanPath { get; init; }
    public string EndpointJobsFolder { get; init; } = "";
    public DateTimeOffset SubmittedAt { get; init; }
    public bool SafetyOverrideApproved { get; init; }
    public string? JobDefinitionName { get; init; }
    public string? JobName { get; init; }
}

public static class SubmitProtocol
{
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

    public static string SubmitFileName(string runId)
    {
        EndpointJobLayout.EnsureSafeSegment(runId);
        return $"{runId}.submit.json";
    }

    /// <summary>Write a submit request file atomically (temp + rename).</summary>
    public static async Task WriteAsync(
        SubmitRequest request,
        string submitFolder,
        CancellationToken cancellationToken = default)
    {
        EndpointJobLayout.EnsureSafeSegment(request.RunId);
        FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
            submitFolder,
            SetupDataResetTargetKind.SubmitQueue,
            "Master submit queue.",
            DateTimeOffset.UtcNow);
        Directory.CreateDirectory(submitFolder);
        var finalPath = Path.Combine(submitFolder, SubmitFileName(request.RunId));
        var processingPath = Path.Combine(submitFolder, $"{request.RunId}.processing.json");
        if (File.Exists(finalPath) || File.Exists(processingPath))
            throw new IOException($"A submit request already exists for run id '{request.RunId}'.");

        var tmpPath = finalPath + $".{Guid.NewGuid():N}.tmp";

        try
        {
            await using (var stream = new FileStream(
                tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, request, WriteOptions, cancellationToken);
            }

            File.Move(tmpPath, finalPath, overwrite: false);
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { /* best-effort cleanup */ }
            throw;
        }
    }

    /// <summary>Read a submit request file; returns null if unreadable or malformed.</summary>
    public static async Task<SubmitRequest?> TryReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = doc.RootElement;

            var schemaVersion = root.TryGetProperty("schemaVersion", out var sv)
                && sv.ValueKind == JsonValueKind.String
                ? sv.GetString()
                : "1";
            if (schemaVersion != "1")
                return null;

            var runId = root.GetProperty("runId").GetString();
            var planPath = root.GetProperty("planPath").GetString();
            if (string.IsNullOrWhiteSpace(runId) || string.IsNullOrWhiteSpace(planPath))
                return null;
            EndpointJobLayout.EnsureSafeSegment(runId);

            return new SubmitRequest
            {
                RunId = runId,
                PlanPath = planPath,
                EndpointJobsFolder = root.TryGetProperty("endpointJobsFolder", out var ejf) && ejf.ValueKind == JsonValueKind.String
                    ? ejf.GetString() ?? "" : "",
                SubmittedAt = root.TryGetProperty("submittedAt", out var sat) && sat.ValueKind != JsonValueKind.Null
                    ? sat.GetDateTimeOffset() : DateTimeOffset.MinValue,
                SafetyOverrideApproved = root.TryGetProperty("safetyOverrideApproved", out var soa) &&
                    soa.ValueKind == JsonValueKind.True,
                JobDefinitionName = root.TryGetProperty("jobDefinitionName", out var jdn) && jdn.ValueKind == JsonValueKind.String
                    ? jdn.GetString() : null,
                JobName = root.TryGetProperty("jobName", out var jn) && jn.ValueKind == JsonValueKind.String
                    ? jn.GetString() : null
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }
}

public sealed record ClaimedSubmitRequest(SubmitRequest Request, string ProcessingPath);

public sealed class FileSubmitQueue : ISubmitPlanReferenceReader
{
    private const string FailedSubmissionsDir = "failed-submissions";

    private readonly string _submitFolder;

    public FileSubmitQueue(string submitFolder) => _submitFolder = submitFolder;

    public IReadOnlySet<string> ListReferencedPlanPaths()
    {
        var planPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(_submitFolder))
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
            "Master submit queue.",
            DateTimeOffset.UtcNow);
        Directory.CreateDirectory(_submitFolder);
        return Directory
            .EnumerateFiles(_submitFolder, "*.submit.json")
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    // Phase 7: *.processing.json files left in the submit folder by a crashed master.
    // Recovery compares each file with the JobStore: completed jobs can drop the claim,
    // non-terminal jobs keep it for inspection, and claims without a job are requeued.
    public IReadOnlyList<string> ListOrphanedProcessingFiles()
    {
        if (!Directory.Exists(_submitFolder)) return [];
        return Directory
            .EnumerateFiles(_submitFolder, "*.processing.json")
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task<ClaimedSubmitRequest?> TryClaimAsync(
        string submitFilePath,
        CancellationToken cancellationToken = default)
    {
        var processingPath = ToProcessingPath(submitFilePath);

        try
        {
            File.Move(submitFilePath, processingPath, overwrite: false);
        }
        catch (IOException)
        {
            return null;
        }

        var request = await SubmitProtocol.TryReadAsync(processingPath, cancellationToken);
        return request is null
            ? null
            : new ClaimedSubmitRequest(request, processingPath);
    }

    public void Complete(ClaimedSubmitRequest claim) => File.Delete(claim.ProcessingPath);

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
        if (!File.Exists(processingPath) || File.Exists(submitFilePath))
            return null;

        return await MoveToFailedSubmissionsAsync(
            processingPath,
            runId: null,
            planPath: null,
            message,
            cancellationToken);
    }

    public bool TryRequeueProcessingFile(string processingFilePath, out string submitFilePath)
    {
        submitFilePath = ToSubmitPath(processingFilePath);
        try
        {
            File.Move(processingFilePath, submitFilePath, overwrite: false);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private async Task<string> MoveToFailedSubmissionsAsync(
        string processingFilePath,
        string? runId,
        string? planPath,
        string message,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(processingFilePath))
            throw new FileNotFoundException("Submit claim processing file was not found.", processingFilePath);

        var failedRoot = Path.Combine(_submitFolder, FailedSubmissionsDir);
        Directory.CreateDirectory(failedRoot);

        var failureDir = CreateUniqueFailureDirectory(failedRoot, runId ?? Path.GetFileNameWithoutExtension(processingFilePath));
        var claimFileName = Path.GetFileName(processingFilePath);
        if (string.IsNullOrWhiteSpace(claimFileName))
            claimFileName = "submission.processing.json";

        var failedClaimPath = Path.Combine(failureDir, claimFileName);
        File.Move(processingFilePath, failedClaimPath, overwrite: false);

        var failure = new
        {
            schemaVersion = "1",
            failedAt = DateTimeOffset.UtcNow,
            runId,
            planPath,
            message,
            claimFileName,
            claimPath = failedClaimPath
        };

        await using var stream = new FileStream(
            Path.Combine(failureDir, "failure.json"),
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            useAsync: true);
        await JsonSerializer.SerializeAsync(stream, failure, SubmitProtocol.WriteOptions, cancellationToken);

        return failureDir;
    }

    private IEnumerable<string> EnumerateSubmitReferenceFiles()
    {
        foreach (var path in Directory.EnumerateFiles(_submitFolder, "*.submit.json"))
            yield return path;
        foreach (var path in Directory.EnumerateFiles(_submitFolder, "*.processing.json"))
            yield return path;

        var failedRoot = Path.Combine(_submitFolder, FailedSubmissionsDir);
        if (!Directory.Exists(failedRoot))
            yield break;

        foreach (var path in Directory.EnumerateFiles(failedRoot, "failure.json", SearchOption.AllDirectories))
            yield return path;
    }

    private static void AddReferencedPlanPath(string jsonPath, ISet<string> planPaths)
    {
        try
        {
            using var stream = File.OpenRead(jsonPath);
            using var document = JsonDocument.Parse(stream);
            if (!document.RootElement.TryGetProperty("planPath", out var planPathElement) ||
                planPathElement.ValueKind != JsonValueKind.String)
            {
                return;
            }

            var planPath = planPathElement.GetString();
            if (!string.IsNullOrWhiteSpace(planPath))
                planPaths.Add(Path.GetFullPath(planPath));
        }
        catch
        {
            // Best effort reference discovery; unreadable claims are handled by submit recovery.
        }
    }

    private static string CreateUniqueFailureDirectory(string failedRoot, string? preferredId)
    {
        var timestamp = DateTimeOffset.UtcNow.ToString(
            "yyyyMMddTHHmmssfffZ",
            System.Globalization.CultureInfo.InvariantCulture);
        var safeId = ToSafeFailureSegment(preferredId);
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var suffix = attempt == 0 ? "" : $"-{attempt:00}";
            var path = Path.Combine(failedRoot, $"{timestamp}-{safeId}{suffix}");
            try
            {
                if (Directory.Exists(path))
                    continue;
                Directory.CreateDirectory(path);
                return path;
            }
            catch (IOException)
            {
                // Timestamp collisions are possible in tight tests; try a suffixed sibling.
            }
        }

        var fallback = Path.Combine(failedRoot, $"{timestamp}-{safeId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    private static string ToSafeFailureSegment(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "submission";

        var chars = value
            .Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_')
            .ToArray();
        var segment = new string(chars).Trim('.');
        if (string.IsNullOrWhiteSpace(segment) || segment is "." or "..")
            return "submission";

        return segment.Length <= 80 ? segment : segment[..80];
    }

    private static string ToProcessingPath(string submitFilePath)
    {
        var fileName = Path.GetFileName(submitFilePath);
        if (!fileName.EndsWith(".submit.json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Submit file must end with .submit.json: {submitFilePath}", nameof(submitFilePath));

        var directory = Path.GetDirectoryName(submitFilePath) ?? "";
        var processingFileName = fileName[..^".submit.json".Length] + ".processing.json";
        return Path.Combine(directory, processingFileName);
    }

    private static string ToSubmitPath(string processingFilePath)
    {
        var fileName = Path.GetFileName(processingFilePath);
        if (!fileName.EndsWith(".processing.json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(
                $"Processing file must end with .processing.json: {processingFilePath}",
                nameof(processingFilePath));

        var directory = Path.GetDirectoryName(processingFilePath) ?? "";
        var submitFileName = fileName[..^".processing.json".Length] + ".submit.json";
        return Path.Combine(directory, submitFileName);
    }
}
