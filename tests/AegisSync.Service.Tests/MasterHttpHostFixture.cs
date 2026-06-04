using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AegisSync.Service.Http;
using AegisSync.Service.Configuration;
using AegisSync.Service.Roles;

namespace AegisSync.Service.Tests;

// Spins up an in-process master HTTP host on a random loopback port. The composition mirrors
// what Program.cs does for the master role, just bound to ephemeral disk paths and a free port
// so multiple tests can run in parallel. Disposes everything on Dispose.
internal sealed class MasterHttpHostFixture : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly TempDirectory _tmp;

    public string BaseAddress { get; }
    public string SubmitFolder { get; }
    public string JobsRoot { get; }
    public string ServiceConfigPath { get; }
    public string EndpointJobsFolder { get; }
    public IReadOnlyDictionary<string, string> EndpointJobRoots { get; }
    public string ProfilesFolder { get; }
    public string ScratchFolder { get; }
    public string DeepVerificationRoot { get; }
    public InMemoryJobPauseController PauseController { get; }
    public FileSystemJobStore JobStore { get; }
    public IWizardTaskStore WizardTaskStore { get; }

    private MasterHttpHostFixture(
        WebApplication app,
        TempDirectory tmp,
        string baseAddress,
        string submitFolder,
        string jobsRoot,
        string serviceConfigPath,
        string endpointJobsFolder,
        IReadOnlyDictionary<string, string> endpointJobRoots,
        string profilesFolder,
        string scratchFolder,
        string deepVerificationRoot,
        InMemoryJobPauseController pauseController,
        FileSystemJobStore jobStore,
        IWizardTaskStore wizardTaskStore)
    {
        _app = app;
        _tmp = tmp;
        BaseAddress = baseAddress;
        SubmitFolder = submitFolder;
        JobsRoot = jobsRoot;
        ServiceConfigPath = serviceConfigPath;
        EndpointJobsFolder = endpointJobsFolder;
        EndpointJobRoots = endpointJobRoots;
        ProfilesFolder = profilesFolder;
        ScratchFolder = scratchFolder;
        DeepVerificationRoot = deepVerificationRoot;
        PauseController = pauseController;
        JobStore = jobStore;
        WizardTaskStore = wizardTaskStore;
    }

    public static async Task<MasterHttpHostFixture> StartAsync()
    {
        var tmp = new TempDirectory();
        var submitFolder = Path.Combine(tmp.Root, "submit");
        var jobsRoot = Path.Combine(tmp.Root, "jobs");
        var endpointJobs = Path.Combine(tmp.Root, "endpoint-jobs");
        var firebirdEndpointJobs = Path.Combine(tmp.Root, "firebird-endpoint-jobs");
        var profilesFolder = Path.Combine(tmp.Root, "profiles");
        var scratchFolder = Path.Combine(tmp.Root, "scratch");
        var deepVerificationRoot = Path.Combine(tmp.Root, "deep-verification");
        Directory.CreateDirectory(submitFolder);
        Directory.CreateDirectory(jobsRoot);
        Directory.CreateDirectory(endpointJobs);
        Directory.CreateDirectory(firebirdEndpointJobs);
        Directory.CreateDirectory(profilesFolder);
        Directory.CreateDirectory(scratchFolder);
        Directory.CreateDirectory(deepVerificationRoot);

        var clock = new SystemClock();
        var jobStore = new FileSystemJobStore(jobsRoot, clock);
        var jobGroupStore = new FileSystemJobGroupStore(jobsRoot, clock);
        var pauseController = new InMemoryJobPauseController();
        var fs = new SystemFileSystem();
        var manifestWriter = new JsonlManifestWriter();
        var endpointJobRoots = EndpointJobRootMap.FromDictionary(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["firebird"] = firebirdEndpointJobs,
                ["aegis"] = endpointJobs
            });
        var options = new MasterServiceOptions
        {
            SubmitFolder = submitFolder,
            JobsRoot = jobsRoot,
            ServiceConfigPath = Path.Combine(tmp.Root, "service.json"),
            ServiceCommandLine = "AegisSync.Service --role master --pairing-key <redacted>",
            MasterHttpUrl = "http://127.0.0.1:0",
            EndpointJobsFolder = endpointJobs,
            EndpointJobRoots = endpointJobRoots,
            EndpointSymmetricExecutionActive = true,
            ProfilesFolder = profilesFolder,
            ScratchFolder = scratchFolder,
            ReadyMarkerSigningEnabled = true,
            MasterId = "test-master",
            EndpointId = "test-endpoint",
            KeyId = "test-key"
        };
        var runtimeConfigurationStore = new RuntimeConfigurationStore(
            options.ServiceConfigPath,
            new RuntimeConfigurationDto());
        var wizardWorkspace = new WizardWorkspaceOptions(
            jobsRoot,
            scratchFolder,
            endpointJobs,
            profilesFolder,
            deepVerificationRoot);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(o =>
        {
            // Kestrel disallows ListenLocalhost(0); bind 127.0.0.1:0 explicitly for ephemeral ports.
            o.Listen(System.Net.IPAddress.Loopback, 0);
        });
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IClock>(clock);
        builder.Services.AddSingleton<IJobStore>(jobStore);
        builder.Services.AddSingleton<IJobGroupStore>(jobGroupStore);
        builder.Services.AddSingleton<IFileSystem>(fs);
        builder.Services.AddSingleton<ISyncPlanReader>(new JsonSyncPlanReader());
        builder.Services.AddSingleton<ISyncPlanWriter>(new JsonSyncPlanWriter());
        builder.Services.AddSingleton<IManifestReader>(new JsonlManifestReader());
        builder.Services.AddSingleton<IManifestWriter>(manifestWriter);
        builder.Services.AddSingleton<IProfileRepository>(new JsonProfileRepository());
        builder.Services.AddSingleton<IJobPauseController>(pauseController);
        builder.Services.AddSingleton<IPlanSafetyGuard>(new SuspiciousBatchPlanSafetyGuard(runtimeConfigurationStore));
        builder.Services.AddSingleton<ISetupDataCleaner, FileSystemSetupDataCleaner>();
        builder.Services.AddSingleton(new ScanService(
            new FileSystemReader(),
            new StreamingSha256HashCalculator(),
            manifestWriter,
            clock));
        builder.Services.AddSingleton<IEndpointPreparationWorker, LocalEndpointPreparationWorker>();
        builder.Services.AddSingleton<IEndpointRunPreparationWorker, LocalEndpointRunPreparationWorker>();
        var destinationSpaceScheduler = new DestinationSpaceScheduler(fs, runtimeConfigurationStore);
        builder.Services.AddSingleton(destinationSpaceScheduler);
        builder.Services.AddSingleton(runtimeConfigurationStore);
        builder.Services.AddSingleton(new PreflightService(fs, destinationSpaceScheduler));
        builder.Services.AddSingleton(new DeepVerificationService(
            new FileSystemReader(),
            new StreamingSha256HashCalculator(),
            clock));
        var mdWriter = new MarkdownReportWriter();
        var jsonWriter = new JsonReportWriter();
        builder.Services.AddSingleton<IDeepVerificationMarkdownReportWriter>(mdWriter);
        builder.Services.AddSingleton<IDeepVerificationJsonReportWriter>(jsonWriter);
        builder.Services.AddSingleton<IDeepVerificationReportStore>(new FileSystemDeepVerificationReportStore());
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(new OrchestratorServiceOptions());
        builder.Services.AddSingleton(wizardWorkspace);
        builder.Services.AddSingleton<IEndpointManifestImporter, EndpointManifestImporter>();
        builder.Services.AddSingleton<RunPreparationDirector>();
        var wizardTaskStore = new FileSystemWizardTaskStore(wizardWorkspace.TasksRoot);
        var submitQueue = new FileSubmitQueue(submitFolder);
        builder.Services.AddSingleton<IWizardTaskStore>(wizardTaskStore);
        builder.Services.AddSingleton<ISubmitPlanReferenceReader>(submitQueue);
        builder.Services.AddSingleton<WizardEngineService>();
        builder.Services.AddSingleton<WizardTaskService>();
        builder.Services.AddSingleton<SetupDataResetService>();
        builder.Services.AddHostedService<WizardTaskHostedService>();

        var app = builder.Build();
        MasterHttpEndpoints.MapAll(app);
        MasterEngineEndpoints.MapAll(app);
        MasterSetupEndpoints.MapAll(app);
        MasterConfigurationEndpoints.MapAll(app);
        await app.StartAsync();

        // Resolve the bound port.
        var server = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>();
        var addressesFeature = server.Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>();
        var address = addressesFeature!.Addresses.First();

        return new MasterHttpHostFixture(
            app, tmp, address, submitFolder, jobsRoot, options.ServiceConfigPath, endpointJobs,
            endpointJobRoots.RootsByEndpointId,
            profilesFolder, scratchFolder, deepVerificationRoot, pauseController, jobStore, wizardTaskStore);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _tmp.Dispose();
    }
}
