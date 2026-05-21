namespace AegisSync.Cli.Commands;

public static class AbandonedCommand
{
    public static Command Build(IAbandonedRecordReader reader)
    {
        var cmd = new Command("abandoned", "Inspect endpoint-abandoned work items (Phase 7).");
        cmd.Add(BuildList(reader));
        cmd.Add(BuildShow(reader));
        return cmd;
    }

    private static Command BuildList(IAbandonedRecordReader reader)
    {
        var jobsOption = new Option<string>("--jobs", [])
        {
            Description = "Path to the endpoint AegisSyncJobs folder.",
            Required = true
        };

        var cmd = new Command("list", "List all abandoned/<runId>/<actionId>/abandoned.json records.");
        cmd.Add(jobsOption);
        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var jobs = pr.GetRequiredValue(jobsOption);
            try { jobs = DirectoryPathInput.Normalize(jobs); }
            catch (ArgumentException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }

            var abandonedRoot = Path.Combine(jobs, EndpointJobLayout.AbandonedDir);
            if (!Directory.Exists(abandonedRoot))
            {
                Console.WriteLine("(no abandoned/ folder)");
                return 0;
            }

            var records = new List<AbandonedRecord>();
            foreach (var runDir in Directory.EnumerateDirectories(abandonedRoot))
            {
                foreach (var actionDir in Directory.EnumerateDirectories(runDir))
                {
                    var path = Path.Combine(actionDir, "abandoned.json");
                    if (!File.Exists(path)) continue;
                    var rec = await reader.TryReadAsync(path, ct);
                    if (rec is not null) records.Add(rec);
                }
            }

            if (records.Count == 0)
            {
                Console.WriteLine("(no abandoned records)");
                return 0;
            }

            Console.WriteLine($"{records.Count} abandoned record(s):");
            foreach (var r in records.OrderBy(r => r.ObservedAt))
            {
                Console.WriteLine($"  {r.ObservedAt:O}  run={r.RunId}  action={r.ActionId}  reason={r.Reason}");
            }
            return 0;
        });
        return cmd;
    }

    private static Command BuildShow(IAbandonedRecordReader reader)
    {
        var jobsOption = new Option<string>("--jobs", [])
        {
            Description = "Path to the endpoint AegisSyncJobs folder.",
            Required = true
        };
        var runIdOption = new Option<string>("--run-id", [])
        {
            Description = "Run id.",
            Required = true
        };
        var actionOption = new Option<string>("--action", [])
        {
            Description = "Action id.",
            Required = true
        };

        var cmd = new Command("show", "Print a single abandoned.json record.");
        cmd.Add(jobsOption);
        cmd.Add(runIdOption);
        cmd.Add(actionOption);
        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var jobs = pr.GetRequiredValue(jobsOption);
            var runId = pr.GetRequiredValue(runIdOption);
            var actionId = pr.GetRequiredValue(actionOption);

            try { jobs = DirectoryPathInput.Normalize(jobs); }
            catch (ArgumentException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }

            var path = EndpointJobLayout.AbandonedRecordPath(jobs, runId, actionId);
            if (!File.Exists(path))
            {
                Console.Error.WriteLine($"No abandoned record at {path}.");
                return 2;
            }

            var rec = await reader.TryReadAsync(path, ct);
            if (rec is null)
            {
                Console.Error.WriteLine($"Could not parse {path}.");
                return 2;
            }

            Console.WriteLine(await File.ReadAllTextAsync(path, ct));
            return 0;
        });
        return cmd;
    }
}
