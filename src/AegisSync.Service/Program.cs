// AegisSync Service Host — orchestrator or endpoint role.
//
// Usage:
//   AegisSync.Service [--config <path>] --role orchestrator --pairing-key <key> [--submit-folder <path>] [--endpoint-job-root <endpointId=path> ...] [--http-port <port>]
//   AegisSync.Service [--config <path>] --role endpoint     --pairing-key <key> --jobs <folder> [--allowlist <root> ...]
//   AegisSync.Service [--config <path>] --role endpoint     --pairing-key <key> --endpoint-job-root <endpointId=path> ... [--allowlist <root> ...]

var roleOption = new Option<string>("--role", [])
{
    Description = "Service role: 'orchestrator' or 'endpoint'.",
    Required = false
};

var configOption = new Option<string?>("--config", [])
{
    Description = $"Optional JSON service configuration file. Defaults to {ServiceHostConfig.DefaultPath} when present."
};

var submitFolderOption = new Option<string?>("--submit-folder", [])
{
    Description = $"Folder to watch for *.submit.json files (orchestrator role). " +
                  $"Defaults to {SubmitProtocol.DefaultSubmitFolder}."
};

var endpointJobRootOption = new Option<string[]?>("--endpoint-job-root", [])
{
    Description = "Endpoint job-root mapping. Repeat as endpointId=path for orchestrator routing or local endpoint-pair hosting.",
    Arity = ArgumentArity.ZeroOrMore,
    AllowMultipleArgumentsPerToken = false
};

var jobsRootOption = new Option<string?>("--jobs-root", [])
{
    Description = $"Orchestrator job root. Defaults to {FileSystemJobStore.DefaultRoot}."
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
    Description = "Shared trusted-pair key used to sign/verify endpoint work. Prefix with 'base64:' for base64 input."
};

var orchestratorIdOption = new Option<string?>("--orchestrator-id", [])
{
    Description = "Trusted orchestrator id for endpoint-work signatures. Defaults to 'orchestrator'."
};

var endpointIdOption = new Option<string?>("--endpoint-id", [])
{
    Description = "Endpoint id for endpoint-work signatures. Defaults to 'endpoint'."
};

var keyIdOption = new Option<string?>("--key-id", [])
{
    Description = "Pairing key id for endpoint-work signatures. Defaults to 'default'."
};

var consoleOption = new Option<bool>("--console", [])
{
    Description = "Run as a console host. This is the default behaviour."
};

var httpPortOption = new Option<int?>("--http-port", [])
{
    Description = "Orchestrator role only. Select the local Windows control pipe by number."
};

var operatorGroupOption = new Option<string?>("--operator-group", [])
{
    Description = "Windows group or SID entitled to use the Orchestrator on a shared workstation."
};

var profilesFolderOption = new Option<string?>("--profiles-folder", [])
{
    Description = "Orchestrator role only. Folder containing *.profile.json files the UI can list / read / write via /profiles. Empty disables the /profiles endpoints."
};

var scratchFolderOption = new Option<string?>("--scratch-folder", [])
{
    Description = "Orchestrator role only. Folder where run preparation imports endpoint manifests and writes plan files. Defaults to <jobs-root>/WizardScratch."
};

var destinationStagingRootOption = new Option<string?>("--destination-staging-root", [])
{
    Description = "Optional destination-volume staging root. Must be on the same volume as each destination path."
};

var rootCommand = new RootCommand("AegisSync Service Host");
rootCommand.Add(roleOption);
rootCommand.Add(configOption);
rootCommand.Add(submitFolderOption);
rootCommand.Add(endpointJobRootOption);
rootCommand.Add(jobsRootOption);
rootCommand.Add(jobsFolderOption);
rootCommand.Add(allowlistOption);
rootCommand.Add(pairingKeyOption);
rootCommand.Add(orchestratorIdOption);
rootCommand.Add(endpointIdOption);
rootCommand.Add(keyIdOption);
rootCommand.Add(consoleOption);
rootCommand.Add(httpPortOption);
rootCommand.Add(operatorGroupOption);
rootCommand.Add(profilesFolderOption);
rootCommand.Add(scratchFolderOption);
rootCommand.Add(destinationStagingRootOption);

rootCommand.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    var diagnosticLogPath = ResolveDiagnosticLogPath();
    AegisSync.Service.Logging.ConsoleFileLogBridge.Install(diagnosticLogPath);
    Console.WriteLine($"[diagnostic] Runtime log: {AegisSync.Service.Logging.DiagnosticLogFile.CurrentPath(diagnosticLogPath)}");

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
        "orchestrator" => await RunOrchestratorAsync(
            submitFolder: pr.GetValue(submitFolderOption) ?? config?.SubmitFolder ?? SubmitProtocol.DefaultSubmitFolder,
            endpointJobRootAssignments: pr.GetValue(endpointJobRootOption),
            configuredEndpointJobRoots: config?.EndpointJobRoots,
            configuredEndpointPathMappings: config?.EndpointPathMappings,
            jobsRoot: pr.GetValue(jobsRootOption) ?? config?.JobsRoot ?? FileSystemJobStore.DefaultRoot,
            httpPort: pr.GetValue(httpPortOption) ?? config?.HttpPort,
            operatorGroup: pr.GetValue(operatorGroupOption) ?? config?.OperatorGroup,
            endpointWriterPrincipals: config?.EndpointWriterPrincipals,
            profilesFolder: pr.GetValue(profilesFolderOption) ?? config?.ProfilesFolder ?? "",
            scratchFolder: pr.GetValue(scratchFolderOption) ?? config?.ScratchFolder ?? "",
            destinationStagingRoot: pr.GetValue(destinationStagingRootOption) ?? config?.DestinationStagingRoot ?? "",
            pairingKey: pr.GetValue(pairingKeyOption) ?? config?.PairingKey,
            orchestratorId: pr.GetValue(orchestratorIdOption) ?? config?.OrchestratorId ?? "orchestrator",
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
            endpointJobRootAssignments: pr.GetValue(endpointJobRootOption),
            configuredEndpointJobRoots: config?.EndpointJobRoots,
            allowlistRoots: UseConfiguredAllowlist(pr.GetValue(allowlistOption), config),
            destinationStagingRoot: pr.GetValue(destinationStagingRootOption) ?? config?.DestinationStagingRoot ?? "",
            pairingKey: pr.GetValue(pairingKeyOption) ?? config?.PairingKey,
            orchestratorId: pr.GetValue(orchestratorIdOption) ?? config?.OrchestratorId ?? "orchestrator",
            endpointId: pr.GetValue(endpointIdOption) ?? config?.EndpointId ?? "endpoint",
            keyId: pr.GetValue(keyIdOption) ?? config?.KeyId ?? "default",
            ct),

        _ => ReportUnknownRole(role)
    };
});

return await rootCommand.Parse(args).InvokeAsync();

// ── orchestrator host ────────────────────────────────────────────────────────

static async Task<int> RunOrchestratorAsync(
    string submitFolder,
    string[]? endpointJobRootAssignments,
    IReadOnlyDictionary<string, string>? configuredEndpointJobRoots,
    EndpointPathMapping[]? configuredEndpointPathMappings,
    string jobsRoot,
    int? httpPort,
    string? operatorGroup,
    IReadOnlyDictionary<string, string>? endpointWriterPrincipals,
    string profilesFolder,
    string scratchFolder,
    string destinationStagingRoot,
    string? pairingKey,
    string orchestratorId,
    string endpointId,
    string keyId,
    RuntimeConfigurationDto runtimeConfiguration,
    string serviceConfigPath,
    string serviceCommandLine,
    CancellationToken ct)
{
    EndpointJobRootMap endpointJobRoots;
    EndpointPathNamespaces endpointPaths;
    try
    {
        submitFolder = DirectoryPathInput.Normalize(submitFolder);
        endpointPaths = new EndpointPathNamespaces(configuredEndpointPathMappings ?? []);
        jobsRoot = DirectoryPathInput.Normalize(jobsRoot);
        endpointJobRoots = SelectEndpointJobRootMap(endpointJobRootAssignments, configuredEndpointJobRoots)
            .NormalizePaths(DirectoryPathInput.Normalize);
        RequireDistinctSpoolRoots(endpointJobRoots);
        if (!string.IsNullOrWhiteSpace(profilesFolder))
            profilesFolder = DirectoryPathInput.Normalize(profilesFolder);
        if (!string.IsNullOrWhiteSpace(scratchFolder))
            scratchFolder = DirectoryPathInput.Normalize(scratchFolder);
        if (!string.IsNullOrWhiteSpace(destinationStagingRoot))
            destinationStagingRoot = DirectoryPathInput.Normalize(destinationStagingRoot);
    }
    catch (ArgumentException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }
    if (string.IsNullOrWhiteSpace(pairingKey))
    {
        Console.Error.WriteLine("--pairing-key is required for the orchestrator role so endpoint work can be signed.");
        return 1;
    }

    var endpointExecutorOptions = new EndpointCoordinatedStagedExecutorOptions
    {
        DeferBatchObservation = true,
        PathNamespaces = endpointPaths,
        DestinationStagingRoot = string.IsNullOrWhiteSpace(destinationStagingRoot)
            ? null
            : destinationStagingRoot
    };
    if (!HasEndpointJobRoot(endpointJobRoots, endpointExecutorOptions.SourceEndpointId) ||
        !HasEndpointJobRoot(endpointJobRoots, endpointExecutorOptions.DestinationEndpointId))
    {
        Console.Error.WriteLine(
            "Endpoint execution is not configured. Provide --endpoint-job-root firebird=<path> " +
            "and --endpoint-job-root aegis=<path>.");
        return 1;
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

    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("The Orchestrator requires the Windows local control and artifact boundary.");
        return 1;
    }
    var controlBoundary = new WorkstationControlBoundary(operatorGroup, endpointWriterPrincipals);
    controlBoundary.RequireLocalStorage([submitFolder, jobsRoot, profilesFolder, scratchFolder]);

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
    var endpointWorkArtifactStore = new JsonEndpointWorkArtifactStore();
    var endpointWorkTrust = new HmacEndpointWorkTrustService(
        orchestratorId,
        endpointExecutorOptions.SourceEndpointId.Value,
        keyId,
        pairingKey);
    var destinationSpaceScheduler = new DestinationSpaceScheduler(fs, runtimeConfigurationStore);
    var preflightService = new PreflightService(fs, destinationSpaceScheduler);
    var pauseController = new DurableJobPauseController(new FileSystemJobControlIntentStore(jobsRoot), clock);
    var endpointAvailability = new EndpointSpoolAvailability();
    var endpointWorkClient = new FileEndpointExecutionWorkClient(
        endpointJobRoots,
        endpointWorkArtifactStore,
        endpointWorkTrust,
        clock,
        OrchestratorIdentity.Parse(orchestratorId), endpointAvailability);
    IStagedPlanExecutor innerExecutor = new EndpointCoordinatedStagedExecutor(
        endpointWorkClient,
        clock,
        endpointExecutorOptions,
        pauseController,
        fileSystem: fs);
    var executor = new ResumableStagedExecutor(innerExecutor, clock);
    var reportBuilder = new ReportBuilder(clock);
    var mdWriter = new MarkdownReportWriter();
    var jsonWriter = new JsonReportWriter();
    var deepVerificationReportStore = new FileSystemDeepVerificationReportStore();
    var planSafetyGuard = new SuspiciousBatchPlanSafetyGuard(runtimeConfigurationStore);
    IPerformanceHistoryStore performanceHistoryStore = string.IsNullOrWhiteSpace(profilesFolder)
        ? NoOpPerformanceHistoryStore.Instance
        : new JsonPerformanceHistoryStore(profilesFolder, clock);
    var performanceObservationBuilder = new PerformanceObservationBuilder();
    var setupWorkGate = new FileSetupWorkGate(submitFolder);
    var processor = new OrchestratorPlanSubmissionService(
        jobStore, planReader, executor, reportBuilder, mdWriter, jsonWriter,
        destinationSpaceScheduler, clock, setupWorkGate, planSafetyGuard, performanceHistoryStore,
        performanceObservationBuilder, endpointPaths, fs, endpointExecutorOptions.DestinationStagingRoot);
    var reconciliation = new OrchestratorJobReconciliationService(
        endpointWorkArtifactStore,
        clock, endpointJobRoots, endpointAvailability, endpointPaths);
    var recoveryService = new OrchestratorJobRecoveryService(
        jobStore, executor, reconciliation, clock, reportBuilder, mdWriter, jsonWriter,
        performanceHistoryStore, performanceObservationBuilder, pauseController);

    var options = new OrchestratorServiceOptions
    {
        SubmitFolder = submitFolder,
        EndpointJobRoots = endpointJobRoots,
        JobsRoot = jobsRoot,
        ServiceConfigPath = serviceConfigPath,
        ServiceCommandLine = serviceCommandLine,
        OrchestratorHttpUrl = httpPort.HasValue ? $"aegissync://localhost:{httpPort.Value}" : "",
        ProfilesFolder = profilesFolder,
        EndpointAvailability = endpointAvailability,
        ScratchFolder = scratchFolder,
        OrchestratorId = orchestratorId,
        EndpointId = endpointId,
        KeyId = keyId
    };
    var wizardWorkspace = new WizardWorkspaceOptions(
        JobsRoot: jobsRoot,
        ScratchFolder: scratchFolder,
        EndpointJobRoots: endpointJobRoots,
        ProfilesFolder: profilesFolder,
        DeepVerificationRoot: Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "AegisSync",
            "DeepVerification"));
    var wizardTaskStore = new FileSystemWizardTaskStore(wizardWorkspace.TasksRoot);
    var preparationControl = new PreparationControlLedger(wizardTaskStore, clock);
    var endpointPreparationWorker = new FileEndpointRunPreparationWorker(
        endpointJobRoots, endpointWorkArtifactStore, endpointWorkTrust, clock,
        OrchestratorIdentity.Parse(orchestratorId), preparationControl: preparationControl, endpointPaths: endpointPaths);
    FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
        wizardWorkspace.ResolveScratchFolder(),
        SetupDataResetTargetKind.WizardScratch,
        "Wizard scratch workspace.",
        clock.UtcNow);
    var endpointMonitor = new EndpointRootMonitor(endpointJobRoots, endpointAvailability, (endpoint, root) =>
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Endpoint storage validation requires Windows.");
        controlBoundary.RequireEndpointStorage(endpoint, root);
        FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
            root,
            SetupDataResetTargetKind.EndpointJobsRoot,
            "Endpoint job exchange root.",
            clock.UtcNow);
    });

    var submitQueue = new FileSubmitQueue(submitFolder, jobGroupStore);
    var recoveryStatus = new OrchestratorRecoveryStatus();

    var builder = WebApplication.CreateBuilder();
    builder.Logging.AddProvider(new AegisSync.Service.Logging.AegisSyncFileLoggerProvider(ResolveDiagnosticLogPath()));
    // The existing numeric selector identifies a local Windows pipe.
    if (httpPort.HasValue)
    {
        controlBoundary.Configure(builder, httpPort.Value);
    }
    else
    {
        // Suppress the auto-bound default URLs so we don't accidentally open a port.
        builder.WebHost.UseUrls();
    }

    builder.Services.AddSingleton<IClock>(clock);
    builder.Services.AddSingleton<IJobStore>(jobStore);
    builder.Services.AddSingleton<IJobGroupStore>(jobGroupStore);
    builder.Services.AddSingleton<ISetupWorkGate>(setupWorkGate);
    builder.Services.AddSingleton<IJobAdmissionQueue>(submitQueue);
    builder.Services.AddSingleton(endpointPaths);
    builder.Services.AddSingleton<JobAdmissionService>();
    builder.Services.AddSingleton<OrchestratorStatusQueries>();
    builder.Services.AddSingleton<JobProgressRepairQueue>();
    builder.Services.AddSingleton<OrchestratorControlService>();
    builder.Services.AddSingleton<IFileSystem>(fs);
    builder.Services.AddSingleton<ISyncPlanReader>(planReader);
    builder.Services.AddSingleton<ISyncPlanWriter>(planWriter);
    builder.Services.AddSingleton<IManifestReader>(manifestReader);
    builder.Services.AddSingleton<IManifestWriter>(manifestWriter);
    builder.Services.AddSingleton<IProfileRepository>(profileRepo);
    builder.Services.AddSingleton(performanceHistoryStore);
    builder.Services.AddSingleton<IJobPauseController>(pauseController);
    builder.Services.AddSingleton(pauseController);
    builder.Services.AddSingleton(endpointWorkClient);
    builder.Services.AddSingleton(endpointExecutorOptions);
    builder.Services.AddSingleton(scanService);
    builder.Services.AddSingleton<IEndpointRunPreparationWorker>(endpointPreparationWorker);
    builder.Services.AddSingleton(preflightService);
    builder.Services.AddSingleton<IDeepVerificationMarkdownReportWriter>(mdWriter);
    builder.Services.AddSingleton<IDeepVerificationJsonReportWriter>(jsonWriter);
    builder.Services.AddSingleton<IDeepVerificationReportStore>(deepVerificationReportStore);
    builder.Services.AddSingleton<IPlanSafetyGuard>(planSafetyGuard);
    builder.Services.AddSingleton(destinationSpaceScheduler);
    builder.Services.AddSingleton(runtimeConfigurationStore);
    builder.Services.AddSingleton<ISetupDataCleaner, FileSystemSetupDataCleaner>();
    builder.Services.AddSingleton<ISetupDataCleanupJournal>(new FileSetupDataCleanupJournal(submitFolder));
    builder.Services.AddSingleton(options);
    builder.Services.AddSingleton(recoveryStatus);
    builder.Services.AddSingleton(wizardWorkspace);
    builder.Services.AddSingleton<IEndpointManifestImporter, EndpointManifestImporter>();
    builder.Services.AddSingleton<EndpointDeepVerificationService>();
    builder.Services.AddSingleton<RunPreparationDirector>();
    builder.Services.AddSingleton<IWizardTaskStore>(wizardTaskStore);
    builder.Services.AddSingleton(preparationControl);
    builder.Services.AddSingleton<WizardEngineService>();
    builder.Services.AddSingleton<WizardTaskService>();
    builder.Services.AddSingleton<IWizardTaskActivity>(sp => sp.GetRequiredService<WizardTaskService>());
    builder.Services.AddSingleton<SetupDataResetService>();
    builder.Services.AddSingleton<ISubmitPlanReferenceReader>(submitQueue);
    builder.Services.AddSingleton(submitQueue);
    builder.Services.AddSingleton(processor);
    builder.Services.AddSingleton(reconciliation);
    builder.Services.AddSingleton(recoveryService);
    builder.Services.AddSingleton<IOrchestratorStartupRecovery, OrchestratorStartupRecovery>();
    builder.Services.AddSingleton<OrchestratorHostedService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<OrchestratorHostedService>());
    builder.Services.AddHostedService<WizardTaskHostedService>();
    builder.Services.AddHostedService<JobProgressRepairHostedService>();
    builder.Services.AddSingleton<IEndpointOperatorControlClient>(endpointWorkClient);
    builder.Services.AddHostedService<OrchestratorControlDelivery>();
    builder.Services.AddHostedService(_ => endpointMonitor);

    var app = builder.Build();
    if (httpPort.HasValue)
    {
        OrchestratorHttpEndpoints.MapAll(app);
        OrchestratorEngineEndpoints.MapAll(app);
        OrchestratorSetupEndpoints.MapAll(app);
        OrchestratorConfigurationEndpoints.MapAll(app);
        Console.WriteLine($"[orchestrator] Windows control pipe: {WindowsLocalControlChannel.PipeName(httpPort.Value)}");
        if (!string.IsNullOrWhiteSpace(profilesFolder))
            Console.WriteLine($"[orchestrator] Profiles folder:       {profilesFolder}");
        Console.WriteLine($"[orchestrator] Wizard scratch folder: " +
            (string.IsNullOrWhiteSpace(scratchFolder) ? Path.Combine(jobsRoot, "WizardScratch") : scratchFolder));
    }

    await app.RunAsync(ct);
    return 0;
}

// ── endpoint host ─────────────────────────────────────────────────────────────

static async Task<int> RunEndpointAsync(
    string? jobsFolder,
    string[]? endpointJobRootAssignments,
    IReadOnlyDictionary<string, string>? configuredEndpointJobRoots,
    string[]? allowlistRoots,
    string destinationStagingRoot,
    string? pairingKey,
    string orchestratorId,
    string endpointId,
    string keyId,
    CancellationToken ct)
{
    EndpointJobRootMap? localEndpointRoots = null;
    if (endpointJobRootAssignments is { Length: > 0 } || configuredEndpointJobRoots is { Count: > 0 })
    {
        localEndpointRoots = SelectEndpointJobRootMap(endpointJobRootAssignments, configuredEndpointJobRoots);
    }

    if (string.IsNullOrWhiteSpace(jobsFolder) && localEndpointRoots is null)
    {
        Console.Error.WriteLine("--jobs or --endpoint-job-root is required for the endpoint role.");
        return 1;
    }
    if (!string.IsNullOrWhiteSpace(jobsFolder) && localEndpointRoots is not null)
    {
        Console.Error.WriteLine("Use either --jobs for one endpoint or --endpoint-job-root for a local endpoint pair, not both.");
        return 1;
    }
    if (string.IsNullOrWhiteSpace(pairingKey))
    {
        Console.Error.WriteLine("--pairing-key is required for the endpoint role so endpoint work can be verified.");
        return 1;
    }

    var roots = allowlistRoots ?? [];

    try
    {
        for (var i = 0; i < roots.Length; i++)
            roots[i] = DirectoryPathInput.Normalize(roots[i]);
        if (localEndpointRoots is not null)
        {
            localEndpointRoots = localEndpointRoots.NormalizePaths(DirectoryPathInput.Normalize);
            RequireDistinctSpoolRoots(localEndpointRoots);
        }
        else
        {
            jobsFolder = DirectoryPathInput.Normalize(jobsFolder!);
        }
        if (!string.IsNullOrWhiteSpace(destinationStagingRoot))
            destinationStagingRoot = DirectoryPathInput.Normalize(destinationStagingRoot);
    }
    catch (ArgumentException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }

    var endpoints = localEndpointRoots is not null
        ? localEndpointRoots.RootsByEndpointId
            .Select(kvp => new LocalEndpointHostInput(kvp.Key, kvp.Value))
            .ToArray()
        : [new LocalEndpointHostInput(endpointId, jobsFolder!)];
    var clock = new SystemClock();
    var fs = new SystemFileSystem();
    var builder = new HostApplicationBuilder();
    builder.Logging.AddProvider(new AegisSync.Service.Logging.AegisSyncFileLoggerProvider(ResolveDiagnosticLogPath()));
    foreach (var endpoint in endpoints)
    {
        FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
            endpoint.JobsFolder,
            SetupDataResetTargetKind.EndpointJobsRoot,
            "Endpoint job exchange root.",
            clock.UtcNow);

        builder.Services.AddSingleton<IHostedService>(_ => BuildEndpointHostedService(
            fs,
            clock,
            endpoint,
            roots,
            destinationStagingRoot,
            pairingKey,
            orchestratorId,
            keyId));
    }

    using var host = builder.Build();
    await host.RunAsync(ct);
    return 0;
}

// ── helpers ───────────────────────────────────────────────────────────────────

static EndpointHostedService BuildEndpointHostedService(
    IFileSystem fs,
    IClock clock,
    LocalEndpointHostInput endpoint,
    string[] allowlistRoots,
    string destinationStagingRoot,
    string pairingKey,
    string orchestratorId,
    string keyId)
{
    var restrictedPaths = allowlistRoots.Length > 0 ? new WindowsEndpointPathPolicy(allowlistRoots) : null;
    if (restrictedPaths is not null)
        fs = new SystemFileSystem(restrictedPaths);
    var hashCalculator = new StreamingSha256HashCalculator(restrictedPaths);
    var scanService = new ScanService(
        new FileSystemReader(restrictedPaths),
        hashCalculator,
        new JsonlManifestWriter(),
        clock);
    var endpointWorkArtifactStore = new JsonEndpointWorkArtifactStore();
    var endpointWorkTrust = new HmacEndpointWorkTrustService(
        orchestratorId,
        endpoint.EndpointId,
        keyId,
        pairingKey);
    var volumeScheduler = new EndpointVolumeWorkScheduler(new WindowsVolumeIdentityResolver());
    volumeScheduler.OnScheduled += item =>
    {
        Console.WriteLine(
            $"[endpoint] endpointWork={item.OperationId.Value} " +
            $"kind={item.OperationKind} " +
            $"volumeLane={item.LaneKey} " +
            $"state={item.State}" +
            $"{(string.IsNullOrEmpty(item.Message) ? "" : $" — {item.Message}")}");
    };
    var endpointWorkService = new EndpointWorkService(
        fs,
        hashCalculator,
        scanService,
        endpointWorkArtifactStore,
        endpointWorkTrust,
        clock,
        new EndpointWorkServiceOptions
        {
            DestinationStagingRoot = string.IsNullOrWhiteSpace(destinationStagingRoot)
                ? null
                : destinationStagingRoot
        },
        volumeScheduler);

    return new EndpointHostedService(
        new EndpointServiceOptions
        {
            JobsFolder = endpoint.JobsFolder,
            EndpointId = endpoint.EndpointId,
            AllowlistRoots = allowlistRoots
        },
        new EndpointWorkRunner(endpointWorkService),
        new EndpointWorkRecoveryService(fs, endpointWorkArtifactStore, clock));
}

static int ReportUnknownRole(string role)
{
    Console.Error.WriteLine($"Unknown role '{role}'. Supported roles: orchestrator, endpoint.");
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

static void RequireDistinctSpoolRoots(EndpointJobRootMap map)
{
    var roots = map.RootsByEndpointId.Values.Select(Path.GetFullPath).ToArray();
    for (var index = 0; index < roots.Length; index++)
    {
        var root = new PathAllowlist([roots[index]]);
        if (roots.Where((_, otherIndex) => otherIndex != index).Any(root.IsAllowed))
            throw new ArgumentException("Each endpoint role requires a separate, non-overlapping spool root.");
    }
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

static string ResolveDiagnosticLogPath()
{
    var configuredRoot = Environment.GetEnvironmentVariable("AEGISSYNC_DIAGNOSTIC_LOG_ROOT");
    var root = string.IsNullOrWhiteSpace(configuredRoot)
        ? FindWorkspaceRoot(AppContext.BaseDirectory) ??
          FindWorkspaceRoot(Environment.CurrentDirectory) ??
          Environment.CurrentDirectory
        : configuredRoot;
    return Path.Combine(root, ".tmp", "logs", "aegissync-service.log");
}

static string? FindWorkspaceRoot(string start)
{
    var directory = new DirectoryInfo(start);
    while (directory is not null)
    {
        if (File.Exists(Path.Combine(directory.FullName, "AegisSync.slnx")))
            return directory.FullName;

        directory = directory.Parent;
    }

    return null;
}

static string FormatCommandLineArgument(string value)
{
    if (value.Length == 0)
        return "\"\"";

    var escaped = value.Replace("\"", "\\\"", StringComparison.Ordinal);
    return escaped.Any(char.IsWhiteSpace) ? $"\"{escaped}\"" : escaped;
}

// Associates a development endpoint role with the local spool passed at startup.
readonly record struct LocalEndpointHostInput(string EndpointId, string JobsFolder);

// Carries role, trust and storage settings loaded by service composition.
public sealed class ServiceHostConfig
{
    public string? OperatorGroup { get; set; }
    public Dictionary<string, string>? EndpointWriterPrincipals { get; set; }
    public static string DefaultPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "AegisSync", "Config", "service.json");

    public string? Role { get; init; }
    public string? SubmitFolder { get; init; }
    public Dictionary<string, string>? EndpointJobRoots { get; init; }
    public EndpointPathMapping[]? EndpointPathMappings { get; init; }
    public string? JobsRoot { get; init; }
    public string? Jobs { get; init; }
    public string[]? Allowlist { get; init; }
    public string? PairingKey { get; init; }
    public string? OrchestratorId { get; init; }
    public string? EndpointId { get; init; }
    public string? KeyId { get; init; }
    public int? HttpPort { get; init; }
    public string? ProfilesFolder { get; init; }
    public string? ScratchFolder { get; init; }
    public string? DestinationStagingRoot { get; init; }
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
