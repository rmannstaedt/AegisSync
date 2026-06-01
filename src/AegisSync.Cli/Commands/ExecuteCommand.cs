namespace AegisSync.Cli.Commands;

public static class ExecuteCommand
{
    public static Command Build(
        ISyncPlanReader planReader,
        IJobStore jobStore,
        LocalSyncExecutor localExecutor,
        Func<IReadyMarkerTrustService, IStagedPlanExecutor> stagedExecutorFactory,
        ReportBuilder reportBuilder,
        IMarkdownReportWriter mdWriter,
        IJsonReportWriter jsonWriter,
        IPlanSafetyGuard planSafetyGuard,
        DestinationSpaceScheduler destinationSpaceScheduler)
    {
        ArgumentNullException.ThrowIfNull(destinationSpaceScheduler);

        var trustOptions = new ReadyMarkerTrustCommandOptions();
        var planOption = new Option<FileInfo>("--plan", [])
        {
            Description = "Plan JSON file.",
            Required = true
        };
        var modeOption = new Option<string>("--mode", [])
        {
            Description = "Execution mode: local (default) | staged.",
            DefaultValueFactory = _ => "local"
        };
        var endpointJobsOption = new Option<string?>("--endpoint-jobs", [])
        {
            Description = "Endpoint AegisSyncJobs folder (required for --mode staged)."
        };

        var cmd = new Command("execute", "Execute an approved plan and produce a job folder.");
        cmd.Add(planOption);
        cmd.Add(modeOption);
        cmd.Add(endpointJobsOption);
        trustOptions.AddTo(cmd);

        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var planFile = pr.GetRequiredValue(planOption);
            var modeText = pr.GetRequiredValue(modeOption);
            var endpointJobs = pr.GetValue(endpointJobsOption);

            var staged = modeText.Equals("staged", StringComparison.OrdinalIgnoreCase);
            if (!staged && !modeText.Equals("local", StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine($"Unknown execution mode '{modeText}'. Use 'local' or 'staged'.");
                return 1;
            }
            if (staged && string.IsNullOrWhiteSpace(endpointJobs))
            {
                Console.Error.WriteLine("--mode staged requires --endpoint-jobs <folder>.");
                return 1;
            }
            if (staged)
            {
                try { endpointJobs = DirectoryPathInput.Normalize(endpointJobs!); }
                catch (ArgumentException ex)
                {
                    Console.Error.WriteLine(ex.Message);
                    return 1;
                }
            }

            IReadyMarkerTrustService? trust = null;
            if (staged)
            {
                try { trust = trustOptions.CreateRequired(pr); }
                catch (InvalidOperationException ex)
                {
                    Console.Error.WriteLine(ex.Message);
                    return 1;
                }
            }

            var plan = await planReader.ReadAsync(planFile.FullName, ct);
            var safety = planSafetyGuard.Assess(plan);
            if (safety.IsBlocked)
            {
                Console.Error.WriteLine("Plan blocked by suspicious-batch guard:");
                foreach (var finding in safety.Findings)
                    Console.Error.WriteLine($"  {finding.Code}: {finding.Message}");
                return 2;
            }

            if (DestinationSpaceScheduler.HasSpaceAffectingActions(plan))
            {
                var destinationSpace = destinationSpaceScheduler.Schedule(plan);
                if (!destinationSpace.IsSafe || destinationSpace.RequiresReordering)
                {
                    Console.Error.WriteLine(DestinationSpaceScheduler.FormatBlockReason(destinationSpace));
                    return 2;
                }
            }

            plan = plan with { RunIdCandidate = Guid.NewGuid().ToString("N") };
            var job = await jobStore.CreateJobAsync(plan, profileId: null, cancellationToken: ct);
            await jobStore.UpdateStatusAsync(job, JobStatus.Running, ct);

            Console.WriteLine($"Job folder: {job.JobFolder}");
            Console.WriteLine($"Mode:       {modeText}");
            Console.WriteLine($"Executing {plan.Actions.Count} action(s) ...");

            if (staged)
                await stagedExecutorFactory(trust!).ExecuteAsync(job, endpointJobs!, ct);
            else
                await localExecutor.ExecuteAsync(job, ct);

            var states = await CurrentStateReplay.ReplayAsync(plan, job.EventLog, ct);
            await jobStore.WriteCurrentStateAsync(job, states, ct);

            var report = await reportBuilder.BuildAsync(job, ct);
            await jobStore.WriteReportAsync(job, "report.md", mdWriter.Render(report), ct);
            await jobStore.WriteReportAsync(job, "report.json", jsonWriter.Render(report), ct);
            var terminalStatus = JobOutcomeClassifier.TerminalStatusFor(report);
            await jobStore.UpdateStatusAsync(job, terminalStatus, ct);

            Console.WriteLine($"Run id:    {job.RunId}");
            Console.WriteLine($"Planned:   {report.Summary.Planned}");
            Console.WriteLine($"Finalized: {report.Summary.Finalized}");
            Console.WriteLine($"Reported:  {report.Summary.Reported}");
            Console.WriteLine($"Skipped:   {report.Summary.Skipped}");
            Console.WriteLine($"Failed:    {report.Summary.Failed}");
            Console.WriteLine($"Verif.fail:{report.Summary.VerificationFailed}");

            return terminalStatus == JobStatus.Failed ? 2 : 0;
        });
        return cmd;
    }
}
