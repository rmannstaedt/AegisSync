namespace AegisSync.Cli.Commands;

// Binds CLI arguments for report and translates the result to console output and an exit code.
public static class ReportCommand
{
    public static Command Build(
        IJobReportReader jobStore,
        ReportBuilder reportBuilder,
        IMarkdownReportWriter mdWriter,
        IJsonReportWriter jsonWriter,
        IClock? clock = null,
        IJobReportReader? diagnosticStore = null)
    {
        var jobOption = new Option<string>("--job", [])
        {
            Description = "Job run id.",
            Required = true
        };
        var formatOption = new Option<string>("--format", [])
        {
            Description = "Output format: md (default) | json.",
            DefaultValueFactory = _ => "md"
        };

        var cmd = new Command("report", "Print or regenerate the report for a job.");
        var jobsRootOption = new Option<string?>("--jobs-root", [])
        {
            Description = "Read only this job root. Without it, search the Orchestrator and local diagnostic roots."
        };
        cmd.Add(jobOption);
        cmd.Add(formatOption);
        cmd.Add(jobsRootOption);

        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var runId = pr.GetRequiredValue(jobOption);
            var format = pr.GetRequiredValue(formatOption);

            JobHandle job;
            IJobReportReader selected = jobStore;
            try
            {
                if (pr.GetValue(jobsRootOption) is { } root)
                {
                    var store = new FileSystemJobStore(DirectoryPathInput.Normalize(root), clock ?? new SystemClock());
                    job = await store.LoadJobAsync(runId, ct);
                    selected = new FileSystemJobStore(DirectoryPathInput.Normalize(root), clock ?? new SystemClock(), job.Metadata.Owner);
                }
                else
                {
                    try { job = await jobStore.LoadJobAsync(runId, ct); }
                    catch (Exception ex) when (diagnosticStore is not null && ex is DirectoryNotFoundException or FileNotFoundException)
                    {
                        selected = diagnosticStore;
                        job = await selected.LoadJobAsync(runId, ct);
                    }
                }
            }
            catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException or InvalidDataException or ArgumentException)
            {
                Console.Error.WriteLine($"Could not read report: {ex.Message}");
                return 1;
            }
            if (job.Metadata.CompletionRevision is not null)
            {
                try
                {
                    await using var published = string.Equals(format, "json", StringComparison.OrdinalIgnoreCase)
                        ? await OpenJsonAsync(job, ct)
                        : await selected.OpenPublishedMarkdownAsync(runId, ct);
                    if (published is null)
                    {
                        Console.Error.WriteLine("The report does not match the published job completion.");
                        return 1;
                    }
                    using var reader = new StreamReader(published);
                    var buffer = new char[8192];
                    int read;
                    while ((read = await reader.ReadAsync(buffer.AsMemory(), ct)) != 0)
                        await Console.Out.WriteAsync(buffer.AsMemory(0, read), ct);
                    Console.WriteLine();
                    return 0;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    Console.Error.WriteLine($"Could not read published report: {ex.Message}");
                    return 1;
                }
            }

            Console.Error.WriteLine("Interim report. No final completion has been published.");
            var report = await reportBuilder.BuildAsync(job, ct);
            var rendered = format.ToLowerInvariant() switch
            {
                "json" => jsonWriter.Render(report),
                _ => mdWriter.Render(report)
            };
            Console.WriteLine(rendered);
            return 0;
        });
        return cmd;
    }

    private static async Task<Stream?> OpenJsonAsync(JobHandle job, CancellationToken ct)
    {
        var stream = new FileStream(Path.Combine(job.JobFolder, "reports", "report.json"),
            FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, useAsync: true);
        try
        {
            if (await PublishedRunReport.ReadAsync(stream, job.Metadata, ct) is not null)
            {
                stream.Position = 0;
                return stream;
            }
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
        await stream.DisposeAsync();
        return null;
    }
}
