using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AegisSync.Service.Http;
using AegisSync.Service.Configuration;
using AegisSync.Service.Roles;

namespace AegisSync.Service.Tests;

// Spins up an in-process orchestrator HTTP host on a random loopback port. The composition mirrors
// what Program.cs does for the orchestrator role, just bound to ephemeral disk paths and a free port
// so multiple tests can run in parallel. Disposes everything on Dispose.
internal sealed class OrchestratorHttpHostFixture : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly TempDirectory? _tmp;
    private readonly CancellationTokenSource _endpointStop;
    private readonly Task[] _endpointRunners;

    public string BaseAddress { get; }
    public string SubmitFolder { get; }
    public string JobsRoot { get; }
    public string ServiceConfigPath { get; }
    public IReadOnlyDictionary<string, string> EndpointJobRoots { get; }
    public string ProfilesFolder { get; }
    public string ScratchFolder { get; }
    public string DeepVerificationRoot { get; }
    public InMemoryJobPauseController PauseController { get; }
    public FileSystemJobStore JobStore { get; }
    public IWizardTaskStore WizardTaskStore { get; }
    public OrchestratorRecoveryStatus RecoveryStatus { get; }
    public OrchestratorJobRecoveryService JobRecovery => _app.Services.GetRequiredService<OrchestratorJobRecoveryService>();
    public JobAdmissionService Admission => _app.Services.GetRequiredService<JobAdmissionService>();
    public OrchestratorJobReconciliationService Reconciliation => _app.Services.GetRequiredService<OrchestratorJobReconciliationService>();
    public ISetupWorkGate SetupGate => _app.Services.GetRequiredService<ISetupWorkGate>();

    private OrchestratorHttpHostFixture(
        WebApplication app,
        TempDirectory? tmp,
        string baseAddress,
        string submitFolder,
        string jobsRoot,
        string serviceConfigPath,
        IReadOnlyDictionary<string, string> endpointJobRoots,
        string profilesFolder,
        string scratchFolder,
        string deepVerificationRoot,
        InMemoryJobPauseController pauseController,
        FileSystemJobStore jobStore,
        IWizardTaskStore wizardTaskStore,
        OrchestratorRecoveryStatus recoveryStatus,
        CancellationTokenSource endpointStop,
        Task[] endpointRunners)
    {
        _app = app;
        _tmp = tmp;
        _endpointStop = endpointStop;
        _endpointRunners = endpointRunners;
        BaseAddress = baseAddress;
        SubmitFolder = submitFolder;
        JobsRoot = jobsRoot;
        ServiceConfigPath = serviceConfigPath;
        EndpointJobRoots = endpointJobRoots;
        ProfilesFolder = profilesFolder;
        ScratchFolder = scratchFolder;
        DeepVerificationRoot = deepVerificationRoot;
        PauseController = pauseController;
        JobStore = jobStore;
        WizardTaskStore = wizardTaskStore;
        RecoveryStatus = recoveryStatus;
    }

    public static async Task<OrchestratorHttpHostFixture> StartAsync(
        bool startEndpointRunners = false,
        IClock? orchestrationClock = null,
        Task? endpointStartGate = null,
        ISetupDataCleanupJournal? cleanupJournal = null,
        bool startWithAegisUnavailable = false,
        bool enablePreparationControls = false,
        IHashCalculator? endpointHash = null,
        int? localControlSelector = null,
        bool usePerEndpointStagingRoots = false,
        Func<ITwoWayBaselineStore, ITwoWayBaselineStore>? wrapBaselineStore = null,
        Func<string, IFileSystemReader>? endpointReader = null,
        IProfileRepository? profiles = null,
        IEndpointWorkArtifactStore? artifacts = null,
        TempDirectory? retainedState = null,
        IClock? serviceClock = null,
        EndpointSpoolAvailability? observationAvailability = null,
        Func<ISetupWorkGate, ISetupWorkGate>? wrapSetupGate = null,
        IAdmissionPlanReader? admissionPlans = null,
        EndpointPathNamespaces? endpointPaths = null)
    {
        endpointPaths ??= EndpointPathNamespaces.Shared;
        var tmp = retainedState ?? new TempDirectory();
        var submitFolder = Path.Combine(tmp.Root, "submit");
        var jobsRoot = Path.Combine(tmp.Root, "jobs");
        var endpointJobs = Path.Combine(tmp.Root, "endpoint-jobs");
        var firebirdEndpointJobs = Path.Combine(tmp.Root, "firebird-endpoint-jobs");
        var profilesFolder = Path.Combine(tmp.Root, "profiles");
        var scratchFolder = Path.Combine(tmp.Root, "scratch");
        var deepVerificationRoot = Path.Combine(tmp.Root, "deep-verification");
        var stagingRoot = Path.Combine(tmp.Root, "staging");
        var stagingRoots = usePerEndpointStagingRoots
            ? new DestinationStagingRoots(byEndpoint: new Dictionary<string, string>
            {
                [ManagedEndpointRoles.LeftId] = Path.Combine(tmp.Root, "staging-firebird"),
                [ManagedEndpointRoles.RightId] = Path.Combine(tmp.Root, "staging-aegis")
            })
            : new DestinationStagingRoots(stagingRoot);
        Directory.CreateDirectory(submitFolder);
        Directory.CreateDirectory(jobsRoot);
        if (startWithAegisUnavailable)
            await File.WriteAllTextAsync(endpointJobs, "unavailable until the fixture restores the exchange directory");
        else
            Directory.CreateDirectory(endpointJobs);
        Directory.CreateDirectory(firebirdEndpointJobs);
        Directory.CreateDirectory(profilesFolder);
        Directory.CreateDirectory(scratchFolder);
        Directory.CreateDirectory(deepVerificationRoot);

        var clock = serviceClock ?? new SystemClock();
        var jobStore = new FileSystemJobStore(jobsRoot, clock);
        var jobGroupStore = new FileSystemJobGroupStore(jobsRoot, clock);
        var pauseController = new InMemoryJobPauseController();
        var recoveryStatus = new OrchestratorRecoveryStatus();
        var fs = new SystemFileSystem();
        var manifestWriter = new JsonlManifestWriter();
        var endpointWorkArtifactStore = new JsonEndpointWorkArtifactStore();
        const string pairingKey = "fixture-shared-secret";
        var endpointJobRoots = EndpointJobRootMap.FromDictionary(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["firebird"] = firebirdEndpointJobs,
                ["aegis"] = endpointJobs
            });
        var availability = startWithAegisUnavailable ? new EndpointSpoolAvailability() : null;
        var options = new OrchestratorServiceOptions
        {
            SubmitFolder = submitFolder,
            JobsRoot = jobsRoot,
            ServiceConfigPath = Path.Combine(tmp.Root, "service.json"),
            ServiceCommandLine = "AegisSync.Service --role orchestrator --pairing-key <redacted>",
            OrchestratorHttpUrl = "http://127.0.0.1:0",
            EndpointJobRoots = endpointJobRoots,
            EndpointAvailability = availability,
            ProfilesFolder = profilesFolder,
            ScratchFolder = scratchFolder,
            OrchestratorId = "test-orchestrator",
            EndpointId = "test-endpoint",
            KeyId = "test-key",
            DeferredCompletionPollInterval = TimeSpan.Zero
        };
        var runtimeConfigurationStore = new RuntimeConfigurationStore(
            options.ServiceConfigPath,
            (global::ServiceHostConfig.LoadIfExists(options.ServiceConfigPath) ?? new()).RuntimeSettings());
        var wizardWorkspace = new WizardWorkspaceOptions(
            jobsRoot,
            scratchFolder,
            endpointJobRoots,
            profilesFolder,
            deepVerificationRoot);

        var builder = WebApplication.CreateBuilder();
        if (localControlSelector.HasValue && OperatingSystem.IsWindows())
            new WorkstationControlBoundary(null, null).Configure(builder, localControlSelector.Value);
        else
        {
            builder.WebHost.ConfigureKestrel(o =>
            {
                // Kestrel disallows ListenLocalhost(0); bind 127.0.0.1:0 explicitly for ephemeral ports.
                o.Listen(System.Net.IPAddress.Loopback, 0);
            });
        }
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IClock>(clock);
        builder.Services.AddSingleton<IJobStore>(jobStore);
        builder.Services.AddSingleton<IReservationSource>(jobStore);
        builder.Services.AddSingleton<IActiveJobInventory>(jobStore);
        builder.Services.AddSingleton<IJobReader>(jobStore);
        builder.Services.AddSingleton<IJobReportReader>(jobStore);
        builder.Services.AddSingleton<IJobRecoveryStore>(jobStore);
        builder.Services.AddSingleton<IJobRunStore>(jobStore);
        builder.Services.AddSingleton<IJobEventPageReader>(jobStore);
        builder.Services.AddSingleton<IJobGroupStore>(jobGroupStore);
        builder.Services.AddSingleton<IFileSystem>(fs);
        builder.Services.AddSingleton<ISyncPlanReader>(new JsonSyncPlanReader());
        builder.Services.AddSingleton<IAdmissionPlanReader>(admissionPlans ?? new JsonSyncPlanReader());
        builder.Services.AddSingleton(endpointPaths);
        builder.Services.AddSingleton<ISyncPlanWriter>(new JsonSyncPlanWriter());
        builder.Services.AddSingleton<IManifestReader>(new JsonlManifestReader());
        builder.Services.AddSingleton<IManifestWriter>(manifestWriter);
        profiles ??= new JsonProfileRepository();
        builder.Services.AddSingleton<IProfileRepository>(profiles);
        var historyStore = new JsonPerformanceHistoryStore(profilesFolder, clock);
        builder.Services.AddSingleton<IPerformanceHistoryStore>(historyStore);
        builder.Services.AddSingleton<IJobPauseController>(pauseController);
        builder.Services.AddSingleton(recoveryStatus);
        builder.Services.AddSingleton<IPlanSafetyGuard>(new SuspiciousBatchPlanSafetyGuard(runtimeConfigurationStore));
        builder.Services.AddSingleton<ISetupDataCleaner, FileSystemSetupDataCleaner>();
        builder.Services.AddSingleton(new ScanService(
            new FileSystemReader(),
            new StreamingSha256HashCalculator(),
            manifestWriter,
            clock));
        var wizardTaskStore = new FileSystemWizardTaskStore(wizardWorkspace.TasksRoot);
        var preparationControl = enablePreparationControls ? new PreparationControlLedger(wizardTaskStore, clock) : null;
        if (preparationControl is not null)
        {
            builder.Services.AddSingleton(preparationControl);
            builder.Services.AddSingleton(new DurableJobPauseController(new FileSystemJobControlIntentStore(jobsRoot), clock));
            builder.Services.AddSingleton(new EndpointCoordinatedStagedExecutorOptions());
            builder.Services.AddSingleton<IEndpointOperatorControlClient>(new FileEndpointExecutionWorkClient(
                endpointJobRoots, endpointWorkArtifactStore,
                new HmacEndpointWorkTrustService(options.OrchestratorId, "firebird", options.KeyId, pairingKey),
                clock, OrchestratorIdentity.Parse(options.OrchestratorId), availability));
            builder.Services.AddHostedService<OrchestratorControlDelivery>();
        }
        var preparationWorker = new FileEndpointRunPreparationWorker(
            endpointJobRoots,
            endpointWorkArtifactStore,
            new HmacEndpointWorkTrustService(
                options.OrchestratorId,
                "firebird",
                options.KeyId,
                pairingKey),
            clock,
            OrchestratorIdentity.Parse(options.OrchestratorId),
            pickupTimeout: TimeSpan.FromSeconds(5),
            pollInterval: TimeSpan.FromMilliseconds(10),
            preparationControl: preparationControl, endpointPaths: endpointPaths, timing: runtimeConfigurationStore);
        builder.Services.AddSingleton<IEndpointRunPreparationWorker>(preparationWorker);
        var files = new FileTwoWayBaselineStore(jobsRoot);
        var baselineStore = wrapBaselineStore?.Invoke(files) ?? files;
        var twoWayReview = new TwoWayReviewService(baselineStore, clock, endpointPaths,
            profiles, wizardWorkspace, new(jobStore, fs));
        var manifestReader = new JsonlManifestReader();
        var twoWay = new TwoWayRunVerification(baselineStore, preparationWorker,
            new EndpointManifestImporter(manifestReader, manifestWriter, fs, wizardWorkspace, clock),
            wizardWorkspace, fs, new CreatedRootEvidence(endpointWorkArtifactStore,
                new HmacEndpointWorkTrustService(options.OrchestratorId, "firebird", options.KeyId, pairingKey),
                endpointJobRoots, endpointPaths, availability));
        builder.Services.AddSingleton(twoWayReview);
        var destinationSpaceScheduler = new DestinationSpaceScheduler(fs, runtimeConfigurationStore);
        builder.Services.AddSingleton(destinationSpaceScheduler);
        builder.Services.AddSingleton(runtimeConfigurationStore);
        builder.Services.AddSingleton<IRunTimingProvider>(runtimeConfigurationStore);
        builder.Services.AddSingleton(new PreflightService(fs, destinationSpaceScheduler));
        var mdWriter = new MarkdownReportWriter();
        var jsonWriter = new JsonReportWriter();
        builder.Services.AddSingleton<IDeepVerificationMarkdownReportWriter>(mdWriter);
        builder.Services.AddSingleton<IDeepVerificationJsonReportWriter>(jsonWriter);
        builder.Services.AddSingleton<IDeepVerificationReportStore>(new FileSystemDeepVerificationReportStore());
        builder.Services.AddSingleton(options);
        var endpointClient = new FileEndpointExecutionWorkClient(
            endpointJobRoots,
            artifacts ?? endpointWorkArtifactStore,
            new HmacEndpointWorkTrustService(options.OrchestratorId, "firebird", options.KeyId, pairingKey),
            orchestrationClock ?? clock,
            OrchestratorIdentity.Parse(options.OrchestratorId));
        var reconciliation = new OrchestratorJobReconciliationService(artifacts ?? endpointWorkArtifactStore, clock,
            endpointJobRoots, observationAvailability, endpointPaths, dispatches: endpointClient);
        builder.Services.AddSingleton(reconciliation);
        builder.Services.AddSingleton(reconciliation.FileWaits);
        builder.Services.AddSingleton(reconciliation.Observations);
        builder.Services.AddSingleton(wizardWorkspace);
        builder.Services.AddSingleton<IEndpointManifestImporter, EndpointManifestImporter>();
        builder.Services.AddSingleton<EndpointDeepVerificationService>();
        builder.Services.AddSingleton<IReviewArtifacts, FileReviewArtifacts>();
        builder.Services.AddSingleton<IDesktopProcesses, DesktopProcesses>();
        builder.Services.AddSingleton<ReviewLifetime>();
        builder.Services.AddSingleton<IReviewInventoryStore, FileReviewInventoryStore>();
        builder.Services.AddSingleton<RunPreparationDirector>();
        var submitQueue = new FileSubmitQueue(submitFolder, jobGroupStore);
        ISetupWorkGate setupWorkGate = new FileSetupWorkGate(submitFolder);
        setupWorkGate = wrapSetupGate?.Invoke(setupWorkGate) ?? setupWorkGate;
        builder.Services.AddSingleton<ISetupWorkGate>(setupWorkGate);
        builder.Services.AddSingleton<ISetupDataCleanupJournal>(cleanupJournal ?? new FileSetupDataCleanupJournal(submitFolder));
        builder.Services.AddSingleton<IJobAdmissionQueue>(submitQueue);
        builder.Services.AddSingleton(submitQueue);
        builder.Services.AddSingleton<JobAdmissionService>();
        builder.Services.AddSingleton<OrchestratorStatusQueries>();
        builder.Services.AddSingleton<JobProgressRepairQueue>();
        builder.Services.AddSingleton<OrchestratorControlService>();
        builder.Services.AddSingleton<IWizardTaskStore>(wizardTaskStore);
        builder.Services.AddSingleton<ISubmitPlanReferenceReader>(submitQueue);
        builder.Services.AddSingleton<WizardEngineService>();
        builder.Services.AddSingleton<WizardTaskService>();
        builder.Services.AddSingleton<IWizardTaskActivity>(sp => sp.GetRequiredService<WizardTaskService>());
        builder.Services.AddSingleton<SetupDataResetService>();
        builder.Services.AddHostedService<WizardTaskHostedService>();
        builder.Services.AddHostedService<JobProgressRepairHostedService>();
        if (availability is not null)
        {
            builder.Services.AddHostedService(_ => new EndpointRootMonitor(
                endpointJobRoots, availability, (_, root) => Directory.CreateDirectory(root),
                TimeSpan.FromMilliseconds(20)));
        }
        if (orchestrationClock is not null)
        {
            var executor = new ResumableStagedExecutor(new EndpointCoordinatedStagedExecutor(
                endpointClient,
                orchestrationClock,
                new EndpointCoordinatedStagedExecutorOptions
                {
                    PollInterval = TimeSpan.FromMilliseconds(10),
                    PathNamespaces = endpointPaths,
                    DeferBatchObservation = true,
                    StagingRoots = stagingRoots
                },
                pauseController, fileSystem: fs, twoWay: twoWay), orchestrationClock);
            var reportBuilder = new ReportBuilder(orchestrationClock);
            builder.Services.AddSingleton(new OrchestratorPlanSubmissionService(
                jobStore, new JsonSyncPlanReader(), executor, reportBuilder, mdWriter, jsonWriter,
                destinationSpaceScheduler, orchestrationClock, setupWorkGate, performanceHistoryStore: historyStore,
                endpointPaths: endpointPaths, fileSystem: fs, stagingRoots: stagingRoots, twoWayReview: twoWayReview,
                twoWayVerification: twoWay, control: pauseController, operations: endpointClient));
            builder.Services.AddSingleton(new OrchestratorJobRecoveryService(
                jobStore, executor, reconciliation, orchestrationClock, reportBuilder, mdWriter, jsonWriter, historyStore,
                jobControl: pauseController, twoWayVerification: twoWay, operations: endpointClient));
            builder.Services.AddSingleton<IOrchestratorStartupRecovery, OrchestratorStartupRecovery>();
            builder.Services.AddHostedService<OrchestratorHostedService>();
        }

        var app = builder.Build();
        OrchestratorHttpEndpoints.MapAll(app);
        OrchestratorEngineEndpoints.MapAll(app);
        OrchestratorSetupEndpoints.MapAll(app);
        OrchestratorConfigurationEndpoints.MapAll(app);
        await app.StartAsync();
        var endpointStop = new CancellationTokenSource();
        var endpointRunners = startEndpointRunners
            ? new[]
            {
                StartEndpointRunner(
                    firebirdEndpointJobs,
                    "firebird",
                    options.OrchestratorId,
                    options.KeyId,
                    pairingKey,
                    artifacts ?? endpointWorkArtifactStore,
                    stagingRoots,
                    endpointStartGate,
                    endpointHash,
                    endpointReader?.Invoke("firebird"),
                    clock,
                    endpointStop.Token),
                StartEndpointRunner(
                    endpointJobs,
                    "aegis",
                    options.OrchestratorId,
                    options.KeyId,
                    pairingKey,
                    artifacts ?? endpointWorkArtifactStore,
                    stagingRoots,
                    endpointStartGate,
                    endpointHash,
                    endpointReader?.Invoke("aegis"),
                    clock,
                    endpointStop.Token)
            }
            : [];

        // Resolve the bound port.
        var server = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>();
        var addressesFeature = server.Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>();
        var address = localControlSelector.HasValue && OperatingSystem.IsWindows()
            ? $"aegissync://localhost:{localControlSelector.Value}"
            : addressesFeature!.Addresses.First();

        return new OrchestratorHttpHostFixture(
            app, retainedState is null ? tmp : null, address, submitFolder, jobsRoot, options.ServiceConfigPath,
            endpointJobRoots.RootsByEndpointId,
            profilesFolder, scratchFolder, deepVerificationRoot, pauseController, jobStore, wizardTaskStore,
            recoveryStatus,
            endpointStop, endpointRunners);
    }

    public async ValueTask DisposeAsync()
    {
        await _endpointStop.CancelAsync();
        await Task.WhenAll(_endpointRunners);
        _endpointStop.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        _tmp?.Dispose();
    }

    private static async Task StartEndpointRunner(
        string endpointJobsFolder,
        string endpointId,
        string orchestratorId,
        string keyId,
        string pairingKey,
        IEndpointWorkArtifactStore endpointWorkArtifactStore,
        DestinationStagingRoots stagingRoots,
        Task? startGate,
        IHashCalculator? endpointHash,
        IFileSystemReader? reader,
        IClock clock,
        CancellationToken cancellationToken)
    {
        if (startGate is not null)
        {
            try { await startGate.WaitAsync(cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
        }

        var hash = endpointHash ?? new StreamingSha256HashCalculator();
        var endpointWork = new EndpointWorkService(
            new SystemFileSystem(),
            hash,
            new ScanService(
                reader ?? new FileSystemReader(),
                hash,
                new JsonlManifestWriter(),
                clock),
            endpointWorkArtifactStore,
            new HmacEndpointWorkTrustService(orchestratorId, endpointId, keyId, pairingKey),
            clock,
            new EndpointWorkServiceOptions { StagingRoots = stagingRoots });
        var runner = new EndpointWorkRunner(endpointWork, TimeSpan.FromMilliseconds(10));
        await Task.Run(
            () => runner.RunAsync(
                endpointJobsFolder,
                EndpointIdentity.Parse(endpointId),
                UnrestrictedEndpointPathPolicy.Instance,
                cancellationToken),
            cancellationToken);
    }
}

// Supplies reviewed submissions state for the test fixture.
internal static class ReviewedSubmissions
{
    public static async Task<SubmitResultDto> SubmitReviewedAsync(
        this IOrchestratorControlClient client, SubmitDto request, CancellationToken ct = default)
    {
        var plan = await new JsonSyncPlanReader().ReadAsync(request.PlanPath, ct);
        return await client.SubmitAsync(request with
        {
            RequestId = request.RequestId == Guid.Empty ? Guid.NewGuid() : request.RequestId,
            PlanRevision = PlanRevision.Compute(plan),
            SafetyAssessmentRevision = request.SafetyOverrideApproved
                ? PlanRevision.ComputeSafetyAssessment(new SuspiciousBatchPlanSafetyGuard().Assess(plan))
                : null
        }, ct);
    }

    public static async Task<SubmitGroupResultDto> SubmitReviewedGroupAsync(
        this IOrchestratorControlClient client, SubmitGroupDto request, CancellationToken ct = default)
    {
        var plans = new List<SubmitGroupPlanDto>(request.Plans.Count);
        var reader = new JsonSyncPlanReader();
        foreach (var item in request.Plans)
        {
            var plan = await reader.ReadAsync(item.PlanPath, ct);
            plans.Add(item with { PlanRevision = PlanRevision.Compute(plan) });
        }

        return await client.SubmitGroupAsync(request with { Plans = plans }, ct);
    }
}
