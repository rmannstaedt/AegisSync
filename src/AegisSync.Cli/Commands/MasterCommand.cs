namespace AegisSync.Cli.Commands;

public static class MasterCommand
{
    public static Command Build(MasterStagingService staging)
    {
        var cmd = new Command("master", "Master-role commands (FIREBIRD side).");
        cmd.Add(MasterStageFileCommand.Build(staging));
        cmd.Add(MasterReadResultCommand.Build());
        return cmd;
    }
}
