namespace AegisSync.Application;

// Owns the CLI-only run lifecycle and publishes the same completion artifacts as managed execution.
public sealed class DiagnosticRunService(
    IJobExecutionStore store, LocalSyncExecutor executor, IClock clock, ReportBuilder reports,
    IMarkdownReportWriter markdown, IJsonReportWriter json)
{
    private readonly JobCompletionService _completion = new(store, clock, reports, markdown, json, null, new());

    public async Task RecoverInterruptedAsync(CancellationToken ct)
    {
        foreach (var summary in await store.ListNonTerminalJobsAsync(ct))
        {
            if (summary.Owner != JobOwner.Diagnostic)
                continue;

            await using var lease = await store.TryAcquireRunWriterAsync(summary.RunId, ct);
            if (lease is null)
                continue;

            var job = await store.LoadJobAsync(summary.RunId, ct);
            if (JobStatuses.IsTerminal(job.Metadata.Status))
                continue;

            if (job.Metadata.PendingCompletion is null)
                await executor.CleanInterruptedStagingAsync(job, ct);
            await _completion.CompleteAsync(job, JobStatus.Cancelled, ct);
        }
    }

    public async Task<RunReport> ExecuteAsync(SyncPlan plan, Action<JobHandle> onStarted, CancellationToken ct)
    {
        // The writer is acquired before publishing Created so another CLI invocation cannot recover a live run.
        await using var lease = await store.TryAcquireRunWriterAsync(plan.RunIdCandidate, ct)
            ?? throw new IOException($"Could not acquire the writer for diagnostic run '{plan.RunIdCandidate}'.");
        var job = await store.CreateJobAsync(plan, cancellationToken: ct);
        onStarted(job);

        JobStatus? terminalStatus = null;
        try
        {
            await store.UpdateStatusAsync(job, JobStatus.Running, ct);
            await executor.ExecuteAsync(job, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            terminalStatus = JobStatus.Cancelled;
        }

        // Finish the report and status publication once execution stops, including after Ctrl+C.
        return await _completion.CompleteAsync(job, terminalStatus, CancellationToken.None)
            ?? throw new InvalidDataException($"Diagnostic run '{job.RunId}' has unfinished actions.");
    }
}
