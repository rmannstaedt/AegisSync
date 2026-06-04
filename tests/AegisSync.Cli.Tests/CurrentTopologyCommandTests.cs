namespace AegisSync.Cli.Tests;

public sealed class CurrentTopologyCommandTests
{
    [Fact]
    public void OrchestratorCommandExposesPreferredOrchestratorSubcommands()
    {
        var command = OrchestratorCommand.Build(_ => throw new NotSupportedException());

        Assert.Equal("orchestrator", command.Name);
        Assert.Contains("Orchestrator-role", command.Description ?? "", StringComparison.Ordinal);
        Assert.Contains(command.Subcommands, c => c.Name == "stage-file");
        Assert.Contains(command.Subcommands, c => c.Name == "read-result");
    }

    [Fact]
    public void MasterCommandRemainsCompatibilityAliasForOrchestratorSubcommands()
    {
        var command = MasterCommand.Build(_ => throw new NotSupportedException());

        Assert.Equal("master", command.Name);
        Assert.Contains("compatibility", command.Description ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains(command.Subcommands, c => c.Name == "stage-file");
        Assert.Contains(command.Subcommands, c => c.Name == "read-result");
    }

    [Fact]
    public void EndpointCommandCurrentlyExposesEndpointRoleSubcommands()
    {
        var command = EndpointCommand.Build(_ => throw new NotSupportedException());

        Assert.Equal("endpoint", command.Name);
        Assert.Contains(command.Subcommands, c => c.Name == "process-once");
        Assert.Contains(command.Subcommands, c => c.Name == "run");
    }
}
