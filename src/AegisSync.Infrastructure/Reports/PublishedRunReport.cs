namespace AegisSync.Infrastructure;

// Validate the same open file the caller will render or stream, including during atomic replacement.
public static class PublishedRunReport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static async Task<RunReport?> ReadAsync(Stream stream, JobMetadata job, CancellationToken ct)
    {
        RunReport? report;
        try { report = await JsonSerializer.DeserializeAsync<RunReport>(stream, Options, ct); }
        catch (JsonException) { return null; }
        if (report is null || report.RunId != job.RunId || report.CompletionRevision != job.CompletionRevision)
            return null;
        if (job.CompletionRevision is null)
            return report.TerminalStatus is null && !JobStatuses.IsTerminal(job.Status) ? report : null;
        return JobStatuses.IsTerminal(job.Status) && report.TerminalStatus == job.Status ? report : null;
    }
}
