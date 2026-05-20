namespace AegisSync.Presentation.Tests;

public sealed class JobsListViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Refresh_SplitsRunningFromRecentByJobStatus()
    {
        var client = new FakeMasterControlClient();
        client.Jobs.Add(new JobSummaryDto("run-1", Now, Now, JobStatus.Running, @"C:\Jobs\run-1"));
        client.Jobs.Add(new JobSummaryDto("run-2", Now.AddMinutes(-5), Now, JobStatus.Completed, @"C:\Jobs\run-2"));
        client.Jobs.Add(new JobSummaryDto("run-3", Now.AddMinutes(-10), Now, JobStatus.Cancelled, @"C:\Jobs\run-3"));

        var vm = new JobsListViewModel(client);
        await vm.RefreshAsync();

        Assert.Equal(["run-1"], vm.Running.Select(r => r.RunId).ToArray());
        Assert.Equal(["run-2", "run-3"], vm.Recent.Select(r => r.RunId).ToArray());
        Assert.False(vm.IsLoading);
    }

    [Fact]
    public async Task Refresh_OrdersByCreatedAtDescending()
    {
        var client = new FakeMasterControlClient();
        client.Jobs.Add(new JobSummaryDto("old", Now.AddHours(-2), Now, JobStatus.Completed, "f"));
        client.Jobs.Add(new JobSummaryDto("new", Now, Now, JobStatus.Completed, "f"));

        var vm = new JobsListViewModel(client);
        await vm.RefreshAsync();

        Assert.Equal(["new", "old"], vm.Recent.Select(r => r.RunId).ToArray());
    }
}
