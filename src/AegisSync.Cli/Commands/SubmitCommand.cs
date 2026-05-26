namespace AegisSync.Cli.Commands;

public static class SubmitCommand
{
    public static Command Build(ISyncPlanReader planReader, IPlanSafetyGuard planSafetyGuard)
    {
        var planOption = new Option<FileInfo>("--plan", [])
        {
            Description = "Plan JSON file to submit to the running master service.",
            Required = true
        };
        var masterFolderOption = new Option<string?>("--master-folder", ["--submit-folder"])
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
            var masterFolderInput = pr.GetValue(masterFolderOption) ?? SubmitProtocol.DefaultSubmitFolder;
            var endpointJobsInput = pr.GetValue(endpointJobsOption);

            string masterFolder;
            string endpointJobs = "";
            try
            {
                masterFolder = DirectoryPathInput.Normalize(masterFolderInput);
                if (!string.IsNullOrWhiteSpace(endpointJobsInput))
                    endpointJobs = DirectoryPathInput.Normalize(endpointJobsInput);
            }
            catch (ArgumentException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }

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

            var runId = Guid.NewGuid().ToString("N");

            var safety = planSafetyGuard.Assess(plan);
            if (safety.IsBlocked)
            {
                Console.Error.WriteLine("Plan blocked by suspicious-batch guard:");
                foreach (var finding in safety.Findings)
                    Console.Error.WriteLine($"  {finding.Code}: {finding.Message}");
                return 2;
            }

            var request = new SubmitRequest
            {
                RunId = runId,
                PlanPath = planFile.FullName,
                EndpointJobsFolder = endpointJobs,
                SubmittedAt = DateTimeOffset.UtcNow
            };

            try
            {
                await SubmitProtocol.WriteAsync(request, masterFolder, ct);
            }
            catch (IOException ex)
            {
                Console.Error.WriteLine($"Could not write submit request: {ex.Message}");
                return 1;
            }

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
