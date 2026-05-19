// AegisSync Service Host — master or endpoint role.
//
// Usage:
//   AegisSync.Service --role master   [--submit-folder <path>] [--endpoint-jobs <path>]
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

var rootCommand = new RootCommand("AegisSync Service Host");
rootCommand.Add(roleOption);
rootCommand.Add(submitFolderOption);
rootCommand.Add(endpointJobsOption);
rootCommand.Add(jobsFolderOption);
rootCommand.Add(allowlistOption);

rootCommand.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    var role = pr.GetRequiredValue(roleOption).Trim().ToLowerInvariant();

    return role switch
    {
        "master" => await RunMasterAsync(
            submitFolder: pr.GetValue(submitFolderOption) ?? SubmitProtocol.DefaultSubmitFolder,
            defaultEndpointJobs: pr.GetValue(endpointJobsOption) ?? "",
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

static async Task<int> RunMasterAsync(string submitFolder, string defaultEndpointJobs, CancellationToken ct)
{
    var clock = new SystemClock();
    var fs = new SystemFileSystem();
    var jobStore = new FileSystemJobStore(FileSystemJobStore.DefaultRoot, clock);
    var planReader = new JsonSyncPlanReader();
    var markerWriter = new JsonReadyMarkerWriter();
    var endpointResultReader = new JsonEndpointResultReader();
    var stagingService = new MasterStagingService(fs, markerWriter, clock);
    var executor = new StagedTransferExecutor(
        fs, stagingService, endpointResultReader, clock,
        new StagedTransferExecutorOptions { PerActionTimeout = TimeSpan.FromHours(2) });
    var reportBuilder = new ReportBuilder(clock);
    var mdWriter = new MarkdownReportWriter();
    var jsonWriter = new JsonReportWriter();

    var options = new MasterServiceOptions
    {
        SubmitFolder = submitFolder,
        EndpointJobsFolder = defaultEndpointJobs
    };

    var builder = new HostApplicationBuilder();
    builder.Services.AddSingleton(options);
    builder.Services.AddSingleton<IJobStore>(jobStore);
    builder.Services.AddSingleton<ISyncPlanReader>(planReader);
    builder.Services.AddSingleton(executor);
    builder.Services.AddSingleton(reportBuilder);
    builder.Services.AddSingleton<IMarkdownReportWriter>(mdWriter);
    builder.Services.AddSingleton<IJsonReportWriter>(jsonWriter);
    builder.Services.AddHostedService<MasterHostedService>();

    using var host = builder.Build();
    await host.RunAsync(ct);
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

    var clock = new SystemClock();
    var fs = new SystemFileSystem();
    var hashCalculator = new StreamingSha256HashCalculator();
    var markerReader = new JsonReadyMarkerReader();
    var endpointResultWriter = new JsonEndpointResultWriter();
    var endpointService = new EndpointService(fs, hashCalculator, markerReader, endpointResultWriter, clock);
    var runner = new EndpointRunner(endpointService);

    var options = new EndpointServiceOptions
    {
        JobsFolder = jobsFolder,
        AllowlistRoots = roots
    };

    var builder = new HostApplicationBuilder();
    builder.Services.AddSingleton(options);
    builder.Services.AddSingleton(runner);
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
