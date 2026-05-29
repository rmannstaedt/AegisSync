namespace AegisSync.Cli.Commands;

public static class EndpointProcessOnceCommand
{
    public static Command Build(Func<IReadyMarkerTrustService, (EndpointService Endpoint, EndpointRunner Runner)> endpointFactory)
    {
        var trustOptions = new ReadyMarkerTrustCommandOptions();
        var jobsOption = new Option<string>("--jobs", [])
        {
            Description = "Path to the endpoint AegisSyncJobs folder.",
            Required = true
        };
        var allowlistOption = new Option<string[]?>("--allowlist", [])
        {
            Description = "Optional restricted-mode destination roots.",
            Required = false,
            Arity = ArgumentArity.ZeroOrMore,
            AllowMultipleArgumentsPerToken = true
        };

        var cmd = new Command("process-once",
            "Endpoint role: claim and process one waiting ready marker, then exit.");
        cmd.Add(jobsOption);
        cmd.Add(allowlistOption);
        trustOptions.AddTo(cmd);

        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var jobs = pr.GetRequiredValue(jobsOption);
            var allowedRoots = pr.GetValue(allowlistOption) ?? [];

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

            IReadyMarkerTrustService trust;
            try { trust = trustOptions.CreateRequired(pr); }
            catch (InvalidOperationException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }

            IPathAllowlist pathPolicy = normalisedAllowlist.Length == 0
                ? UnrestrictedEndpointPathPolicy.Instance
                : new PathAllowlist(normalisedAllowlist);
            var (endpoint, _) = endpointFactory(trust);
            var outcome = await endpoint.ProcessOneAsync(jobs, pathPolicy, ct);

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
