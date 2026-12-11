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
    public TimeSpan DeferredCompletionPollInterval { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// Orchestrator hosted service. On startup it runs job-level recovery, then watches the submit
/// folder for *.submit.json files, loads each plan, executes it, writes reports, and removes the
/// processed submit file. Deferred endpoint jobs are revisited when their results are available.
/// </summary>
public sealed class OrchestratorHostedService : BackgroundService
{
    private readonly OrchestratorServiceOptions _options;
    private readonly FileSubmitQueue _submitQueue;
    private readonly OrchestratorPlanSubmissionService _submissionService;
    private readonly IOrchestratorStartupRecovery _startupRecovery;
    private readonly OrchestratorJobRecoveryService _jobRecovery;
    private readonly IHostApplicationLifetime _applicationLifetime;
    private readonly HashSet<string> _deferredRunIds = new(StringComparer.Ordinal);
    private long _lastDeferredCompletionCheck;

    public OrchestratorHostedService(
        OrchestratorServiceOptions options,
        FileSubmitQueue submitQueue,
        OrchestratorPlanSubmissionService submissionService,
        IOrchestratorStartupRecovery startupRecovery,
        OrchestratorJobRecoveryService jobRecovery,
        IHostApplicationLifetime applicationLifetime)
    {
        _options = options;
        _submitQueue = submitQueue;
        _submissionService = submissionService;
        _startupRecovery = startupRecovery;
        _jobRecovery = jobRecovery;
        _applicationLifetime = applicationLifetime;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Console.WriteLine("Orchestrator service started.");
        Console.WriteLine($"Submit folder: {_options.SubmitFolder}");
        Console.WriteLine($"Jobs root:     {_options.JobsRoot}");
        Console.WriteLine("Execution mode: endpoint work.");
        foreach (var root in _options.EndpointJobRoots.RootsByEndpointId.OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase))
            Console.WriteLine($"Endpoint work ({root.Key}): {root.Value}");

        await WaitForApplicationStartedAsync(stoppingToken);
        _deferredRunIds.UnionWith(await _startupRecovery.RunAsync(stoppingToken));
        var endpointRoots = _options.EndpointJobRoots.RootsByEndpointId.Values
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Console.WriteLine("Waiting for submit requests ... (Ctrl+C to stop)");

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await CompleteDeferredJobsIfDueAsync(endpointRoots, stoppingToken);
                foreach (var file in _submitQueue.ListPendingSubmitFiles())
                {
                    if (stoppingToken.IsCancellationRequested) break;
                    await ProcessSubmitFileAsync(file, stoppingToken);
                    await CompleteDeferredJobsIfDueAsync(endpointRoots, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown via stoppingToken.
        }

        Console.WriteLine("Orchestrator service stopped.");
    }

    private async Task CompleteDeferredJobsIfDueAsync(IReadOnlyList<string> endpointRoots, CancellationToken ct)
    {
        if (_deferredRunIds.Count == 0 ||
            TimeProvider.System.GetElapsedTime(_lastDeferredCompletionCheck) < _options.DeferredCompletionPollInterval)
            return;

        _lastDeferredCompletionCheck = TimeProvider.System.GetTimestamp();
        try
        {
            var report = await _jobRecovery.CompleteDeferredJobsAsync(_deferredRunIds, endpointRoots, ct);
            foreach (var job in report.Jobs)
            {
                Console.WriteLine($"[orchestrator] Deferred runId={job.RunId} outcome={job.Outcome}: {job.Message}");
                if (job.Outcome is RecoveryOutcome.Completed or RecoveryOutcome.Cancelled or RecoveryOutcome.ExecuteFailed)
                    _deferredRunIds.Remove(job.RunId);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"[orchestrator] Deferred job completion will retry: {ex.Message}");
        }
    }

    private async Task WaitForApplicationStartedAsync(CancellationToken stoppingToken)
    {
        if (_applicationLifetime.ApplicationStarted.IsCancellationRequested)
            return;

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var startedRegistration = _applicationLifetime.ApplicationStarted.Register(
            static state => ((TaskCompletionSource)state!).TrySetResult(),
            started);
        await using var stoppingRegistration = stoppingToken.Register(
            static state => ((TaskCompletionSource)state!).TrySetCanceled(),
            started);

        await started.Task;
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

            if (result.IsDeferred)
            {
                _deferredRunIds.Add(result.RunId);
                Console.WriteLine($"[orchestrator] Job still running: runId={result.RunId} {result.Message}");
            }
            else
            {
                Console.WriteLine(
                    $"[orchestrator] Job complete: runId={result.RunId} " +
                    $"finalized={result.Summary?.Finalized ?? 0} " +
                    $"failed={result.Summary?.Failed ?? 0} " +
                    $"verif.fail={result.Summary?.VerificationFailed ?? 0}");
            }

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
