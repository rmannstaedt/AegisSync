namespace AegisSync.Service.Roles;

// Defines the startup recovery boundary for queued and interrupted work.
public interface IOrchestratorStartupRecovery
{
    Task<IReadOnlyList<string>> RunAsync(CancellationToken ct);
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
        _status.MarkRecovering("Recovering local submit claims, queued runs, and interrupted preparation.");
        try
        {
            await RecoverSubmitClaimsAsync(ct);
            var jobs = await _jobStore.ListNonTerminalJobsAsync(ct);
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
            return [];
        }
    }

    private async Task RecoverSubmitClaimsAsync(CancellationToken ct)
    {
        await using var lease = await _workGate.EnterAsync(ct);
        _wizardTasks?.RecoverInterruptedTasks(ct);
        foreach (var orphan in _submitQueue.ListOrphanedProcessingFiles())
        {
            try
            {
                await RecoverSubmitClaimAsync(orphan, ct);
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

    private async Task RecoverSubmitClaimAsync(string path, CancellationToken ct)
    {
        var claim = await _submitQueue.ReadClaimAsync(path, ct);
        if (claim is null)
        {
            var failureFolder = await _submitQueue.FailProcessingFileAsync(
                path, "Submit claim could not be read during orchestrator startup recovery.", ct);
            Console.Error.WriteLine($"[orchestrator] Moved unreadable submit claim to failed submissions: {failureFolder}");
            return;
        }

        var request = claim.Request;
        if (_submitQueue.HasFailedSubmission(request.RunId))
        {
            _submitQueue.AcknowledgeFailedClaim(claim);
            return;
        }

        try
        {
            var job = await _jobStore.LoadJobAsync(request.RunId, ct);
            if (job.Metadata.Owner != JobOwner.Orchestrator)
            {
                Console.Error.WriteLine($"[orchestrator] Retained claim for inspection because run '{request.RunId}' has a different owner.");
                return;
            }
            if (JobStatuses.IsTerminal(job.Metadata.Status) ||
                (request.PlanRevision is { } revision && revision == job.Metadata.ExecutionDispatchProof?.PlanRevision))
            {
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
