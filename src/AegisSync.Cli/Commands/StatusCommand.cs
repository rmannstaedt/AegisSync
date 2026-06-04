namespace AegisSync.Cli.Commands;

public static class StatusCommand
{
    public static Command Build(IClock clock)
    {
        var jobsRootOption = new Option<string?>("--jobs-root", [])
        {
            Description = $"Orchestrator job root. Defaults to {FileSystemJobStore.DefaultRoot}."
        };
        var jobOption = new Option<string?>("--job", [])
        {
            Description = "Optional run id. When omitted, all jobs are listed."
        };
        var formatOption = new Option<string>("--format", [])
        {
            Description = "Output format: text or json.",
            DefaultValueFactory = _ => "text"
        };

        var cmd = new Command("status", "Print a Phase 6 orchestrator job status snapshot.");
        cmd.Add(jobsRootOption);
        cmd.Add(jobOption);
        cmd.Add(formatOption);

        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var jobsRoot = pr.GetValue(jobsRootOption) ?? FileSystemJobStore.DefaultRoot;
            var job = pr.GetValue(jobOption);
            var format = (pr.GetValue(formatOption) ?? "text").Trim().ToLowerInvariant();

            if (format is not ("text" or "json"))
            {
                Console.Error.WriteLine("--format must be 'text' or 'json'.");
                return 1;
            }

            try
            {
                jobsRoot = DirectoryPathInput.Normalize(jobsRoot);
            }
            catch (ArgumentException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }

            var store = new FileSystemJobStore(jobsRoot, clock);
            var service = new JobStatusService(store);

            IReadOnlyList<JobStatusSnapshot> snapshots;
            try
            {
                snapshots = await service.GetSnapshotsAsync(job, ct);
            }
            catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException or InvalidDataException)
            {
                Console.Error.WriteLine($"Could not read job status: {ex.Message}");
                return 1;
            }

            if (format == "json")
            {
                var options = new System.Text.Json.JsonSerializerOptions
                {
                    WriteIndented = true,
                    Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
                };
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(snapshots, options));
                return 0;
            }

            if (snapshots.Count == 0)
            {
                Console.WriteLine($"No jobs found under {jobsRoot}.");
                return 0;
            }

            foreach (var snapshot in snapshots)
            {
                Console.WriteLine($"Run id:      {snapshot.RunId}");
                Console.WriteLine($"Created:     {snapshot.CreatedAt:O}");
                Console.WriteLine($"Folder:      {snapshot.JobFolder}");
                Console.WriteLine($"Complete:    {snapshot.IsComplete}");
                Console.WriteLine($"Actions:     {snapshot.TotalActions}");
                Console.WriteLine($"  Approved:  {snapshot.Approved}");
                Console.WriteLine($"  Copying:   {snapshot.CopyingToStaging}");
                Console.WriteLine($"  Verifying: {snapshot.DestinationVerifying}");
                Console.WriteLine($"  Finalized: {snapshot.Finalized}");
                Console.WriteLine($"  Skipped:   {snapshot.Skipped}");
                Console.WriteLine($"  Failed:    {snapshot.Failed}");
                Console.WriteLine($"  Mismatch:  {snapshot.VerificationFailed}");
                Console.WriteLine();
            }

            return 0;
        });

        return cmd;
    }
}
