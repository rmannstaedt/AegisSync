namespace AegisSync.Presentation.Tests;

public sealed class SettingsViewModelTests
{
    [Fact]
    public async Task ClearAll_ClearsServiceData()
    {
        var client = new FakeMasterControlClient();
        client.Jobs.Add(new JobSummaryDto(
            "run-1",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            JobStatus.Completed,
            @"C:\jobs\run-1"));
        var vm = new SettingsViewModel(client);
        var cleared = false;
        vm.DataCleared += (_, _) => cleared = true;

        await vm.ClearAllAsync();

        Assert.Equal(1, client.ClearAllDataCalls);
        Assert.True(cleared);
        Assert.Contains("Clear complete", vm.StatusMessage);
        Assert.Null(vm.ErrorMessage);
    }
}
