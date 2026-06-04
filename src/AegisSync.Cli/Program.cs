using AegisSync.Cli.Commands;

var hashCalculator = new StreamingSha256HashCalculator();
var clock = new SystemClock();
var manifestReader = new JsonlManifestReader();
var planReader = new JsonSyncPlanReader();
var planWriter = new JsonSyncPlanWriter();
var profileRepo = new JsonProfileRepository();
var fs = new SystemFileSystem();
var destinationSpaceScheduler = new DestinationSpaceScheduler(fs);
var preflightService = new PreflightService(fs, destinationSpaceScheduler);
var deepVerificationService = new DeepVerificationService(
    new FileSystemReader(),
    hashCalculator,
    clock);
var jobRoot = FileSystemJobStore.DefaultRoot;
var jobStore = new FileSystemJobStore(jobRoot, clock);
var localExecutor = new LocalSyncExecutor(fs, hashCalculator, clock);
var reportBuilder = new ReportBuilder(clock);
var mdReportWriter = new MarkdownReportWriter();
var jsonReportWriter = new JsonReportWriter();
var planSafetyGuard = new SuspiciousBatchPlanSafetyGuard();

var markerWriter = new JsonReadyMarkerWriter();
var markerReader = new JsonReadyMarkerReader();
var endpointResultWriter = new JsonEndpointResultWriter();
var endpointResultReader = new JsonEndpointResultReader();
var abandonedReader = new JsonAbandonedRecordReader();
var claimEventLog = new JsonlEndpointClaimEventLog();
var endpointRegistry = new InMemoryEndpointOperationRegistry();

var scanService = new ScanService(
    new FileSystemReader(),
    hashCalculator,
    new JsonlManifestWriter(),
    clock);

var rootCommand = new RootCommand("AegisSync — verified file synchronization");
rootCommand.Add(ScanCommand.Build(scanService));
rootCommand.Add(InspectFileCommand.Build(hashCalculator));
rootCommand.Add(CompareCommand.Build(manifestReader));
rootCommand.Add(PlanCommand.Build(manifestReader, planWriter, clock));
rootCommand.Add(ProfileCommand.Build(profileRepo));
rootCommand.Add(PreflightCommand.Build(profileRepo, planReader, preflightService, jobRoot));
rootCommand.Add(VerifyCommand.Build(profileRepo, deepVerificationService, mdReportWriter, jsonReportWriter));
rootCommand.Add(ExecuteCommand.Build(
    planReader,
    jobStore,
    localExecutor,
    trust =>
    {
        var staging = new MasterStagingService(fs, markerWriter, clock, trust);
        var inner = new StagedTransferExecutor(fs, staging, endpointResultReader, clock, endpointClaimLog: claimEventLog);
        return new ResumableStagedExecutor(inner, clock);
    },
    reportBuilder,
    mdReportWriter,
    jsonReportWriter,
    planSafetyGuard,
    destinationSpaceScheduler));
rootCommand.Add(ReportCommand.Build(jobStore, reportBuilder, mdReportWriter, jsonReportWriter));
rootCommand.Add(OrchestratorCommand.Build(trust => new MasterStagingService(fs, markerWriter, clock, trust)));
rootCommand.Add(MasterCommand.Build(trust => new MasterStagingService(fs, markerWriter, clock, trust)));
rootCommand.Add(EndpointCommand.Build(trust =>
{
    var endpointService = new EndpointService(
        fs, hashCalculator, markerReader, endpointResultWriter, claimEventLog, endpointRegistry, clock, trust);
    return (endpointService, new EndpointRunner(endpointService));
}));
rootCommand.Add(SubmitCommand.Build(planReader, planSafetyGuard));
rootCommand.Add(StatusCommand.Build(clock));
rootCommand.Add(AbandonedCommand.Build(abandonedReader));
rootCommand.Add(PairingCommand.Build());

return await rootCommand.Parse(args).InvokeAsync();
