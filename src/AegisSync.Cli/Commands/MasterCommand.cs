namespace AegisSync.Cli.Commands;

public static class MasterCommand
{
    public static Command Build(Func<IReadyMarkerTrustService, MasterStagingService> stagingFactory)
    {
        var cmd = new Command("master", "Master-role commands (FIREBIRD side).");
        cmd.Add(MasterStageFileCommand.Build(stagingFactory));
        cmd.Add(MasterReadResultCommand.Build());
        return cmd;
    }
}
