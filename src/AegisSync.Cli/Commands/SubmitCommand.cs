namespace AegisSync.Cli.Commands;

public static class SubmitCommand
{
    public static Command Build(ISyncPlanReader planReader)
    {
        var planOption = new Option<FileInfo>("--plan", [])
        {
            Description = "Plan JSON file to submit to the running master service.",
            Required = true
        };
        var masterFolderOption = new Option<string?>("--master-folder", [])
        {
            Description = $"Master submit folder. Defaults to {SubmitProtocol.DefaultSubmitFolder}."
        };
        var endpointJobsOption = new Option<string?>("--endpoint-jobs", [])
        {
            Description = "Endpoint AegisSyncJobs folder the master service should use."
        };

        var cmd = new Command("submit",
            "Submit an approved plan to the running master service (Phase 6 file-based protocol).");
        cmd.Add(planOption);
        cmd.Add(masterFolderOption);
        cmd.Add(endpointJobsOption);

        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var planFile = pr.GetRequiredValue(planOption);
            var masterFolder = pr.GetValue(masterFolderOption) ?? SubmitProtocol.DefaultSubmitFolder;
            var endpointJobs = pr.GetValue(endpointJobsOption) ?? "";

            SyncPlan plan;
            try
            {
                plan = await planReader.ReadAsync(planFile.FullName, ct);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Could not read plan: {ex.Message}");
                return 1;
            }

            var runId = string.IsNullOrWhiteSpace(plan.RunIdCandidate)
                ? Guid.NewGuid().ToString("N")
                : plan.RunIdCandidate;

            var request = new SubmitRequest
            {
                RunId = runId,
                PlanPath = planFile.FullName,
                EndpointJobsFolder = endpointJobs,
                SubmittedAt = DateTimeOffset.UtcNow
            };

            await SubmitProtocol.WriteAsync(request, masterFolder, ct);

            Console.WriteLine($"Submitted to:  {masterFolder}");
            Console.WriteLine($"Run id:        {runId}");
            Console.WriteLine($"Plan:          {planFile.FullName}");
            if (!string.IsNullOrWhiteSpace(endpointJobs))
                Console.WriteLine($"Endpoint jobs: {endpointJobs}");
            return 0;
        });

        return cmd;
    }
}
