namespace AegisSync.Presentation.Tests;

// Checks connection state for reachable and unavailable orchestrators.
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
        Assert.Contains("configured spools", vm.OrchestratorMessage);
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
        var client = new FakeOrchestratorControlClient { Health = new OrchestratorHealth("starting", "orchestrator", "0.93 beta") };
        var vm = new ServiceStatusViewModel(client);
        await vm.RefreshAsync();
        Assert.Equal(OrchestratorConnectionState.Degraded, vm.OrchestratorState);
    }

    [Fact]
    public async Task Refresh_HealthRecovering_MovesToRecoveringAndCarriesMessage()
    {
        var client = new FakeOrchestratorControlClient
        {
            Health = new OrchestratorHealth(
                "ok",
                "orchestrator",
                "0.93 beta",
                RecoveryStatus: "recovering",
                RecoveryMessage: "Recovering previous jobs.")
        };
        var vm = new ServiceStatusViewModel(client);

        await vm.RefreshAsync();

        Assert.Equal(OrchestratorConnectionState.Recovering, vm.OrchestratorState);
        Assert.Contains("Recovering previous jobs.", vm.OrchestratorMessage);
    }

    [Fact]
    public async Task Refresh_HealthRecoveryFailed_MovesToDegradedAndCarriesMessage()
    {
        var client = new FakeOrchestratorControlClient
        {
            Health = new OrchestratorHealth(
                "ok",
                "orchestrator",
                "0.93 beta",
                RecoveryStatus: "failed",
                RecoveryMessage: "Recovery failed.")
        };
        var vm = new ServiceStatusViewModel(client);

        await vm.RefreshAsync();

        Assert.Equal(OrchestratorConnectionState.Degraded, vm.OrchestratorState);
        Assert.Contains("Recovery failed.", vm.OrchestratorMessage);
    }
}
