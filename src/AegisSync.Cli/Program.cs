using AegisSync.Cli.Commands;

var hashCalculator = new StreamingSha256HashCalculator();
var clock = new SystemClock();
var manifestReader = new JsonlManifestReader();
var planWriter = new JsonSyncPlanWriter();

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

return await rootCommand.Parse(args).InvokeAsync();
