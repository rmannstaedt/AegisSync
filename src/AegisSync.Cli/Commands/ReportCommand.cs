namespace AegisSync.Cli.Commands;

// Binds CLI arguments for report and translates the result to console output and an exit code.
public static class ReportCommand
{
    public static Command Build(
        IJobStore jobStore,
        ReportBuilder reportBuilder,
        IMarkdownReportWriter mdWriter,
        IJsonReportWriter jsonWriter,
        IClock? clock = null,
        IJobStore? diagnosticStore = null)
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
            try
            {
                if (pr.GetValue(jobsRootOption) is { } root)
                {
                    var store = new FileSystemJobStore(DirectoryPathInput.Normalize(root), clock ?? new SystemClock());
                    job = await store.LoadJobAsync(runId, ct);
                }
                else
                {
                    try { job = await jobStore.LoadJobAsync(runId, ct); }
                    catch (Exception ex) when (diagnosticStore is not null && ex is DirectoryNotFoundException or FileNotFoundException)
                    {
                        job = await diagnosticStore.LoadJobAsync(runId, ct);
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
                var name = string.Equals(format, "json", StringComparison.OrdinalIgnoreCase) ? "report.json" : "report.md";
                var path = Path.Combine(job.JobFolder, "reports", name);
                Console.WriteLine(await File.ReadAllTextAsync(path, ct));
                return 0;
            }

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
}
