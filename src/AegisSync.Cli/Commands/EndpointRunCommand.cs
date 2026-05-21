namespace AegisSync.Cli.Commands;

public static class EndpointRunCommand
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

        var cmd = new Command("run",
            "Endpoint role: drain ready markers in a loop until cancelled (Ctrl+C).");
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
            var (_, runner) = endpointFactory(trust);
            runner.OnProcessed += outcome =>
            {
                Console.WriteLine(
                    $"[{DateTimeOffset.Now:HH:mm:ss}] run={outcome.RunId ?? "?"} " +
                    $"action={outcome.ActionId ?? "?"} status={outcome.Status} " +
                    $"{(string.IsNullOrEmpty(outcome.Message) ? "" : $"— {outcome.Message}")}");
            };

            Console.WriteLine($"Endpoint running. Jobs: {jobs}");
            Console.WriteLine(pathPolicy.RestrictedModeEnabled
                ? $"Restricted roots: {string.Join(" | ", pathPolicy.AllowedRoots)}"
                : "Restricted roots: (off)");
            Console.WriteLine("Press Ctrl+C to stop.");

            try
            {
                await runner.RunAsync(jobs, pathPolicy, ct);
            }
            catch (OperationCanceledException) { /* clean shutdown */ }

            Console.WriteLine("Endpoint stopped.");
            return 0;
        });
        return cmd;
    }
}
