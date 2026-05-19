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
}

public static class SubmitProtocol
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    /// <summary>Default submit folder: %ProgramData%\AegisSync\Submit\</summary>
    public static string DefaultSubmitFolder =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "AegisSync", "Submit");

    public static string SubmitFileName(string runId) => $"{runId}.submit.json";

    /// <summary>Write a submit request file atomically (temp + rename).</summary>
    public static async Task WriteAsync(
        SubmitRequest request,
        string submitFolder,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(submitFolder);
        var finalPath = Path.Combine(submitFolder, SubmitFileName(request.RunId));
        var tmpPath = finalPath + ".tmp";

        await using (var stream = new FileStream(
            tmpPath, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 4096, useAsync: true))
        {
            await JsonSerializer.SerializeAsync(stream, request, WriteOptions, cancellationToken);
        }

        File.Move(tmpPath, finalPath, overwrite: true);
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
            return new SubmitRequest
            {
                RunId = root.GetProperty("runId").GetString()!,
                PlanPath = root.GetProperty("planPath").GetString()!,
                EndpointJobsFolder = root.TryGetProperty("endpointJobsFolder", out var ejf) && ejf.ValueKind == JsonValueKind.String
                    ? ejf.GetString() ?? "" : "",
                SubmittedAt = root.TryGetProperty("submittedAt", out var sat) && sat.ValueKind != JsonValueKind.Null
                    ? sat.GetDateTimeOffset() : DateTimeOffset.MinValue
            };
        }
        catch
        {
            return null;
        }
    }
}
