namespace AegisSync.Cli.Commands;

// Binds CLI arguments for submit and translates the result to console output and an exit code.
public static class SubmitCommand
{
    public static Command Build(ISyncPlanReader planReader, IPlanSafetyGuard planSafetyGuard,
        Func<string, HttpOrchestratorControlClient>? connect = null)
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
        var requestIdOption = new Option<Guid?>("--request-id", [])
        {
            Description = "Stable ID to reuse when retrying a submission over the local control channel."
        };
        cmd.Add(planOption);
        cmd.Add(submitFolderOption);
        cmd.Add(controlOption);
        cmd.Add(requestIdOption);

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

            if (plan.SyncMode == SyncMode.TwoWay)
            {
                Console.Error.WriteLine("Submit two-way runs from the saved job's combined Review in AegisSync.");
                return 2;
            }

            if (plan.ReviewedDeletePolicy == DeletePolicy.Delete)
            {
                Console.Error.WriteLine("Submit Mirror runs from the saved job's Review in AegisSync.");
                return 2;
            }

            var runId = Guid.NewGuid().ToString("N");

            if (new PlanExecutionAdmission(planSafetyGuard).CheckExplicitPlan(plan, endpointExecution: true) is { } rejection)
            {
                Console.Error.WriteLine(rejection.Message);
                return 2;
            }

            if (pr.GetValue(controlOption) is { } address)
            {
                var requestId = pr.GetValue(requestIdOption) ?? Guid.NewGuid();
                try
                {
                    var selector = WindowsLocalControlChannel.LocalAddress(address);
                    using var client = connect?.Invoke(selector) ?? new HttpOrchestratorControlClient(selector);
                    var result = await client.SubmitAsync(new SubmitDto(planFile.FullName,
                        PlanRevision: PlanRevision.Compute(plan), RequestId: requestId), ct);
                    Console.WriteLine($"Run id:        {result.RunId}");
                    Console.WriteLine($"Plan:          {planFile.FullName}");
                    return 0;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is HttpRequestException or ArgumentException or IOException or
                    InvalidDataException or TimeoutException or OperationCanceledException or System.Text.Json.JsonException)
                {
                    ct.ThrowIfCancellationRequested();
                    if (SubmissionRejection.Confirmed(ex, new(requestId, false)))
                    {
                        Console.Error.WriteLine($"Submission rejected. {ex.Message}");
                        return 1;
                    }
                    Console.Error.WriteLine($"Could not confirm submission. {ex.Message}");
                    Console.Error.WriteLine($"Retry with the same plan and --request-id {requestId:D}.");
                    return 1;
                }
            }

            if (pr.GetValue(requestIdOption) is not null)
            {
                Console.Error.WriteLine("--request-id requires --orchestrator-url.");
                return 1;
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
