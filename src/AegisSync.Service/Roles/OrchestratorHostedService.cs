namespace AegisSync.Service.Roles;

public sealed class OrchestratorServiceOptions
{
    public required string SubmitFolder { get; init; }
    public required string JobsRoot { get; init; }
    public string ServiceConfigPath { get; init; } = "";
    public string ServiceCommandLine { get; init; } = "";
    public string OrchestratorHttpUrl { get; init; } = "";
    public EndpointJobRootMap EndpointJobRoots { get; init; } = EndpointJobRootMap.Empty;

    /// <summary>
    /// Folder containing *.profile.json files the UI can list / read / write.
    /// Empty disables the /profiles endpoints.
    /// </summary>
    public string ProfilesFolder { get; init; } = "";

    /// <summary>
    /// Scratch folder where imported endpoint manifests and plans land.
    /// Defaults to &lt;JobsRoot&gt;/WizardScratch if empty.
    /// </summary>
    public string ScratchFolder { get; init; } = "";

    public string OrchestratorId { get; init; } = "orchestrator";
    public string EndpointId { get; init; } = "endpoint";
    public string KeyId { get; init; } = "default";
}

/// <summary>
/// Orchestrator hosted service. On startup it runs job-level recovery, then watches the submit
/// folder for *.submit.json files, loads each plan, executes it, writes reports, and removes the
/// processed submit file.
/// </summary>
public sealed class OrchestratorHostedService : BackgroundService
{
    private readonly OrchestratorServiceOptions _options;
    private readonly FileSubmitQueue _submitQueue;
    private readonly OrchestratorPlanSubmissionService _submissionService;
    private readonly OrchestratorJobRecoveryService _recoveryService;
    private readonly IJobStore _jobStore;

    public OrchestratorHostedService(
        OrchestratorServiceOptions options,
        FileSubmitQueue submitQueue,
        OrchestratorPlanSubmissionService submissionService,
        OrchestratorJobRecoveryService recoveryService,
        IJobStore jobStore)
    {
        _options = options;
        _submitQueue = submitQueue;
        _submissionService = submissionService;
        _recoveryService = recoveryService;
        _jobStore = jobStore;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Console.WriteLine("Orchestrator service started.");
        Console.WriteLine($"Submit folder: {_options.SubmitFolder}");
        Console.WriteLine($"Jobs root:     {_options.JobsRoot}");
        Console.WriteLine("Execution mode: endpoint work.");
        foreach (var root in _options.EndpointJobRoots.RootsByEndpointId.OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase))
            Console.WriteLine($"Endpoint work ({root.Key}): {root.Value}");

        await RunStartupRecoveryAsync(stoppingToken);

        Console.WriteLine("Waiting for submit requests ... (Ctrl+C to stop)");

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                foreach (var file in _submitQueue.ListPendingSubmitFiles())
                {
                    if (stoppingToken.IsCancellationRequested) break;
                    await ProcessSubmitFileAsync(file, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown via stoppingToken.
        }

        Console.WriteLine("Orchestrator service stopped.");
    }

    private async Task RunStartupRecoveryAsync(CancellationToken ct)
    {
        var reconciliationRoots = ReconciliationEndpointJobRoots();
        if (reconciliationRoots.Count == 0)
        {
            Console.WriteLine("[orchestrator] Recovery skipped: no endpoint roots configured.");
        }
        else
        {
            Console.WriteLine("[orchestrator] Running job-level recovery ...");
            OrchestratorRecoveryReport? report = null;
            try
            {
                report = await _recoveryService.RecoverAsync(
                    string.Empty,
                    reconciliationRoots,
                    ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[orchestrator] Recovery failed: {ex.Message}");
            }

            if (report is null)
            {
                Console.Error.WriteLine("[orchestrator] Continuing submit-claim recovery after job recovery failure.");
            }
            else if (report.Jobs.Count == 0)
            {
                Console.WriteLine("[orchestrator] Recovery: no non-terminal jobs.");
            }
            else
            {
                foreach (var job in report.Jobs)
                {
                    Console.WriteLine(
                        $"[orchestrator] Recovered runId={job.RunId} outcome={job.Outcome}" +
                        $"{(string.IsNullOrEmpty(job.Message) ? "" : $" — {job.Message}")}");
                }
            }
        }

        foreach (var orphan in _submitQueue.ListOrphanedProcessingFiles())
        {
            var request = await SubmitProtocol.TryReadAsync(orphan, ct);
            if (request is null)
            {
                var failureFolder = await _submitQueue.FailProcessingFileAsync(
                    orphan,
                    "Submit claim could not be read during orchestrator startup recovery.",
                    ct);
                Console.Error.WriteLine($"[orchestrator] Moved unreadable submit claim to failed submissions: {failureFolder}");
                continue;
            }

            try
            {
                var job = await _jobStore.LoadJobAsync(request.RunId, ct);
                if (JobStatuses.IsTerminal(job.Metadata.Status))
                {
                    File.Delete(orphan);
                    Console.WriteLine($"[orchestrator] Removed completed submit claim: {Path.GetFileName(orphan)}");
                }
                else
                {
                    Console.Error.WriteLine(
                        $"[orchestrator] Left submit claim for non-terminal job runId={request.RunId}: {orphan}");
                }
            }
            catch (DirectoryNotFoundException)
            {
                if (_submitQueue.TryRequeueProcessingFile(orphan, out var requeued))
                    Console.WriteLine($"[orchestrator] Requeued submit claim after crash: {Path.GetFileName(requeued)}");
                else
                    Console.Error.WriteLine($"[orchestrator] Could not requeue submit claim; left for inspection: {orphan}");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[orchestrator] Could not reconcile submit claim {orphan}: {ex.Message}");
            }
        }
    }

    private IReadOnlyList<string> ReconciliationEndpointJobRoots()
    {
        var roots = new List<string>();
        roots.AddRange(_options.EndpointJobRoots.RootsByEndpointId.Values);
        return roots
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private async Task ProcessSubmitFileAsync(string submitFilePath, CancellationToken ct)
    {
        var claim = await _submitQueue.TryClaimAsync(submitFilePath, ct);
        if (claim is null)
        {
            var failureFolder = await _submitQueue.TryFailUnreadableClaimAsync(
                submitFilePath,
                "Submit file could not be read after the orchestrator claimed it.",
                ct);
            if (failureFolder is null)
                Console.Error.WriteLine($"[orchestrator] Could not claim submit file: {submitFilePath}");
            else
                Console.Error.WriteLine($"[orchestrator] Moved unreadable submit claim to failed submissions: {failureFolder}");
            return;
        }

        var request = new OrchestratorPlanSubmissionRequest
        {
            RunId = claim.Request.RunId,
            PlanPath = claim.Request.PlanPath,
            SubmittedAt = claim.Request.SubmittedAt,
            SafetyOverrideApproved = claim.Request.SafetyOverrideApproved,
            JobDefinitionName = claim.Request.JobDefinitionName,
            JobName = claim.Request.JobName,
            FolderPairId = claim.Request.FolderPairId
        };

        Console.WriteLine($"[orchestrator] Processing submit: runId={request.RunId}");

        try
        {
            var result = await _submissionService.ProcessAsync(request, ct);

            if (!result.Succeeded)
            {
                Console.Error.WriteLine($"[orchestrator] Submit failed: runId={result.RunId} {result.Message}");
                if (string.IsNullOrWhiteSpace(result.JobFolder))
                {
                    var failureFolder = await _submitQueue.FailAsync(
                        claim,
                        result.Message ?? "Submit failed before a durable job artifact could be created.",
                        ct);
                    Console.Error.WriteLine($"[orchestrator] Moved failed submit claim to failed submissions: {failureFolder}");
                }
                else
                {
                    _submitQueue.Complete(claim);
                }
                return;
            }

            Console.WriteLine(
                $"[orchestrator] Job complete: runId={result.RunId} " +
                $"finalized={result.Summary?.Finalized ?? 0} " +
                $"failed={result.Summary?.Failed ?? 0} " +
                $"verif.fail={result.Summary?.VerificationFailed ?? 0}");

            _submitQueue.Complete(claim);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // User cancelled this job via the control channel. Complete the submit file after
            // the submission service has persisted the Cancelled job status.
            Console.WriteLine($"[orchestrator] Job cancelled by user: runId={request.RunId}");
            _submitQueue.Complete(claim);
        }
        catch (OperationCanceledException)
        {
            // Host shutdown — leave the .processing file for inspection.
            throw;
        }
        catch (Exception ex)
        {
            // Non-fatal: log and leave the .processing file for inspection.
            Console.Error.WriteLine($"[orchestrator] Error executing {request.RunId}: {ex.Message}");
        }
    }
}
