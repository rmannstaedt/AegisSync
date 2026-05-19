namespace AegisSync.Cli.Commands;

public static class EndpointRunCommand
{
    public static Command Build(EndpointRunner runner)
    {
        var jobsOption = new Option<string>("--jobs", [])
        {
            Description = "Path to the endpoint AegisSyncJobs folder.",
            Required = true
        };
        var allowlistOption = new Option<string[]>("--allowlist", [])
        {
            Description = "One or more allowed destination roots.",
            Required = true,
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = true
        };

        var cmd = new Command("run",
            "Endpoint role: drain ready markers in a loop until cancelled (Ctrl+C).");
        cmd.Add(jobsOption);
        cmd.Add(allowlistOption);

        runner.OnProcessed += outcome =>
        {
            Console.WriteLine(
                $"[{DateTimeOffset.Now:HH:mm:ss}] run={outcome.RunId ?? "?"} " +
                $"action={outcome.ActionId ?? "?"} status={outcome.Status} " +
                $"{(string.IsNullOrEmpty(outcome.Message) ? "" : $"— {outcome.Message}")}");
        };

        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var jobs = pr.GetRequiredValue(jobsOption);
            var allowedRoots = pr.GetRequiredValue(allowlistOption);

            string[] normalisedAllowlist;
            try
            {
                jobs = DirectoryPathInput.Normalize(jobs);
                normalisedAllowlist = allowedRoots.Select(DirectoryPathInput.Normalize).ToArray();
            }
            catch (ArgumentException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }

            var allowlist = new PathAllowlist(normalisedAllowlist);

            Console.WriteLine($"Endpoint running. Jobs: {jobs}");
            Console.WriteLine($"Allowlist: {string.Join(" | ", allowlist.AllowedRoots)}");
            Console.WriteLine("Press Ctrl+C to stop.");

            try
            {
                await runner.RunAsync(jobs, allowlist, ct);
            }
            catch (OperationCanceledException) { /* clean shutdown */ }

            Console.WriteLine("Endpoint stopped.");
            return 0;
        });
        return cmd;
    }
}
