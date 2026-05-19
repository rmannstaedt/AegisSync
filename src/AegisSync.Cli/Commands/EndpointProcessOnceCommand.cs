namespace AegisSync.Cli.Commands;

public static class EndpointProcessOnceCommand
{
    public static Command Build(EndpointService endpoint)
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

        var cmd = new Command("process-once",
            "Endpoint role: claim and process one waiting ready marker, then exit.");
        cmd.Add(jobsOption);
        cmd.Add(allowlistOption);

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
            var outcome = await endpoint.ProcessOneAsync(jobs, allowlist, ct);

            if (outcome is null)
            {
                Console.WriteLine("No markers to process.");
                return 0;
            }

            Console.WriteLine($"Run id:    {outcome.RunId ?? "(unknown)"}");
            Console.WriteLine($"Action id: {outcome.ActionId ?? "(unknown)"}");
            Console.WriteLine($"Status:    {outcome.Status}");
            if (!string.IsNullOrEmpty(outcome.Message))
                Console.WriteLine($"Message:   {outcome.Message}");
            return outcome.Status switch
            {
                EndpointResultStatus.Succeeded => 0,
                EndpointResultStatus.Rejected => 3,
                _ => 2
            };
        });
        return cmd;
    }
}
