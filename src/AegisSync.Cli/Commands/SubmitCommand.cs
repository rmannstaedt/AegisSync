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
        var controlOption = new Option<string?>("--orchestrator-url", [])
        {
            Description = "Submit through the authenticated local Windows control channel."
        };
        cmd.Add(planOption);
        cmd.Add(submitFolderOption);
        cmd.Add(controlOption);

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
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Could not read plan: {ex.Message}");
                return 1;
            }

            var runId = Guid.NewGuid().ToString("N");

            if (new PlanExecutionAdmission(planSafetyGuard).CheckExplicitPlan(plan, endpointExecution: true) is { } rejection)
            {
                Console.Error.WriteLine(rejection.Message);
                return 2;
            }

            if (pr.GetValue(controlOption) is { } address)
            {
                try
                {
                    using var client = new HttpOrchestratorControlClient(WindowsLocalControlChannel.LocalAddress(address));
                    var result = await client.SubmitAsync(new SubmitDto(planFile.FullName,
                        PlanRevision: PlanRevision.Compute(plan)), ct);
                    Console.WriteLine($"Run id:        {result.RunId}");
                    Console.WriteLine($"Plan:          {planFile.FullName}");
                    return 0;
                }
                catch (Exception ex) when (ex is HttpRequestException or ArgumentException)
                {
                    Console.Error.WriteLine($"Could not submit to the Orchestrator: {ex.Message}");
                    return 1;
                }
            }

            var request = new SubmitRequest
            {
                RunId = runId,
                PlanPath = planFile.FullName,
                SubmittedAt = DateTimeOffset.UtcNow
            };

            try
            {
                await using var lease = await new FileSetupWorkGate(submitFolder).EnterAsync(ct);
                var sealedRequest = await SubmitProtocol.SealPlanAsync(request, plan, submitFolder, ct);
                await SubmitProtocol.WriteAsync(sealedRequest, submitFolder, ct);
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
