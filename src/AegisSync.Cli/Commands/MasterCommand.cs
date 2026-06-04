namespace AegisSync.Cli.Commands;

public static class MasterCommand
{
    public static Command Build(Func<IReadyMarkerTrustService, MasterStagingService> stagingFactory)
    {
        var cmd = new Command("master", "Compatibility alias for orchestrator-role commands.");
        cmd.Add(MasterStageFileCommand.Build(stagingFactory, "Master compatibility role"));
        cmd.Add(MasterReadResultCommand.Build("Master compatibility role"));
        return cmd;
    }
}
