namespace AegisSync.Service.Roles;

public interface IOrchestratorStartupRecovery
{
    Task<IReadOnlyList<string>> RunAsync(CancellationToken ct);
}

public sealed class OrchestratorStartupRecovery : IOrchestratorStartupRecovery
{
    private readonly OrchestratorServiceOptions _options;
    private readonly FileSubmitQueue _submitQueue;
    private readonly OrchestratorJobRecoveryService _recoveryService;
    private readonly IJobStore _jobStore;
    private readonly OrchestratorRecoveryStatus _status;

    public OrchestratorStartupRecovery(
        OrchestratorServiceOptions options,
        FileSubmitQueue submitQueue,
        OrchestratorJobRecoveryService recoveryService,
        IJobStore jobStore,
        OrchestratorRecoveryStatus status)
    {
        _options = options;
        _submitQueue = submitQueue;
        _recoveryService = recoveryService;
        _jobStore = jobStore;
        _status = status;
    }

    public async Task<IReadOnlyList<string>> RunAsync(CancellationToken ct)
    {
        _status.MarkRecovering("Recovering previous jobs.");
        var report = await RecoverJobsAsync(ct);
        await RecoverSubmitClaimsAsync(ct);
        if (report is null)
            return [];

        _status.MarkCompleted("Startup recovery complete.");
        return report.Jobs
            .Where(job => job.Outcome is RecoveryOutcome.Running or RecoveryOutcome.LoadFailed or RecoveryOutcome.ReconcileFailed)
            .Select(job => job.RunId)
            .ToArray();
    }

    private async Task<OrchestratorRecoveryReport?> RecoverJobsAsync(CancellationToken ct)
    {
        var reconciliationRoots = ReconciliationEndpointJobRoots();
        if (reconciliationRoots.Count == 0)
        {
            Console.WriteLine("[orchestrator] Recovery skipped: no endpoint roots configured.");
            return new OrchestratorRecoveryReport([]);
        }

        Console.WriteLine("[orchestrator] Running job-level recovery ...");
        OrchestratorRecoveryReport report;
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
            _status.MarkFailed(ex.Message);
            return null;
        }

        if (report.Jobs.Count == 0)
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

        return report;
    }

    private async Task RecoverSubmitClaimsAsync(CancellationToken ct)
    {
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
        return _options.EndpointJobRoots.RootsByEndpointId.Values
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
