namespace AegisSync.Cli.Commands;

// Binds diagnostic execution options and prints the outcome from the application lifecycle service.
public static class ExecuteCommand
{
    public static Command Build(
        ISyncPlanReader planReader,
        IJobStore jobStore,
        LocalSyncExecutor localExecutor,
        ReportBuilder reportBuilder,
        IMarkdownReportWriter mdWriter,
        IJsonReportWriter jsonWriter,
        IPlanSafetyGuard planSafetyGuard,
        DestinationSpaceScheduler destinationSpaceScheduler,
        IClock? clock = null,
        IFileSystem? fileSystem = null)
    {
        ArgumentNullException.ThrowIfNull(destinationSpaceScheduler);

        var planOption = new Option<FileInfo>("--plan", [])
        {
            Description = "Plan JSON file.",
            Required = true
        };
        var modeOption = new Option<string>("--mode", [])
        {
            Description = "Execution mode: local.",
            DefaultValueFactory = _ => "local"
        };

        var cmd = new Command("execute", "Execute an approved plan and produce a job folder.");
        var jobsRootOption = new Option<string?>("--jobs-root", [])
        {
            Description = $"Diagnostic job root. Defaults to {FileSystemJobStore.DefaultDiagnosticRoot}."
        };
        cmd.Add(planOption);
        cmd.Add(modeOption);
        cmd.Add(jobsRootOption);

        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var planFile = pr.GetRequiredValue(planOption);
            var modeText = pr.GetRequiredValue(modeOption);

            if (!modeText.Equals("local", StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine($"Unknown execution mode '{modeText}'. Use 'local'.");
                return 1;
            }

            SyncPlan plan;
            try
            {
                plan = await planReader.ReadAsync(planFile.FullName, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return 130; }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Could not read plan: {ex.Message}");
                return 1;
            }

            var rejection = new PlanExecutionAdmission(planSafetyGuard).CheckExplicitPlan(plan, endpointExecution: false)
                ?? (fileSystem is null ? null : PlanExecutionAdmission.CheckPhysicalWritePaths(fileSystem, [plan]))
                ?? PlanExecutionAdmission.CheckDestinationSpace(destinationSpaceScheduler, [plan]);
            if (rejection is not null)
            {
                Console.Error.WriteLine(rejection.Message);
                return 2;
            }

            plan = plan with { RunIdCandidate = Guid.NewGuid().ToString("N") };
            IJobStore executionStore = jobStore;
            if (pr.GetValue(jobsRootOption) is { } root)
            {
                try
                {
                    executionStore = new FileSystemJobStore(DirectoryPathInput.Normalize(root),
                        clock ?? new SystemClock(), JobOwner.Diagnostic);
                }
                catch (ArgumentException ex)
                {
                    Console.Error.WriteLine(ex.Message);
                    return 1;
                }
            }
            var service = new DiagnosticRunService(
                executionStore, localExecutor, clock ?? new SystemClock(), reportBuilder, mdWriter, jsonWriter);
            RunReport report;
            try
            {
                await service.RecoverInterruptedAsync(ct);
                report = await service.ExecuteAsync(plan, job =>
                {
                    Console.WriteLine($"Job folder: {job.JobFolder}");
                    Console.WriteLine($"Mode:       {modeText}");
                    Console.WriteLine($"Executing {plan.Actions.Count} action(s) ...");
                }, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return 130;
            }

            Console.WriteLine($"Run id:    {report.RunId}");
            Console.WriteLine($"Status:    {report.TerminalStatus}");
            Console.WriteLine($"Planned:   {report.Summary.Planned}");
            Console.WriteLine($"Finalized: {report.Summary.Finalized}");
            Console.WriteLine($"Reported:  {report.Summary.Reported}");
            Console.WriteLine($"Skipped:   {report.Summary.Skipped}");
            Console.WriteLine($"Failed:    {report.Summary.Failed}");
            Console.WriteLine($"Verif.fail:{report.Summary.VerificationFailed}");

            return report.TerminalStatus switch
            {
                JobStatus.Cancelled => 130,
                JobStatus.Failed => 2,
                _ => 0
            };
        });
        return cmd;
    }
}
