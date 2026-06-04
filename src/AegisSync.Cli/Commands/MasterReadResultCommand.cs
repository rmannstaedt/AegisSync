namespace AegisSync.Cli.Commands;

public static class MasterReadResultCommand
{
    public static Command Build(string roleLabel = "Master role")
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

        var cmd = new Command("read-result",
            $"{roleLabel}: read the endpoint's result or failure file for a given (run-id, action-id).");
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

            var completed = EndpointJobLayout.CompletedResultPath(jobs, runId, actionId);
            var failure = EndpointJobLayout.FailedFailurePath(jobs, runId, actionId);

            if (File.Exists(completed))
            {
                Console.WriteLine("succeeded");
                Console.WriteLine();
                Console.WriteLine(await File.ReadAllTextAsync(completed, ct));
                return 0;
            }
            if (File.Exists(failure))
            {
                Console.WriteLine("failed");
                Console.WriteLine();
                Console.WriteLine(await File.ReadAllTextAsync(failure, ct));
                return 2;
            }
            Console.WriteLine("pending");
            return 1;
        });
        return cmd;
    }
}
