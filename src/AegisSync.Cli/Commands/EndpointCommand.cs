namespace AegisSync.Cli.Commands;

public static class EndpointCommand
{
    public static Command Build(EndpointService endpoint, EndpointRunner runner)
    {
        var cmd = new Command("endpoint", "Endpoint-role commands (AEGIS side).");
        cmd.Add(EndpointProcessOnceCommand.Build(endpoint));
        cmd.Add(EndpointRunCommand.Build(runner));
        return cmd;
    }
}
