// AegisSync Service Host — master or endpoint role.
//
// Usage:
//   AegisSync.Service --role master   [--submit-folder <path>] [--endpoint-jobs <path>] [--http-port <port>]
//   AegisSync.Service --role endpoint  --jobs <folder> --allowlist <root> [<root> ...]

var roleOption = new Option<string>("--role", [])
{
    Description = "Service role: 'master' or 'endpoint'.",
    Required = true
};

var submitFolderOption = new Option<string?>("--submit-folder", [])
{
    Description = $"Folder to watch for *.submit.json files (master role). " +
                  $"Defaults to {SubmitProtocol.DefaultSubmitFolder}."
};

var endpointJobsOption = new Option<string?>("--endpoint-jobs", [])
{
    Description = "Endpoint AegisSyncJobs folder (master role, used when submit request omits it)."
};

var jobsRootOption = new Option<string?>("--jobs-root", [])
{
    Description = $"Master job root (master role). Defaults to {FileSystemJobStore.DefaultRoot}."
};

var jobsFolderOption = new Option<string?>("--jobs", [])
{
    Description = "Endpoint AegisSyncJobs folder to drain (endpoint role)."
};

var allowlistOption = new Option<string[]?>("--allowlist", [])
{
    Description = "One or more allowed destination roots (endpoint role).",
    Arity = ArgumentArity.ZeroOrMore,
    AllowMultipleArgumentsPerToken = true
};

var consoleOption = new Option<bool>("--console", [])
{
    Description = "Run as a console host. Accepted for Phase 6; this is the default behaviour."
};

var httpPortOption = new Option<int?>("--http-port", [])
{
    Description = "Phase 8: master role only. Bind the loopback HTTP control channel to this port. If omitted, no HTTP server is started."
};

var rootCommand = new RootCommand("AegisSync Service Host");
rootCommand.Add(roleOption);
rootCommand.Add(submitFolderOption);
rootCommand.Add(endpointJobsOption);
rootCommand.Add(jobsRootOption);
rootCommand.Add(jobsFolderOption);
rootCommand.Add(allowlistOption);
rootCommand.Add(consoleOption);
rootCommand.Add(httpPortOption);

rootCommand.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    var role = pr.GetRequiredValue(roleOption).Trim().ToLowerInvariant();

    return role switch
    {
        "master" => await RunMasterAsync(
            submitFolder: pr.GetValue(submitFolderOption) ?? SubmitProtocol.DefaultSubmitFolder,
            defaultEndpointJobs: pr.GetValue(endpointJobsOption) ?? "",
            jobsRoot: pr.GetValue(jobsRootOption) ?? FileSystemJobStore.DefaultRoot,
            httpPort: pr.GetValue(httpPortOption),
            ct),

        "endpoint" => await RunEndpointAsync(
            jobsFolder: pr.GetValue(jobsFolderOption),
            allowlistRoots: pr.GetValue(allowlistOption),
            ct),

        _ => ReportUnknownRole(role)
    };
});

return await rootCommand.Parse(args).InvokeAsync();

// ── master host ──────────────────────────────────────────────────────────────

static async Task<int> RunMasterAsync(
    string submitFolder,
    string defaultEndpointJobs,
    string jobsRoot,
    int? httpPort,
    CancellationToken ct)
{
    try
    {
        submitFolder = DirectoryPathInput.Normalize(submitFolder);
        jobsRoot = DirectoryPathInput.Normalize(jobsRoot);
        if (!string.IsNullOrWhiteSpace(defaultEndpointJobs))
            defaultEndpointJobs = DirectoryPathInput.Normalize(defaultEndpointJobs);
    }
    catch (ArgumentException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }

    var clock = new SystemClock();
    var fs = new SystemFileSystem();
    var jobStore = new FileSystemJobStore(jobsRoot, clock);
    var planReader = new JsonSyncPlanReader();
    var markerWriter = new JsonReadyMarkerWriter();
    var endpointResultReader = new JsonEndpointResultReader();
    var abandonedReader = new JsonAbandonedRecordReader();
    var stagingService = new MasterStagingService(fs, markerWriter, clock);
    var pauseController = new InMemoryJobPauseController();
    var innerExecutor = new StagedTransferExecutor(
        fs, stagingService, endpointResultReader, clock,
        new StagedTransferExecutorOptions { PerActionTimeout = TimeSpan.FromHours(2) },
        pauseController);
    var executor = new ResumableStagedExecutor(innerExecutor, clock);
    var reportBuilder = new ReportBuilder(clock);
    var mdWriter = new MarkdownReportWriter();
    var jsonWriter = new JsonReportWriter();
    var processor = new MasterPlanSubmissionService(
        jobStore, planReader, executor, reportBuilder, mdWriter, jsonWriter);
    var reconciliation = new MasterJobReconciliationService(endpointResultReader, abandonedReader, clock);
    var recoveryService = new MasterJobRecoveryService(
        jobStore, executor, reconciliation, reportBuilder, mdWriter, jsonWriter);

    var options = new MasterServiceOptions
    {
        SubmitFolder = submitFolder,
        EndpointJobsFolder = defaultEndpointJobs,
        JobsRoot = jobsRoot
    };
    var submitQueue = new FileSubmitQueue(submitFolder);

    var builder = WebApplication.CreateBuilder();
    // Loopback bind only when an HTTP port is provided; otherwise no Kestrel binding at all.
    if (httpPort.HasValue)
    {
        builder.WebHost.ConfigureKestrel(o => o.ListenLocalhost(httpPort.Value));
    }
    else
    {
        // Suppress the auto-bound default URLs so we don't accidentally open a port.
        builder.WebHost.UseUrls();
    }

    builder.Services.AddSingleton<IClock>(clock);
    builder.Services.AddSingleton<IJobStore>(jobStore);
    builder.Services.AddSingleton<ISyncPlanReader>(planReader);
    builder.Services.AddSingleton<IJobPauseController>(pauseController);
    builder.Services.AddSingleton(options);
    builder.Services.AddSingleton(submitQueue);
    builder.Services.AddSingleton(processor);
    builder.Services.AddSingleton(recoveryService);
    builder.Services.AddHostedService<MasterHostedService>();

    var app = builder.Build();
    if (httpPort.HasValue)
    {
        MasterHttpEndpoints.MapAll(app);
        Console.WriteLine($"[master] HTTP control channel: http://127.0.0.1:{httpPort.Value}");
    }

    await app.RunAsync(ct);
    return 0;
}

// ── endpoint host ─────────────────────────────────────────────────────────────

static async Task<int> RunEndpointAsync(string? jobsFolder, string[]? allowlistRoots, CancellationToken ct)
{
    if (string.IsNullOrWhiteSpace(jobsFolder))
    {
        Console.Error.WriteLine("--jobs is required for the endpoint role.");
        return 1;
    }

    var roots = allowlistRoots ?? [];
    if (roots.Length == 0)
    {
        Console.Error.WriteLine("--allowlist requires at least one root for the endpoint role.");
        return 1;
    }

    try
    {
        jobsFolder = DirectoryPathInput.Normalize(jobsFolder);
        for (var i = 0; i < roots.Length; i++)
            roots[i] = DirectoryPathInput.Normalize(roots[i]);
    }
    catch (ArgumentException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }

    var clock = new SystemClock();
    var fs = new SystemFileSystem();
    var hashCalculator = new StreamingSha256HashCalculator();
    var markerReader = new JsonReadyMarkerReader();
    var endpointResultWriter = new JsonEndpointResultWriter();
    var claimEventLog = new JsonlEndpointClaimEventLog();
    var registry = new InMemoryEndpointOperationRegistry();
    var abandonedWriter = new JsonAbandonedRecordWriter();
    var endpointService = new EndpointService(
        fs, hashCalculator, markerReader, endpointResultWriter, claimEventLog, registry, clock);
    var recoveryService = new EndpointRecoveryService(
        fs, markerReader, claimEventLog, abandonedWriter, registry, clock);
    var runner = new EndpointRunner(endpointService);

    var options = new EndpointServiceOptions
    {
        JobsFolder = jobsFolder,
        AllowlistRoots = roots
    };

    var builder = new HostApplicationBuilder();
    builder.Services.AddSingleton(options);
    builder.Services.AddSingleton(runner);
    builder.Services.AddSingleton(recoveryService);
    builder.Services.AddHostedService<EndpointHostedService>();

    using var host = builder.Build();
    await host.RunAsync(ct);
    return 0;
}

// ── helpers ───────────────────────────────────────────────────────────────────

static int ReportUnknownRole(string role)
{
    Console.Error.WriteLine($"Unknown role '{role}'. Supported roles: master, endpoint.");
    return 1;
}
