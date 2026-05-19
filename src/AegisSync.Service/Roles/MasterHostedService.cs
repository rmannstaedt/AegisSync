namespace AegisSync.Service.Roles;

public sealed class MasterServiceOptions
{
    public required string SubmitFolder { get; init; }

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
    private readonly IJobStore _jobStore;
    private readonly ISyncPlanReader _planReader;
    private readonly StagedTransferExecutor _executor;
    private readonly ReportBuilder _reportBuilder;
    private readonly IMarkdownReportWriter _mdWriter;
    private readonly IJsonReportWriter _jsonWriter;

    public MasterHostedService(
        MasterServiceOptions options,
        IJobStore jobStore,
        ISyncPlanReader planReader,
        StagedTransferExecutor executor,
        ReportBuilder reportBuilder,
        IMarkdownReportWriter mdWriter,
        IJsonReportWriter jsonWriter)
    {
        _options = options;
        _jobStore = jobStore;
        _planReader = planReader;
        _executor = executor;
        _reportBuilder = reportBuilder;
        _mdWriter = mdWriter;
        _jsonWriter = jsonWriter;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Console.WriteLine($"Master service started.");
        Console.WriteLine($"Submit folder: {_options.SubmitFolder}");
        if (!string.IsNullOrWhiteSpace(_options.EndpointJobsFolder))
            Console.WriteLine($"Endpoint jobs: {_options.EndpointJobsFolder}");
        Console.WriteLine("Waiting for submit requests ... (Ctrl+C to stop)");

        Directory.CreateDirectory(_options.SubmitFolder);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                foreach (var file in Directory.GetFiles(_options.SubmitFolder, "*.submit.json"))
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
        // Atomically claim the file by renaming to *.processing.json.
        // If another process already claimed it the Move will fail and we skip it.
        var processingPath = Path.ChangeExtension(submitFilePath, null) // strips .json
            .Replace(".submit", ".processing", StringComparison.OrdinalIgnoreCase) + ".json";

        try
        {
            File.Move(submitFilePath, processingPath, overwrite: false);
        }
        catch (IOException)
        {
            return; // Already claimed by another instance.
        }

        var request = await SubmitProtocol.TryReadAsync(processingPath, ct);
        if (request is null)
        {
            Console.Error.WriteLine($"[master] Unreadable submit file: {processingPath}");
            return;
        }

        Console.WriteLine($"[master] Processing submit: runId={request.RunId}");

        try
        {
            if (!File.Exists(request.PlanPath))
            {
                Console.Error.WriteLine($"[master] Plan not found: {request.PlanPath}");
                return;
            }

            var plan = await _planReader.ReadAsync(request.PlanPath, ct);
            var job = await _jobStore.CreateJobAsync(plan, profileId: null, ct);

            Console.WriteLine($"[master] Job created: {job.RunId} ({plan.Actions.Count} action(s))");

            var endpointJobs = !string.IsNullOrWhiteSpace(request.EndpointJobsFolder)
                ? request.EndpointJobsFolder
                : _options.EndpointJobsFolder;

            if (string.IsNullOrWhiteSpace(endpointJobs))
            {
                Console.Error.WriteLine(
                    "[master] No endpoint-jobs folder in submit request or service configuration.");
                return;
            }

            await _executor.ExecuteAsync(job, endpointJobs, ct);

            var states = await CurrentStateReplay.ReplayAsync(plan, job.EventLog, ct);
            await _jobStore.WriteCurrentStateAsync(job, states, ct);

            var report = await _reportBuilder.BuildAsync(job, ct);
            await _jobStore.WriteReportAsync(job, "report.md", _mdWriter.Render(report), ct);
            await _jobStore.WriteReportAsync(job, "report.json", _jsonWriter.Render(report), ct);

            Console.WriteLine(
                $"[master] Job complete: runId={job.RunId} " +
                $"finalized={report.Summary.Finalized} " +
                $"failed={report.Summary.Failed} " +
                $"verif.fail={report.Summary.VerificationFailed}");

            // Clean up the processing file only after success.
            File.Delete(processingPath);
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
