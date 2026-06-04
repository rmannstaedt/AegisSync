namespace AegisSync.Service.Roles;

public sealed class MasterServiceOptions
{
    public required string SubmitFolder { get; init; }
    public required string JobsRoot { get; init; }
    public bool EndpointSymmetricExecutionActive { get; init; }
    public string ServiceConfigPath { get; init; } = "";
    public string ServiceCommandLine { get; init; } = "";
    public string MasterHttpUrl { get; init; } = "";

    /// <summary>
    /// Default endpoint jobs folder used when the submit request does not specify one.
    /// May be empty if the master expects every submit request to supply its own endpoint-jobs path.
    /// </summary>
    public string EndpointJobsFolder { get; init; } = "";
    public EndpointJobRootMap EndpointJobRoots { get; init; } = EndpointJobRootMap.Empty;

    /// <summary>
    /// Phase 8.1: folder containing *.profile.json files the UI can list / read / write.
    /// Empty disables the /profiles endpoints.
    /// </summary>
    public string ProfilesFolder { get; init; } = "";

    /// <summary>
    /// Phase 8.1: scratch folder where manifests / plans produced by /scan and /plan land.
    /// Defaults to &lt;JobsRoot&gt;/WizardScratch if empty.
    /// </summary>
    public string ScratchFolder { get; init; } = "";

    public bool ReadyMarkerSigningEnabled { get; init; }
    public string MasterId { get; init; } = "master";
    public string EndpointId { get; init; } = "endpoint";
    public string KeyId { get; init; } = "default";
}

/// <summary>
/// Master-role hosted service.  On startup runs Phase 7 job-level recovery, then watches
/// the submit folder for *.submit.json files, loads each plan, executes it via
/// <see cref="StagedTransferExecutor"/>, writes reports, and removes the processed
/// submit file.
/// </summary>
public sealed class MasterHostedService : BackgroundService
{
    private readonly MasterServiceOptions _options;
    private readonly FileSubmitQueue _submitQueue;
    private readonly MasterPlanSubmissionService _submissionService;
    private readonly OrchestratorJobRecoveryService _recoveryService;
    private readonly IJobStore _jobStore;

    public MasterHostedService(
        MasterServiceOptions options,
        FileSubmitQueue submitQueue,
        MasterPlanSubmissionService submissionService,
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
        Console.WriteLine($"Master service started.");
        Console.WriteLine($"Submit folder: {_options.SubmitFolder}");
        Console.WriteLine($"Jobs root:     {_options.JobsRoot}");
        Console.WriteLine(_options.EndpointSymmetricExecutionActive
            ? "Execution mode: endpoint-symmetric primary execution active."
            : "Execution mode: compatibility staged execution active.");
        if (!string.IsNullOrWhiteSpace(_options.EndpointJobsFolder))
            Console.WriteLine($"Endpoint jobs: {_options.EndpointJobsFolder}");
        foreach (var root in _options.EndpointJobRoots.RootsByEndpointId.OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase))
            Console.WriteLine($"Endpoint jobs ({root.Key}): {root.Value}");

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

        Console.WriteLine("Master service stopped.");
    }

    private async Task RunStartupRecoveryAsync(CancellationToken ct)
    {
        var reconciliationRoots = ReconciliationEndpointJobsFolders();
        if (string.IsNullOrWhiteSpace(_options.EndpointJobsFolder) &&
            reconciliationRoots.Count == 0)
        {
            Console.WriteLine("[master] Recovery skipped: no endpoint-jobs folder configured.");
        }
        else
        {
            Console.WriteLine("[master] Running job-level recovery ...");
            MasterRecoveryReport? report = null;
            try
            {
                report = await _recoveryService.RecoverAsync(
                    _options.EndpointJobsFolder,
                    reconciliationRoots,
                    ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[master] Recovery failed: {ex.Message}");
            }

            if (report is null)
            {
                Console.Error.WriteLine("[master] Continuing submit-claim recovery after job recovery failure.");
            }
            else if (report.Jobs.Count == 0)
            {
                Console.WriteLine("[master] Recovery: no non-terminal jobs.");
            }
            else
            {
                foreach (var job in report.Jobs)
                {
                    Console.WriteLine(
                        $"[master] Recovered runId={job.RunId} outcome={job.Outcome}" +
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
                    "Submit claim could not be read during master startup recovery.",
                    ct);
                Console.Error.WriteLine($"[master] Moved unreadable submit claim to failed submissions: {failureFolder}");
                continue;
            }

            try
            {
                var job = await _jobStore.LoadJobAsync(request.RunId, ct);
                if (JobStatuses.IsTerminal(job.Metadata.Status))
                {
                    File.Delete(orphan);
                    Console.WriteLine($"[master] Removed completed submit claim: {Path.GetFileName(orphan)}");
                }
                else
                {
                    Console.Error.WriteLine(
                        $"[master] Left submit claim for non-terminal job runId={request.RunId}: {orphan}");
                }
            }
            catch (DirectoryNotFoundException)
            {
                if (_submitQueue.TryRequeueProcessingFile(orphan, out var requeued))
                    Console.WriteLine($"[master] Requeued submit claim after crash: {Path.GetFileName(requeued)}");
                else
                    Console.Error.WriteLine($"[master] Could not requeue submit claim; left for inspection: {orphan}");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[master] Could not reconcile submit claim {orphan}: {ex.Message}");
            }
        }
    }

    private IReadOnlyList<string> ReconciliationEndpointJobsFolders()
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(_options.EndpointJobsFolder))
            roots.Add(_options.EndpointJobsFolder);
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
                "Submit file could not be read after the master claimed it.",
                ct);
            if (failureFolder is null)
                Console.Error.WriteLine($"[master] Could not claim submit file: {submitFilePath}");
            else
                Console.Error.WriteLine($"[master] Moved unreadable submit claim to failed submissions: {failureFolder}");
            return;
        }

        var request = new MasterPlanSubmissionRequest
        {
            RunId = claim.Request.RunId,
            PlanPath = claim.Request.PlanPath,
            EndpointJobsFolder = claim.Request.EndpointJobsFolder,
            SubmittedAt = claim.Request.SubmittedAt,
            SafetyOverrideApproved = claim.Request.SafetyOverrideApproved,
            JobDefinitionName = claim.Request.JobDefinitionName,
            JobName = claim.Request.JobName
        };

        Console.WriteLine($"[master] Processing submit: runId={request.RunId}");

        try
        {
            var result = await _submissionService.ProcessAsync(request, _options.EndpointJobsFolder, ct);

            if (!result.Succeeded)
            {
                Console.Error.WriteLine($"[master] Submit failed: runId={result.RunId} {result.Message}");
                if (string.IsNullOrWhiteSpace(result.JobFolder))
                {
                    var failureFolder = await _submitQueue.FailAsync(
                        claim,
                        result.Message ?? "Submit failed before a durable job artifact could be created.",
                        ct);
                    Console.Error.WriteLine($"[master] Moved failed submit claim to failed submissions: {failureFolder}");
                }
                else
                {
                    _submitQueue.Complete(claim);
                }
                return;
            }

            Console.WriteLine(
                $"[master] Job complete: runId={result.RunId} " +
                $"finalized={result.Summary?.Finalized ?? 0} " +
                $"failed={result.Summary?.Failed ?? 0} " +
                $"verif.fail={result.Summary?.VerificationFailed ?? 0}");

            _submitQueue.Complete(claim);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Phase 8: user cancelled THIS job via the control channel. Complete the submit
            // file after the submission service has persisted the Cancelled job status.
            Console.WriteLine($"[master] Job cancelled by user: runId={request.RunId}");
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
            Console.Error.WriteLine($"[master] Error executing {request.RunId}: {ex.Message}");
        }
    }
}
