// AegisSync Service Host — orchestrator or endpoint role.
//
// Usage:
//   AegisSync.Service [--config <path>] --role orchestrator --pairing-key <key> [--submit-folder <path>] [--endpoint-jobs <path>] [--endpoint-job-root <endpointId=path> ...] [--http-port <port>]
//   AegisSync.Service [--config <path>] --role master       --pairing-key <key> [--submit-folder <path>] [--endpoint-jobs <path>] [--http-port <port>]
//   AegisSync.Service [--config <path>] --role endpoint     --pairing-key <key> --jobs <folder> [--allowlist <root> ...]

var roleOption = new Option<string>("--role", [])
{
    Description = "Service role: 'orchestrator', 'master', or 'endpoint'.",
    Required = false
};

var configOption = new Option<string?>("--config", [])
{
    Description = $"Optional JSON service configuration file. Defaults to {ServiceHostConfig.DefaultPath} when present."
};

var submitFolderOption = new Option<string?>("--submit-folder", [])
{
    Description = $"Folder to watch for *.submit.json files (orchestrator/master role). " +
                  $"Defaults to {SubmitProtocol.DefaultSubmitFolder}."
};

var endpointJobsOption = new Option<string?>("--endpoint-jobs", [])
{
    Description = "Endpoint AegisSyncJobs folder (orchestrator/master role, used when submit request omits it)."
};

var endpointJobRootOption = new Option<string[]?>("--endpoint-job-root", [])
{
    Description = "Endpoint job-root mapping (orchestrator/master role). Repeat as endpointId=path.",
    Arity = ArgumentArity.ZeroOrMore,
    AllowMultipleArgumentsPerToken = false
};

var jobsRootOption = new Option<string?>("--jobs-root", [])
{
    Description = $"Orchestrator job root (master compatibility role). Defaults to {FileSystemJobStore.DefaultRoot}."
};

var jobsFolderOption = new Option<string?>("--jobs", [])
{
    Description = "Endpoint AegisSyncJobs folder to drain (endpoint role)."
};

var allowlistOption = new Option<string[]?>("--allowlist", [])
{
    Description = "Optional restricted-mode destination roots (endpoint role).",
    Arity = ArgumentArity.ZeroOrMore,
    AllowMultipleArgumentsPerToken = true
};

var pairingKeyOption = new Option<string?>("--pairing-key", [])
{
    Description = "Shared trusted-pair key used to sign/verify ready markers. Prefix with 'base64:' for base64 input."
};

var masterIdOption = new Option<string?>("--master-id", [])
{
    Description = "Trusted master id for marker signatures. Defaults to 'master'."
};

var endpointIdOption = new Option<string?>("--endpoint-id", [])
{
    Description = "Endpoint id for marker signatures. Defaults to 'endpoint'."
};

var keyIdOption = new Option<string?>("--key-id", [])
{
    Description = "Pairing key id for marker signatures. Defaults to 'default'."
};

var consoleOption = new Option<bool>("--console", [])
{
    Description = "Run as a console host. Accepted for Phase 6; this is the default behaviour."
};

var httpPortOption = new Option<int?>("--http-port", [])
{
    Description = "Phase 8: orchestrator/master role only. Bind the loopback HTTP control channel to this port. If omitted, no HTTP server is started."
};

var profilesFolderOption = new Option<string?>("--profiles-folder", [])
{
    Description = "Phase 8.1: orchestrator/master role only. Folder containing *.profile.json files the UI can list / read / write via /profiles. Empty disables the /profiles endpoints."
};

var scratchFolderOption = new Option<string?>("--scratch-folder", [])
{
    Description = "Phase 8.1: orchestrator/master role only. Folder where /scan and /plan write manifests and plan files. Defaults to <jobs-root>/WizardScratch."
};

var rootCommand = new RootCommand("AegisSync Service Host");
rootCommand.Add(roleOption);
rootCommand.Add(configOption);
rootCommand.Add(submitFolderOption);
rootCommand.Add(endpointJobsOption);
rootCommand.Add(endpointJobRootOption);
rootCommand.Add(jobsRootOption);
rootCommand.Add(jobsFolderOption);
rootCommand.Add(allowlistOption);
rootCommand.Add(pairingKeyOption);
rootCommand.Add(masterIdOption);
rootCommand.Add(endpointIdOption);
rootCommand.Add(keyIdOption);
rootCommand.Add(consoleOption);
rootCommand.Add(httpPortOption);
rootCommand.Add(profilesFolderOption);
rootCommand.Add(scratchFolderOption);

rootCommand.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    ServiceHostConfig? config;
    var configPath = pr.GetValue(configOption) ?? ServiceHostConfig.DefaultPath;
    try
    {
        config = ServiceHostConfig.LoadIfExists(configPath);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Could not read service configuration: {ex.Message}");
        return 1;
    }

    var roleValue = pr.GetValue(roleOption) ?? config?.Role;
    if (string.IsNullOrWhiteSpace(roleValue))
    {
        Console.Error.WriteLine("--role is required unless a service configuration file supplies role.");
        return 1;
    }

    var role = roleValue.Trim().ToLowerInvariant();

    return role switch
    {
        "orchestrator" or "master" => await RunMasterAsync(
            submitFolder: pr.GetValue(submitFolderOption) ?? config?.SubmitFolder ?? SubmitProtocol.DefaultSubmitFolder,
            defaultEndpointJobs: pr.GetValue(endpointJobsOption) ?? config?.EndpointJobs ?? "",
            endpointJobRootAssignments: pr.GetValue(endpointJobRootOption),
            configuredEndpointJobRoots: config?.EndpointJobRoots,
            jobsRoot: pr.GetValue(jobsRootOption) ?? config?.JobsRoot ?? FileSystemJobStore.DefaultRoot,
            httpPort: pr.GetValue(httpPortOption) ?? config?.HttpPort,
            profilesFolder: pr.GetValue(profilesFolderOption) ?? config?.ProfilesFolder ?? "",
            scratchFolder: pr.GetValue(scratchFolderOption) ?? config?.ScratchFolder ?? "",
            pairingKey: pr.GetValue(pairingKeyOption) ?? config?.PairingKey,
            masterId: pr.GetValue(masterIdOption) ?? config?.MasterId ?? "master",
            endpointId: pr.GetValue(endpointIdOption) ?? config?.EndpointId ?? "endpoint",
            keyId: pr.GetValue(keyIdOption) ?? config?.KeyId ?? "default",
            runtimeConfiguration: new RuntimeConfigurationDto
            {
                PlanSafety = config?.PlanSafety ?? new PlanSafetyGuardOptions(),
                DestinationSpace = config?.DestinationSpace ?? new DestinationSpaceSchedulerOptions()
            },
            serviceConfigPath: configPath,
            serviceCommandLine: BuildSanitizedCommandLine(),
            ct),

        "endpoint" => await RunEndpointAsync(
            jobsFolder: pr.GetValue(jobsFolderOption) ?? config?.Jobs,
            allowlistRoots: UseConfiguredAllowlist(pr.GetValue(allowlistOption), config),
            pairingKey: pr.GetValue(pairingKeyOption) ?? config?.PairingKey,
            masterId: pr.GetValue(masterIdOption) ?? config?.MasterId ?? "master",
            endpointId: pr.GetValue(endpointIdOption) ?? config?.EndpointId ?? "endpoint",
            keyId: pr.GetValue(keyIdOption) ?? config?.KeyId ?? "default",
            ct),

        _ => ReportUnknownRole(role)
    };
});

return await rootCommand.Parse(args).InvokeAsync();

// ── orchestrator/master host ─────────────────────────────────────────────────

static async Task<int> RunMasterAsync(
    string submitFolder,
    string defaultEndpointJobs,
    string[]? endpointJobRootAssignments,
    IReadOnlyDictionary<string, string>? configuredEndpointJobRoots,
    string jobsRoot,
    int? httpPort,
    string profilesFolder,
    string scratchFolder,
    string? pairingKey,
    string masterId,
    string endpointId,
    string keyId,
    RuntimeConfigurationDto runtimeConfiguration,
    string serviceConfigPath,
    string serviceCommandLine,
    CancellationToken ct)
{
    EndpointJobRootMap endpointJobRoots;
    try
    {
        submitFolder = DirectoryPathInput.Normalize(submitFolder);
        jobsRoot = DirectoryPathInput.Normalize(jobsRoot);
        if (!string.IsNullOrWhiteSpace(defaultEndpointJobs))
            defaultEndpointJobs = DirectoryPathInput.Normalize(defaultEndpointJobs);
        endpointJobRoots = SelectEndpointJobRootMap(endpointJobRootAssignments, configuredEndpointJobRoots)
            .NormalizePaths(DirectoryPathInput.Normalize);
        if (!string.IsNullOrWhiteSpace(profilesFolder))
            profilesFolder = DirectoryPathInput.Normalize(profilesFolder);
        if (!string.IsNullOrWhiteSpace(scratchFolder))
            scratchFolder = DirectoryPathInput.Normalize(scratchFolder);
    }
    catch (ArgumentException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }
    if (string.IsNullOrWhiteSpace(pairingKey))
    {
        Console.Error.WriteLine("--pairing-key is required for the orchestrator/master role so ready markers can be signed.");
        return 1;
    }

    var endpointExecutorOptions = new EndpointCoordinatedStagedExecutorOptions();
    var endpointSymmetricExecutionActive =
        HasEndpointJobRoot(endpointJobRoots, endpointExecutorOptions.SourceEndpointId) &&
        HasEndpointJobRoot(endpointJobRoots, endpointExecutorOptions.DestinationEndpointId);
    if (!endpointSymmetricExecutionActive && string.IsNullOrWhiteSpace(defaultEndpointJobs))
    {
        Console.Error.WriteLine(
            "Endpoint execution is not configured. Provide --endpoint-job-root firebird=<path> " +
            "and --endpoint-job-root aegis=<path> for endpoint-symmetric execution, or provide " +
            "--endpoint-jobs <path> for compatibility staged execution.");
        return 1;
    }

    if (endpointSymmetricExecutionActive && string.IsNullOrWhiteSpace(defaultEndpointJobs))
    {
        // Legacy submission/recovery APIs still accept one endpoint-jobs folder. The
        // endpoint-coordinated executor routes through EndpointJobRoots and ignores this
        // value, so use the destination root as a stable compatibility placeholder.
        defaultEndpointJobs = endpointJobRoots.GetRequired(endpointExecutorOptions.DestinationEndpointId);
    }

    RuntimeConfigurationStore runtimeConfigurationStore;
    try
    {
        runtimeConfigurationStore = new RuntimeConfigurationStore(serviceConfigPath, runtimeConfiguration);
    }
    catch (ArgumentOutOfRangeException ex)
    {
        Console.Error.WriteLine($"Invalid service configuration: {ex.ParamName}: {ex.Message}");
        return 1;
    }
    catch (ArgumentException ex)
    {
        Console.Error.WriteLine($"Invalid service configuration: {ex.Message}");
        return 1;
    }

    var clock = new SystemClock();
    var fs = new SystemFileSystem();
    var jobStore = new FileSystemJobStore(jobsRoot, clock);
    var jobGroupStore = new FileSystemJobGroupStore(jobsRoot, clock);
    var planReader = new JsonSyncPlanReader();
    var planWriter = new JsonSyncPlanWriter();
    var manifestReader = new JsonlManifestReader();
    var manifestWriter = new JsonlManifestWriter();
    var profileRepo = new JsonProfileRepository();
    var hashCalculator = new StreamingSha256HashCalculator();
    var fileSystemReader = new FileSystemReader();
    var scanService = new ScanService(fileSystemReader, hashCalculator, manifestWriter, clock);
    var destinationSpaceScheduler = new DestinationSpaceScheduler(fs, runtimeConfigurationStore);
    var preflightService = new PreflightService(fs, destinationSpaceScheduler);
    var markerWriter = new JsonReadyMarkerWriter();
    var markerTrust = CreateMarkerTrust(pairingKey, masterId, endpointId, keyId);
    var endpointResultReader = new JsonEndpointResultReader();
    var claimEventLog = new JsonlEndpointClaimEventLog();
    var abandonedReader = new JsonAbandonedRecordReader();
    var pauseController = new InMemoryJobPauseController();
    IStagedPlanExecutor innerExecutor;
    if (endpointSymmetricExecutionActive)
    {
        var endpointWorkClient = new FileEndpointExecutionWorkClient(
            endpointJobRoots,
            new JsonEndpointWorkArtifactStore(),
            new HmacEndpointWorkTrustService(
                masterId,
                endpointExecutorOptions.SourceEndpointId.Value,
                keyId,
                pairingKey),
            clock,
            OrchestratorIdentity.Parse(masterId));
        innerExecutor = new EndpointCoordinatedStagedExecutor(
            endpointWorkClient,
            clock,
            endpointExecutorOptions,
            pauseController);
    }
    else
    {
        var stagingService = new MasterStagingService(fs, markerWriter, clock, markerTrust);
        innerExecutor = new StagedTransferExecutor(
            fs, stagingService, endpointResultReader, clock,
            new StagedTransferExecutorOptions { PerActionTimeout = TimeSpan.FromHours(2) },
            pauseController,
            claimEventLog);
    }
    var executor = new ResumableStagedExecutor(innerExecutor, clock);
    var reportBuilder = new ReportBuilder(clock);
    var mdWriter = new MarkdownReportWriter();
    var jsonWriter = new JsonReportWriter();
    var deepVerificationService = new DeepVerificationService(fileSystemReader, hashCalculator, clock);
    var deepVerificationReportStore = new FileSystemDeepVerificationReportStore();
    var planSafetyGuard = new SuspiciousBatchPlanSafetyGuard(runtimeConfigurationStore);
    var processor = new MasterPlanSubmissionService(
        jobStore, planReader, executor, reportBuilder, mdWriter, jsonWriter,
        destinationSpaceScheduler, planSafetyGuard);
    var reconciliation = new OrchestratorJobReconciliationService(endpointResultReader, abandonedReader, clock);
    var recoveryService = new OrchestratorJobRecoveryService(
        jobStore, executor, reconciliation, clock, reportBuilder, mdWriter, jsonWriter);

    var options = new MasterServiceOptions
    {
        SubmitFolder = submitFolder,
        EndpointJobsFolder = defaultEndpointJobs,
        EndpointJobRoots = endpointJobRoots,
        EndpointSymmetricExecutionActive = endpointSymmetricExecutionActive,
        JobsRoot = jobsRoot,
        ServiceConfigPath = serviceConfigPath,
        ServiceCommandLine = serviceCommandLine,
        MasterHttpUrl = httpPort.HasValue ? $"http://127.0.0.1:{httpPort.Value}" : "",
        ProfilesFolder = profilesFolder,
        ScratchFolder = scratchFolder,
        ReadyMarkerSigningEnabled = true,
        MasterId = masterId,
        EndpointId = endpointId,
        KeyId = keyId
    };
    var wizardWorkspace = new WizardWorkspaceOptions(
        JobsRoot: jobsRoot,
        ScratchFolder: scratchFolder,
        EndpointJobsFolder: defaultEndpointJobs,
        ProfilesFolder: profilesFolder,
        DeepVerificationRoot: Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "AegisSync",
            "DeepVerification"));
    FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
        wizardWorkspace.ResolveScratchFolder(),
        SetupDataResetTargetKind.WizardScratch,
        "Wizard scratch workspace.",
        clock.UtcNow);
    if (!string.IsNullOrWhiteSpace(defaultEndpointJobs))
    {
        FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
            defaultEndpointJobs,
            SetupDataResetTargetKind.EndpointJobsRoot,
            "Endpoint job exchange root.",
            clock.UtcNow);
    }
    foreach (var root in endpointJobRoots.RootsByEndpointId.Values
        .Where(r => !string.IsNullOrWhiteSpace(r))
        .Distinct(StringComparer.OrdinalIgnoreCase))
    {
        FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
            root,
            SetupDataResetTargetKind.EndpointJobsRoot,
            "Endpoint job exchange root.",
            clock.UtcNow);
    }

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
    builder.Services.AddSingleton<IJobGroupStore>(jobGroupStore);
    builder.Services.AddSingleton<IFileSystem>(fs);
    builder.Services.AddSingleton<ISyncPlanReader>(planReader);
    builder.Services.AddSingleton<ISyncPlanWriter>(planWriter);
    builder.Services.AddSingleton<IManifestReader>(manifestReader);
    builder.Services.AddSingleton<IManifestWriter>(manifestWriter);
    builder.Services.AddSingleton<IProfileRepository>(profileRepo);
    builder.Services.AddSingleton<IJobPauseController>(pauseController);
    builder.Services.AddSingleton(scanService);
    builder.Services.AddSingleton<IEndpointPreparationWorker, LocalEndpointPreparationWorker>();
    builder.Services.AddSingleton<IEndpointRunPreparationWorker, LocalEndpointRunPreparationWorker>();
    builder.Services.AddSingleton(preflightService);
    builder.Services.AddSingleton(deepVerificationService);
    builder.Services.AddSingleton<IDeepVerificationMarkdownReportWriter>(mdWriter);
    builder.Services.AddSingleton<IDeepVerificationJsonReportWriter>(jsonWriter);
    builder.Services.AddSingleton<IDeepVerificationReportStore>(deepVerificationReportStore);
    builder.Services.AddSingleton<IPlanSafetyGuard>(planSafetyGuard);
    builder.Services.AddSingleton(destinationSpaceScheduler);
    builder.Services.AddSingleton(runtimeConfigurationStore);
    builder.Services.AddSingleton<ISetupDataCleaner, FileSystemSetupDataCleaner>();
    builder.Services.AddSingleton(options);
    builder.Services.AddSingleton(new OrchestratorServiceOptions());
    builder.Services.AddSingleton(wizardWorkspace);
    builder.Services.AddSingleton<IEndpointManifestImporter, EndpointManifestImporter>();
    builder.Services.AddSingleton<RunPreparationDirector>();
    builder.Services.AddSingleton<IWizardTaskStore>(_ => new FileSystemWizardTaskStore(wizardWorkspace.TasksRoot));
    builder.Services.AddSingleton<WizardEngineService>();
    builder.Services.AddSingleton<WizardTaskService>();
    builder.Services.AddSingleton<SetupDataResetService>();
    builder.Services.AddSingleton<ISubmitPlanReferenceReader>(submitQueue);
    builder.Services.AddSingleton(submitQueue);
    builder.Services.AddSingleton(processor);
    builder.Services.AddSingleton(recoveryService);
    builder.Services.AddSingleton<MasterHostedService>();
    builder.Services.AddHostedService<OrchestratorHostedService>();
    builder.Services.AddHostedService<WizardTaskHostedService>();

    var app = builder.Build();
    if (httpPort.HasValue)
    {
        MasterHttpEndpoints.MapAll(app);
        MasterEngineEndpoints.MapAll(app);
        MasterSetupEndpoints.MapAll(app);
        MasterConfigurationEndpoints.MapAll(app);
        Console.WriteLine($"[master] HTTP control channel: http://127.0.0.1:{httpPort.Value}");
        if (!string.IsNullOrWhiteSpace(profilesFolder))
            Console.WriteLine($"[master] Profiles folder:       {profilesFolder}");
        Console.WriteLine($"[master] Wizard scratch folder: " +
            (string.IsNullOrWhiteSpace(scratchFolder) ? Path.Combine(jobsRoot, "WizardScratch") : scratchFolder));
    }

    await app.RunAsync(ct);
    return 0;
}

// ── endpoint host ─────────────────────────────────────────────────────────────

static async Task<int> RunEndpointAsync(
    string? jobsFolder,
    string[]? allowlistRoots,
    string? pairingKey,
    string masterId,
    string endpointId,
    string keyId,
    CancellationToken ct)
{
    if (string.IsNullOrWhiteSpace(jobsFolder))
    {
        Console.Error.WriteLine("--jobs is required for the endpoint role.");
        return 1;
    }
    if (string.IsNullOrWhiteSpace(pairingKey))
    {
        Console.Error.WriteLine("--pairing-key is required for the endpoint role so ready markers can be verified.");
        return 1;
    }

    var roots = allowlistRoots ?? [];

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
    FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
        jobsFolder,
        SetupDataResetTargetKind.EndpointJobsRoot,
        "Endpoint job exchange root.",
        clock.UtcNow);
    var hashCalculator = new StreamingSha256HashCalculator();
    var markerReader = new JsonReadyMarkerReader();
    var markerTrust = CreateMarkerTrust(pairingKey, masterId, endpointId, keyId);
    var endpointWorkTrust = new HmacEndpointWorkTrustService(masterId, endpointId, keyId, pairingKey);
    var endpointResultWriter = new JsonEndpointResultWriter();
    var endpointWorkArtifactStore = new JsonEndpointWorkArtifactStore();
    var claimEventLog = new JsonlEndpointClaimEventLog();
    var registry = new InMemoryEndpointOperationRegistry();
    var abandonedWriter = new JsonAbandonedRecordWriter();
    var endpointService = new EndpointService(
        fs, hashCalculator, markerReader, endpointResultWriter, claimEventLog, registry, clock, markerTrust);
    var endpointWorkService = new EndpointWorkService(
        fs, hashCalculator, endpointWorkArtifactStore, endpointWorkTrust, clock);
    var recoveryService = new EndpointRecoveryService(
        fs, markerReader, claimEventLog, endpointResultWriter, hashCalculator, abandonedWriter, registry, clock,
        markerTrust);
    var endpointWorkRecoveryService = new EndpointWorkRecoveryService(fs, endpointWorkArtifactStore, clock);
    var runner = new EndpointRunner(endpointService);
    var workRunner = new EndpointWorkRunner(endpointWorkService);

    var options = new EndpointServiceOptions
    {
        JobsFolder = jobsFolder,
        EndpointId = endpointId,
        AllowlistRoots = roots
    };

    var builder = new HostApplicationBuilder();
    builder.Services.AddSingleton(options);
    builder.Services.AddSingleton(runner);
    builder.Services.AddSingleton(workRunner);
    builder.Services.AddSingleton(recoveryService);
    builder.Services.AddSingleton(endpointWorkRecoveryService);
    builder.Services.AddHostedService<EndpointHostedService>();

    using var host = builder.Build();
    await host.RunAsync(ct);
    return 0;
}

// ── helpers ───────────────────────────────────────────────────────────────────

static int ReportUnknownRole(string role)
{
    Console.Error.WriteLine($"Unknown role '{role}'. Supported roles: orchestrator, master, endpoint.");
    return 1;
}

static string[]? UseConfiguredAllowlist(string[]? commandLineRoots, ServiceHostConfig? config) =>
    commandLineRoots is { Length: > 0 } ? commandLineRoots : config?.Allowlist;

static EndpointJobRootMap SelectEndpointJobRootMap(
    string[]? commandLineAssignments,
    IReadOnlyDictionary<string, string>? configuredEndpointJobRoots) =>
    commandLineAssignments is { Length: > 0 }
        ? EndpointJobRootMap.FromAssignments(commandLineAssignments)
        : EndpointJobRootMap.FromDictionary(configuredEndpointJobRoots);

static bool HasEndpointJobRoot(EndpointJobRootMap map, EndpointIdentity endpointId) =>
    map.RootsByEndpointId.ContainsKey(endpointId.Value);

static IReadyMarkerTrustService CreateMarkerTrust(
    string pairingKey,
    string masterId,
    string endpointId,
    string keyId)
{
    return new HmacReadyMarkerTrustService(masterId, endpointId, keyId, pairingKey);
}

static string BuildSanitizedCommandLine()
{
    var args = Environment.GetCommandLineArgs();
    for (var i = 0; i < args.Length; i++)
    {
        if (args[i].StartsWith("--pairing-key=", StringComparison.OrdinalIgnoreCase))
        {
            args[i] = "--pairing-key=<redacted>";
            continue;
        }

        if (string.Equals(args[i], "--pairing-key", StringComparison.OrdinalIgnoreCase) &&
            i + 1 < args.Length)
        {
            args[i + 1] = "<redacted>";
            i++;
        }
    }

    return string.Join(" ", args.Select(FormatCommandLineArgument));
}

static string FormatCommandLineArgument(string value)
{
    if (value.Length == 0)
        return "\"\"";

    var escaped = value.Replace("\"", "\\\"", StringComparison.Ordinal);
    return escaped.Any(char.IsWhiteSpace) ? $"\"{escaped}\"" : escaped;
}

public sealed class ServiceHostConfig
{
    public static string DefaultPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "AegisSync", "Config", "service.json");

    public string? Role { get; init; }
    public string? SubmitFolder { get; init; }
    public string? EndpointJobs { get; init; }
    public Dictionary<string, string>? EndpointJobRoots { get; init; }
    public string? JobsRoot { get; init; }
    public string? Jobs { get; init; }
    public string[]? Allowlist { get; init; }
    public string? PairingKey { get; init; }
    public string? MasterId { get; init; }
    public string? EndpointId { get; init; }
    public string? KeyId { get; init; }
    public int? HttpPort { get; init; }
    public string? ProfilesFolder { get; init; }
    public string? ScratchFolder { get; init; }
    public PlanSafetyGuardOptions? PlanSafety { get; init; }
    public DestinationSpaceSchedulerOptions? DestinationSpace { get; init; }

    public static ServiceHostConfig? LoadIfExists(string path)
    {
        if (!File.Exists(path))
            return null;

        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<ServiceHostConfig>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });
    }
}
