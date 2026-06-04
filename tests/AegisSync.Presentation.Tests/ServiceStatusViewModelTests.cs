namespace AegisSync.Presentation.Tests;

public sealed class ServiceStatusViewModelTests
{
    [Fact]
    public async Task Refresh_HealthOk_MovesToOkState()
    {
        var client = new FakeOrchestratorControlClient();
        var vm = new ServiceStatusViewModel(client);
        await vm.RefreshAsync();
        Assert.Equal(OrchestratorConnectionState.Ok, vm.OrchestratorState);
        Assert.Contains("orchestrator", vm.OrchestratorMessage);
        Assert.Contains("endpoints", vm.OrchestratorMessage);
        Assert.NotNull(vm.LastSuccessAt);
    }

    [Fact]
    public async Task Refresh_HealthUnreachable_MovesToDisconnectedAndCarriesMessage()
    {
        var client = new FakeOrchestratorControlClient { ThrowOnHealth = true };
        var vm = new ServiceStatusViewModel(client);
        await vm.RefreshAsync();
        Assert.Equal(OrchestratorConnectionState.Disconnected, vm.OrchestratorState);
        Assert.False(string.IsNullOrEmpty(vm.OrchestratorMessage));
    }

    [Fact]
    public async Task Refresh_HealthNotOk_MovesToDegraded()
    {
        var client = new FakeOrchestratorControlClient { Health = new OrchestratorHealth("starting", "orchestrator", "0.8 beta") };
        var vm = new ServiceStatusViewModel(client);
        await vm.RefreshAsync();
        Assert.Equal(OrchestratorConnectionState.Degraded, vm.OrchestratorState);
    }
}
