namespace AegisSync.Service.Roles;

public sealed class MasterServiceOptions
{
    public required string SubmitFolder { get; init; }
    public required string JobsRoot { get; init; }

    /// <summary>
    /// Default endpoint jobs folder used when the submit request does not specify one.
    /// May be empty if the master expects every submit request to supply its own endpoint-jobs path.
    /// </summary>
    public string EndpointJobsFolder { get; init; } = "";
}

/// <summary>
/// Master-role hosted service.  Watches the submit folder for *.submit.json files,
/// loads each plan, executes it via <see cref="StagedTransferExecutor"/>, writes
/// reports, and removes the processed submit file.
/// </summary>
public sealed class MasterHostedService : BackgroundService
{
    private readonly MasterServiceOptions _options;
    private readonly FileSubmitQueue _submitQueue;
    private readonly MasterPlanSubmissionService _submissionService;

    public MasterHostedService(
        MasterServiceOptions options,
        FileSubmitQueue submitQueue,
        MasterPlanSubmissionService submissionService)
    {
        _options = options;
        _submitQueue = submitQueue;
        _submissionService = submissionService;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Console.WriteLine($"Master service started.");
        Console.WriteLine($"Submit folder: {_options.SubmitFolder}");
        Console.WriteLine($"Jobs root:     {_options.JobsRoot}");
        if (!string.IsNullOrWhiteSpace(_options.EndpointJobsFolder))
            Console.WriteLine($"Endpoint jobs: {_options.EndpointJobsFolder}");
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

    private async Task ProcessSubmitFileAsync(string submitFilePath, CancellationToken ct)
    {
        var claim = await _submitQueue.TryClaimAsync(submitFilePath, ct);
        if (claim is null)
        {
            Console.Error.WriteLine($"[master] Could not claim or read submit file: {submitFilePath}");
            return;
        }

        var request = new MasterPlanSubmissionRequest
        {
            RunId = claim.Request.RunId,
            PlanPath = claim.Request.PlanPath,
            EndpointJobsFolder = claim.Request.EndpointJobsFolder,
            SubmittedAt = claim.Request.SubmittedAt
        };

        Console.WriteLine($"[master] Processing submit: runId={request.RunId}");

        try
        {
            var result = await _submissionService.ProcessAsync(request, _options.EndpointJobsFolder, ct);

            if (!result.Succeeded)
            {
                Console.Error.WriteLine($"[master] Submit failed: runId={result.RunId} {result.Message}");
                return;
            }

            Console.WriteLine(
                $"[master] Job complete: runId={result.RunId} " +
                $"finalized={result.Summary?.Finalized ?? 0} " +
                $"failed={result.Summary?.Failed ?? 0} " +
                $"verif.fail={result.Summary?.VerificationFailed ?? 0}");

            _submitQueue.Complete(claim);
        }
        catch (OperationCanceledException)
        {
            // Rethrow so the outer loop exits cleanly; leave the .processing file for inspection.
            throw;
        }
        catch (Exception ex)
        {
            // Non-fatal: log and leave the .processing file for inspection.
            Console.Error.WriteLine($"[master] Error executing {request.RunId}: {ex.Message}");
        }
    }
}
