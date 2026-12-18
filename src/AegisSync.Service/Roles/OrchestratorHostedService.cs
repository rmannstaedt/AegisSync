namespace AegisSync.Service.Roles;

// Carries orchestrator storage roots, topology and observation settings to hosted services.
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
    public TimeSpan DeferredCompletionPollInterval { get; init; } = TimeSpan.FromSeconds(2);
    public EndpointSpoolAvailability? EndpointAvailability { get; init; }
    internal OrchestratorSchedulerStatus Scheduler { get; } = new();
}

// Claims approved submissions and supervises deferred job observation.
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
    private readonly ISetupWorkGate _workGate;
    private readonly IHostApplicationLifetime _applicationLifetime;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _deferredRunIds = new(StringComparer.Ordinal);

    public OrchestratorHostedService(
        OrchestratorServiceOptions options,
        FileSubmitQueue submitQueue,
        OrchestratorPlanSubmissionService submissionService,
        IOrchestratorStartupRecovery startupRecovery,
        OrchestratorJobRecoveryService jobRecovery,
        ISetupWorkGate workGate,
        IHostApplicationLifetime applicationLifetime)
    {
        _options = options;
        _submitQueue = submitQueue;
        _submissionService = submissionService;
        _startupRecovery = startupRecovery;
        _jobRecovery = jobRecovery;
        _workGate = workGate;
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
        await using var workerLease = await _submitQueue.EnterWorkerAsync(stoppingToken);
        foreach (var runId in await _startupRecovery.RunAsync(stoppingToken))
            _deferredRunIds.TryAdd(runId, 0);
        var endpointRoots = _options.EndpointJobRoots.RootsByEndpointId.Values
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Console.WriteLine("Waiting for submit requests ... (Ctrl+C to stop)");

        using var loops = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        try
        {
            var submissions = WatchSubmissionsAsync(loops.Token);
            var completion = ObserveDeferredJobsAsync(endpointRoots, loops.Token);
            await Task.WhenAny(submissions, completion);
            await loops.CancelAsync();
            await Task.WhenAll(submissions, completion);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal service shutdown.
        }

        Console.WriteLine("Orchestrator service stopped.");
    }

    private async Task WatchSubmissionsAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var active = new Dictionary<string, Task>(StringComparer.OrdinalIgnoreCase);
        var waiting = new FairWorkQueue(StringComparer.OrdinalIgnoreCase);
        var scanFailures = 0;
        var nextClaimScan = DateTimeOffset.MinValue;
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                foreach (var (file, work) in active.Where(pair => pair.Value.IsCompleted).ToArray())
                {
                    await work;
                    active.Remove(file);
                }
                IReadOnlyList<string> candidates;
                try
                {
                    // Only this loop starts submission workers. Never recover a live claim, even on a slow share.
                    if (DateTimeOffset.UtcNow >= nextClaimScan)
                    {
                        var owned = active.Keys.Select(FileSubmitQueue.ToProcessingPath)
                            .ToHashSet(StringComparer.OrdinalIgnoreCase);
                        foreach (var runId in await _startupRecovery.RecoverInactiveClaimsAsync(owned, stoppingToken))
                            _deferredRunIds.TryAdd(runId, 0);
                        nextClaimScan = DateTimeOffset.UtcNow.AddSeconds(5);
                    }
                    candidates = _submitQueue.ListPendingSubmitFiles();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _options.Scheduler.SubmissionScanFailed(active.Count, ++scanFailures);
                    if (scanFailures == 1)
                        Console.Error.WriteLine($"[orchestrator] Submit queue unavailable ({ex.GetType().Name}). Retrying.");
                    await Task.Delay(TimeSpan.FromSeconds(1 << Math.Min(scanFailures, 5)), stoppingToken);
                    continue;
                }
                if (scanFailures > 0)
                {
                    Console.WriteLine("[orchestrator] Submit queue available again.");
                    scanFailures = 0;
                }
                foreach (var file in waiting.Take(candidates, active, OrchestratorSchedulerStatus.SubmissionCapacity))
                {
                    active.Add(file, Task.Run(() => TryProcessSubmitFileAsync(file, stoppingToken), stoppingToken));
                }
                _options.Scheduler.SubmissionPoll(active.Count, candidates.Count);
            }
        }
        finally
        {
            await Task.WhenAll(active.Values);
        }
    }

    private async Task TryProcessSubmitFileAsync(string path, CancellationToken stoppingToken)
    {
        try
        {
            await ProcessSubmitFileAsync(path, stoppingToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Console.Error.WriteLine($"[orchestrator] Could not process submit file {path}: {ex.Message}");
        }
    }

    private Task ObserveDeferredJobsAsync(IReadOnlyList<string> endpointRoots, CancellationToken ct)
    {
        var interval = _options.DeferredCompletionPollInterval > TimeSpan.Zero
            ? _options.DeferredCompletionPollInterval
            : TimeSpan.FromMilliseconds(50);
        return DeferredRunObserver.RunAsync(_deferredRunIds, interval, OrchestratorSchedulerStatus.ObservationCapacity,
            async (runId, token) =>
            {
                var report = await _jobRecovery.CompleteDeferredJobsAsync([runId], endpointRoots, token);
                var job = report.Jobs.SingleOrDefault();
                if (job is null)
                    return false;
                Console.WriteLine($"[orchestrator] Deferred runId={job.RunId} outcome={job.Outcome}: {job.Message}");
                return job.Outcome is RecoveryOutcome.Completed or RecoveryOutcome.Cancelled or RecoveryOutcome.ExecuteFailed or
                    RecoveryOutcome.Unverified or RecoveryOutcome.SkippedOwnership;
            }, ct, _options.Scheduler.ObservationPoll);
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
        ClaimedSubmitRequest? claim;
        await using (await _workGate.EnterAsync(ct))
        {
            claim = await _submitQueue.TryClaimAsync(submitFilePath, ct);
            if (claim is null)
            {
                var failureFolder = await _submitQueue.TryFailUnreadableClaimAsync(
                    submitFilePath,
                    "Submit file could not be read after the orchestrator claimed it.",
                    ct);
                if (failureFolder is not null)
                    Console.Error.WriteLine($"[orchestrator] Moved unreadable submit claim to failed submissions: {failureFolder}");
                return;
            }

            if (await _submitQueue.IsFailedAsync(claim.Request.RunId, ct))
            {
                await _submitQueue.AcknowledgeFailedClaimAsync(claim, ct);
                return;
            }
        }

        var request = new OrchestratorPlanSubmissionRequest
        {
            RunId = claim.Request.RunId,
            PlanPath = claim.Request.PlanPath,
            SubmittedAt = claim.Request.SubmittedAt,
            RecoveredClaim = claim.Request.RecoveredClaim,
            RecoveryHours = claim.Request.RecoveryHours,
            Waits = claim.Request.Waits,
            SafetyOverrideApproved = claim.Request.SafetyOverrideApproved,
            PlanRevision = claim.Request.PlanRevision,
            SafetyAssessmentRevision = claim.Request.SafetyAssessmentRevision,
            JobDefinitionName = claim.Request.JobDefinitionName,
            JobName = claim.Request.JobName,
            FolderPairId = claim.Request.FolderPairId,
            GroupId = claim.Request.GroupId
        };

        Console.WriteLine($"[orchestrator] Processing submit: runId={request.RunId}");

        try
        {
            var result = await _submissionService.ProcessAsync(request, ct);
            var waits = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
            while (result.WaitingForFile is { } path)
            {
                if (waits.TryAdd(path, DateTimeOffset.UtcNow))
                    Console.WriteLine($"[orchestrator] {request.RunId} {result.Message}");
                if (DateTimeOffset.UtcNow - waits[path] >= TimeSpan.FromMinutes(request.Waits.JobRecordMinutes))
                {
                    result = result with { Message = $"Admission blocked by a file lock for {request.Waits.JobRecordMinutes} minute(s). {result.Message}" };
                    break;
                }
                await Task.Delay(FileBusyException.RecordInterval, ct);
                result = await _submissionService.ProcessAsync(request, ct);
            }
            await using var lease = await _workGate.EnterAsync(ct);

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
                _deferredRunIds.TryAdd(result.RunId, 0);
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
            await using var lease = await _workGate.EnterAsync(ct);
            _submitQueue.Complete(claim);
        }
        catch (OperationCanceledException)
        {
            // Host shutdown — leave the .processing file for inspection.
            throw;
        }
        catch (Exception ex)
        {
            // The next inactive-claim scan resolves ownership before retrying or releasing the claim.
            Console.Error.WriteLine($"[orchestrator] Error executing {request.RunId}: {ex.Message}");
        }
    }
}
