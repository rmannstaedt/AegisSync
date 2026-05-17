using AegisSync.Cli.Commands;

var scanService = new ScanService(
    new FileSystemReader(),
    new JsonlManifestWriter(),
    new SystemClock());

var rootCommand = new RootCommand("AegisSync — verified file synchronization");
rootCommand.Add(ScanCommand.Build(scanService));

return await rootCommand.Parse(args).InvokeAsync();
