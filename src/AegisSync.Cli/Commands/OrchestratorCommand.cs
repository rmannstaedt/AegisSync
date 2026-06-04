namespace AegisSync.Cli.Commands;

public static class OrchestratorCommand
{
    public static Command Build(Func<IReadyMarkerTrustService, MasterStagingService> stagingFactory)
    {
        var cmd = new Command("orchestrator", "Orchestrator-role commands.");
        cmd.Add(MasterStageFileCommand.Build(stagingFactory, "Orchestrator role"));
        cmd.Add(MasterReadResultCommand.Build("Orchestrator role"));
        return cmd;
    }
}
