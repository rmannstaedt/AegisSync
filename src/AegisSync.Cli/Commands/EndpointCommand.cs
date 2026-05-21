namespace AegisSync.Cli.Commands;

public static class EndpointCommand
{
    public static Command Build(Func<IReadyMarkerTrustService, (EndpointService Endpoint, EndpointRunner Runner)> endpointFactory)
    {
        var cmd = new Command("endpoint", "Endpoint-role commands (AEGIS side).");
        cmd.Add(EndpointProcessOnceCommand.Build(endpointFactory));
        cmd.Add(EndpointRunCommand.Build(endpointFactory));
        return cmd;
    }
}
