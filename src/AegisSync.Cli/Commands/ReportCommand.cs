namespace AegisSync.Cli.Commands;

public static class ReportCommand
{
    public static Command Build(
        IJobStore jobStore,
        ReportBuilder reportBuilder,
        IMarkdownReportWriter mdWriter,
        IJsonReportWriter jsonWriter)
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
        cmd.Add(jobOption);
        cmd.Add(formatOption);

        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var runId = pr.GetRequiredValue(jobOption);
            var format = pr.GetRequiredValue(formatOption);

            var job = await jobStore.LoadJobAsync(runId, ct);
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
