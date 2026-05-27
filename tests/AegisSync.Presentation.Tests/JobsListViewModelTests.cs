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

    [Fact]
    public async Task SelectingJob_LoadsDetailsViewModel()
    {
        var client = new FakeMasterControlClient();
        client.Jobs.Add(new JobSummaryDto("run-1", Now, Now, JobStatus.Running, @"C:\Jobs\run-1"));
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1", JobStatus.Running, Now, Now, 1, 1, 0, 0, 0, 0, 0, 0, false, false);
        var details = new JobDetailsViewModel(client);
        var vm = new JobsListViewModel(client, details);

        await vm.RefreshAsync();
        vm.SelectedJob = vm.Running.Single();

        await WaitUntilAsync(() => details.Status is not null);
        Assert.Equal("run-1", details.RunId);
        Assert.Equal(JobStatus.Running, details.Status?.Status);
    }

    [Fact]
    public async Task FastSelectionChange_CancelsStaleDetailsLoad()
    {
        var client = new FakeMasterControlClient();
        client.Jobs.Add(new JobSummaryDto("run-1", Now, Now, JobStatus.Running, @"C:\Jobs\run-1"));
        client.Jobs.Add(new JobSummaryDto("run-2", Now.AddMinutes(-1), Now, JobStatus.Running, @"C:\Jobs\run-2"));
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1", JobStatus.Running, Now, Now, 1, 1, 0, 0, 0, 0, 0, 0, false, false);
        client.JobStatuses["run-2"] = new JobStatusDto(
            "run-2", JobStatus.Running, Now, Now, 1, 1, 0, 0, 0, 0, 0, 0, false, false);
        client.JobStatusDelayGates["run-1"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.JobStatusRequestedSignals["run-1"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var details = new JobDetailsViewModel(client);
        var vm = new JobsListViewModel(client, details);

        await vm.RefreshAsync();
        vm.SelectedJob = vm.Running.Single(j => j.RunId == "run-1");
        await client.JobStatusRequestedSignals["run-1"].Task.WaitAsync(TimeSpan.FromSeconds(2));

        vm.SelectedJob = vm.Running.Single(j => j.RunId == "run-2");

        await WaitUntilAsync(() => details.RunId == "run-2" && details.Status?.RunId == "run-2");
        Assert.Contains("run-1", client.CancelledJobStatusRequests);
        Assert.Equal(@"C:\Jobs\run-2", details.JobFolder);
    }

    [Fact]
    public async Task Refresh_PreservesSelectedJobWhenItMovesBetweenRunningAndRecent()
    {
        var client = new FakeMasterControlClient();
        client.Jobs.Add(new JobSummaryDto("run-1", Now, Now, JobStatus.Running, @"C:\Jobs\run-1"));
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1", JobStatus.Running, Now, Now, 1, 1, 0, 0, 0, 0, 0, 0, false, false);
        var details = new JobDetailsViewModel(client);
        var vm = new JobsListViewModel(client, details);

        await vm.RefreshAsync();
        vm.SelectedJob = vm.Running.Single();
        await WaitUntilAsync(() => details.RunId == "run-1");

        client.Jobs.Clear();
        client.Jobs.Add(new JobSummaryDto("run-1", Now, Now.AddMinutes(1), JobStatus.Completed, @"C:\Jobs\run-1"));

        await vm.RefreshAsync();

        Assert.Empty(vm.Running);
        Assert.Single(vm.Recent);
        Assert.Equal("run-1", vm.SelectedJob?.RunId);
        Assert.Equal(JobStatus.Completed, vm.SelectedJob?.Status);
        Assert.Equal("run-1", details.RunId);
    }

    [Fact]
    public async Task Refresh_ShowsGroupAndHidesGroupedChildRuns()
    {
        var client = new FakeMasterControlClient();
        client.Jobs.Add(new JobSummaryDto("child-1", Now, Now, JobStatus.Running, @"C:\Jobs\child-1"));
        client.Jobs.Add(new JobSummaryDto("other", Now.AddMinutes(-1), Now, JobStatus.Completed, @"C:\Jobs\other"));
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            Now.AddMinutes(1),
            Now.AddMinutes(1),
            JobStatus.Running,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto(
                    "child-1",
                    "plan.json",
                    @"H:\Jobs",
                    "photos",
                    "Photos",
                    JobStatus.Running,
                    @"C:\Jobs\child-1",
                    Now)
            ],
            DisplayName: "Photos backup",
            JobDefinitionName: "photos-backup"));

        var vm = new JobsListViewModel(client);
        await vm.RefreshAsync();

        var row = Assert.Single(vm.Running);
        Assert.Equal("group-1", row.RunId);
        Assert.True(row.IsGroup);
        Assert.Equal("Photos backup", row.DisplayName);
        Assert.Equal(["other"], vm.Recent.Select(r => r.RunId).ToArray());
    }

    [Fact]
    public async Task SelectingGroup_LoadsChildProgressStreams()
    {
        var client = new FakeMasterControlClient();
        var group = new JobGroupSummaryDto(
            "group-1",
            Now,
            Now,
            JobStatus.Running,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto(
                    "child-1",
                    "plan.json",
                    @"H:\Jobs",
                    "photos",
                    "Photos",
                    JobStatus.Running,
                    @"C:\Jobs\child-1",
                    Now)
            ],
            DisplayName: "Photos backup",
            JobDefinitionName: "photos-backup");
        client.JobGroups.Add(group);
        var details = new JobDetailsViewModel(client);
        var vm = new JobsListViewModel(client, details);

        await vm.RefreshAsync();
        vm.SelectedJob = vm.Running.Single();

        await WaitUntilAsync(() => details.GroupChildren.Count == 1);
        Assert.True(details.IsGroup);
        Assert.Equal("group-1", details.RunId);
        Assert.Equal("Photos backup", details.DisplayNameText);
        Assert.Equal("Photos", details.GroupChildren.Single().DisplayName);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(2);
        while (!condition() && DateTimeOffset.UtcNow < deadline)
            await Task.Delay(10);
        Assert.True(condition());
    }
}
