namespace AegisSync.Service.Roles;

// Defines the startup recovery boundary for queued and interrupted work.
public interface IOrchestratorStartupRecovery
{
    Task<IReadOnlyList<string>> RunAsync(CancellationToken ct);
    Task<IReadOnlyList<string>> RecoverInactiveClaimsAsync(IReadOnlySet<string> active, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>([]);
}

// Reconciles claims and nonterminal runs before normal queue processing.
public sealed class OrchestratorStartupRecovery : IOrchestratorStartupRecovery
{
    private readonly FileSubmitQueue _submitQueue;
    private readonly IJobStore _jobStore;
    private readonly OrchestratorRecoveryStatus _status;
    private readonly ISetupWorkGate _workGate;
    private readonly WizardTaskService? _wizardTasks;

    public OrchestratorStartupRecovery(
        FileSubmitQueue submitQueue,
        IJobStore jobStore,
        OrchestratorRecoveryStatus status,
        ISetupWorkGate workGate,
        WizardTaskService? wizardTasks = null)
    {
        _submitQueue = submitQueue;
        _jobStore = jobStore;
        _status = status;
        _workGate = workGate;
        _wizardTasks = wizardTasks;
    }

    public async Task<IReadOnlyList<string>> RunAsync(CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(1);
        while (true)
        {
            if (await TryRecoverAsync(ct) is { } jobs)
                return jobs;
            await Task.Delay(delay, ct);
            delay = TimeSpan.FromSeconds(Math.Min(30, 2 * delay.TotalSeconds));
        }
    }

    private async Task<IReadOnlyList<string>?> TryRecoverAsync(CancellationToken ct)
    {
        _status.MarkRecovering("Recovering local submit claims, queued runs, and interrupted preparation.");
        try
        {
            await using (await _workGate.EnterAsync(ct))
                _wizardTasks?.RecoverInterruptedTasks(ct);
            await RecoverInactiveClaimsAsync(new HashSet<string>(), ct);
            var jobs = await _jobStore.InspectActiveJobsAsync(ct);
            foreach (var job in jobs.Where(job => job.Status == JobStatus.Running))
            {
                try
                {
                    await using var writer = await _jobStore.TryAcquireRunWriterAsync(job.RunId, ct);
                    if (writer is not null)
                        await _jobStore.RecordOrchestratorInterruptionAsync(job.RunId, ct);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine($"[orchestrator] Could not record interruption for run '{job.RunId}': {ex.Message}");
                }
            }
            _status.MarkCompleted("Local startup recovery complete.");
            return jobs.Select(job => job.RunId).ToArray();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[orchestrator] Recovery failed: {ex.Message}");
            _status.MarkFailed(ex.Message);
            return null;
        }
    }

    public async Task<IReadOnlyList<string>> RecoverInactiveClaimsAsync(IReadOnlySet<string> active, CancellationToken ct)
    {
        await using var lease = await _workGate.EnterAsync(ct);
        var deferred = new List<string>();
        foreach (var orphan in _submitQueue.ListOrphanedProcessingFiles())
        {
            if (active.Contains(orphan))
                continue;
            try
            {
                await RecoverSubmitClaimAsync(orphan, deferred, ct);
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
        return deferred;
    }

    private async Task RecoverSubmitClaimAsync(string path, List<string> deferred, CancellationToken ct)
    {
        var claim = await _submitQueue.ReadClaimAsync(path, ct);
        if (claim is null)
        {
            var failureFolder = await _submitQueue.FailProcessingFileAsync(
                path, "Submit claim could not be read during claim recovery.", ct);
            Console.Error.WriteLine($"[orchestrator] Moved unreadable submit claim to failed submissions: {failureFolder}");
            return;
        }

        var request = claim.Request;
        if (await _submitQueue.IsFailedAsync(request.RunId, ct))
        {
            await _submitQueue.AcknowledgeFailedClaimAsync(claim, ct);
            return;
        }

        try
        {
            var job = await _jobStore.LoadJobAsync(request.RunId, ct);
            if (job.Metadata.Owner != JobOwner.Orchestrator || job.Metadata.RunId != request.RunId ||
                request.PlanRevision != PlanRevision.Compute(job.Plan))
            {
                Console.Error.WriteLine($"[orchestrator] Retained claim for inspection because run '{request.RunId}' has different ownership or plan evidence.");
                return;
            }
            if (JobStatuses.IsTerminal(job.Metadata.Status) ||
                (request.PlanRevision is { } revision && revision == job.Metadata.ExecutionDispatchProof?.PlanRevision))
            {
                if (!JobStatuses.IsTerminal(job.Metadata.Status))
                    deferred.Add(request.RunId);
                _submitQueue.Complete(claim);
                Console.WriteLine($"[orchestrator] Released submit claim now owned by a durable job: {Path.GetFileName(path)}");
            }
            else
            {
                Console.Error.WriteLine($"[orchestrator] Left submit claim for non-terminal job runId={request.RunId}: {path}");
            }
        }
        catch (DirectoryNotFoundException)
        {
            if (_submitQueue.TryRequeue(claim, out var requeued))
                Console.WriteLine($"[orchestrator] Requeued submit claim after crash: {Path.GetFileName(requeued)}");
            else
                Console.Error.WriteLine($"[orchestrator] Could not requeue submit claim; left for inspection: {path}");
        }
    }

}
