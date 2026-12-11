namespace AegisSync.Cli.Commands;

public static class SubmitCommand
{
    public static Command Build(ISyncPlanReader planReader, IPlanSafetyGuard planSafetyGuard)
    {
        var planOption = new Option<FileInfo>("--plan", [])
        {
            Description = "Plan JSON file to submit to the running orchestrator service.",
            Required = true
        };
        var submitFolderOption = new Option<string?>("--submit-folder", [])
        {
            Description = $"Orchestrator submit folder. Defaults to {SubmitProtocol.DefaultSubmitFolder}."
        };

        var cmd = new Command("submit",
            "Submit an approved plan to the running orchestrator service.");
        cmd.Add(planOption);
        cmd.Add(submitFolderOption);

        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var planFile = pr.GetRequiredValue(planOption);
            var submitFolderInput = pr.GetValue(submitFolderOption) ?? SubmitProtocol.DefaultSubmitFolder;

            string submitFolder;
            try
            {
                submitFolder = DirectoryPathInput.Normalize(submitFolderInput);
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
                SubmittedAt = DateTimeOffset.UtcNow
            };

            try
            {
                await SubmitProtocol.WriteAsync(request, submitFolder, ct);
            }
            catch (IOException ex)
            {
                Console.Error.WriteLine($"Could not write submit request: {ex.Message}");
                return 1;
            }

            Console.WriteLine($"Submitted to:  {submitFolder}");
            Console.WriteLine($"Run id:        {runId}");
            Console.WriteLine($"Plan:          {planFile.FullName}");
            return 0;
        });

        return cmd;
    }
}
