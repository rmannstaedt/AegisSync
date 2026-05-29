namespace AegisSync.Presentation.Tests;

public sealed class ServiceStatusViewModelTests
{
    [Fact]
    public async Task Refresh_HealthOk_MovesToOkState()
    {
        var client = new FakeMasterControlClient();
        var vm = new ServiceStatusViewModel(client);
        await vm.RefreshAsync();
        Assert.Equal(MasterConnectionState.Ok, vm.MasterState);
        Assert.Contains("pairing", vm.MasterMessage);
        Assert.NotNull(vm.LastSuccessAt);
    }

    [Fact]
    public async Task Refresh_HealthUnreachable_MovesToDisconnectedAndCarriesMessage()
    {
        var client = new FakeMasterControlClient { ThrowOnHealth = true };
        var vm = new ServiceStatusViewModel(client);
        await vm.RefreshAsync();
        Assert.Equal(MasterConnectionState.Disconnected, vm.MasterState);
        Assert.False(string.IsNullOrEmpty(vm.MasterMessage));
    }

    [Fact]
    public async Task Refresh_HealthNotOk_MovesToDegraded()
    {
        var client = new FakeMasterControlClient { Health = new MasterHealth("starting", "master", "8.0.0") };
        var vm = new ServiceStatusViewModel(client);
        await vm.RefreshAsync();
        Assert.Equal(MasterConnectionState.Degraded, vm.MasterState);
    }
}
