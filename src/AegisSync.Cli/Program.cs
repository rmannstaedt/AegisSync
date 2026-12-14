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
var diagnosticStore = new FileSystemJobStore(FileSystemJobStore.DefaultDiagnosticRoot, clock, JobOwner.Diagnostic);
var localExecutor = new LocalSyncExecutor(fs, hashCalculator, clock);
var reportBuilder = new ReportBuilder(clock);
var mdReportWriter = new MarkdownReportWriter();
var jsonReportWriter = new JsonReportWriter();
var planSafetyGuard = new SuspiciousBatchPlanSafetyGuard();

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
var diagnosticExecute = ExecuteCommand.Build(
    planReader,
    diagnosticStore,
    localExecutor,
    reportBuilder,
    mdReportWriter,
    jsonReportWriter,
    planSafetyGuard,
    destinationSpaceScheduler, clock, fs);
rootCommand.Add(diagnosticExecute);
rootCommand.Add(ReportCommand.Build(jobStore, reportBuilder, mdReportWriter, jsonReportWriter, clock, diagnosticStore));
rootCommand.Add(SubmitCommand.Build(planReader, planSafetyGuard));
rootCommand.Add(StatusCommand.Build(clock));
rootCommand.Add(MaintenanceCommand.Build());
rootCommand.Add(PairingCommand.Build());

var parsed = rootCommand.Parse(args);
// Let diagnostic execution finish its durable cancellation report after receiving Ctrl+C.
var invocation = parsed.CommandResult.Command == diagnosticExecute
    ? new InvocationConfiguration { ProcessTerminationTimeout = Timeout.InfiniteTimeSpan }
    : null;
return await parsed.InvokeAsync(invocation);
