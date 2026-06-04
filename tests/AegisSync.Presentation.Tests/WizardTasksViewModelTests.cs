namespace AegisSync.Presentation.Tests;

public sealed class WizardTasksViewModelTests
{
    [Fact]
    public async Task Refresh_LoadsPersistedWizardTasksNewestFirst()
    {
        var client = new FakeMasterControlClient();
        var older = Task("task-old", "Scan", "Succeeded", DateTimeOffset.UtcNow.AddMinutes(-10));
        var newer = Task("task-new", "Plan", "Running", DateTimeOffset.UtcNow);
        client.WizardTasks.Add(older);
        client.WizardTasks.Add(newer);
        var vm = new WizardTasksViewModel(client);

        await vm.RefreshAsync();

        Assert.True(vm.HasTasks);
        Assert.Equal(["task-new", "task-old"], vm.Tasks.Select(t => t.TaskId).ToArray());
        Assert.True(vm.Tasks[0].CanCancel);
        Assert.Equal("Plan", vm.Tasks[0].Kind);
    }

    [Fact]
    public async Task CancelSelected_RequestsCancelAndUpdatesRow()
    {
        var client = new FakeMasterControlClient();
        var running = Task("task-running", "Scan", "Running", DateTimeOffset.UtcNow);
        client.WizardTasks.Add(running);
        var vm = new WizardTasksViewModel(client);
        await vm.RefreshAsync();
        vm.SelectedTask = vm.Tasks.Single();

        await vm.CancelSelectedAsync();

        Assert.Equal(["task-running"], client.WizardTaskCancelCalls);
        Assert.Equal("Cancelled", vm.SelectedTask!.Status);
        Assert.False(vm.SelectedTask.CanCancel);
    }

    [Fact]
    public async Task Refresh_DeepVerificationTask_ExposesReportPathAndProblemCount()
    {
        var client = new FakeMasterControlClient();
        client.WizardTasks.Add(new WizardTaskDto(
            "task-deep",
            "DeepVerification",
            "Succeeded",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            new WizardTaskProgressDto("Deep verification complete.", 2, 0, 0, null),
            ScanResult: null,
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            DeepVerificationResult: new DeepVerificationResultDto(
                "task-deep",
                @"C:\verify\task-deep",
                @"C:\verify\task-deep\deep-verification.md",
                @"C:\verify\task-deep\deep-verification.json",
                1,
                2,
                1,
                1,
                0,
                0,
                0,
                0,
                1)));
        var vm = new WizardTasksViewModel(client);

        await vm.RefreshAsync();

        var row = Assert.Single(vm.Tasks);
        Assert.Equal(@"C:\verify\task-deep\deep-verification.md", row.ResultPath);
        Assert.Equal(1, row.DeepVerificationProblems);
    }

    [Fact]
    public async Task Refresh_NoTasks_ClearsHasTasks()
    {
        var client = new FakeMasterControlClient();
        client.WizardTasks.Add(Task("task-old", "Scan", "Succeeded", DateTimeOffset.UtcNow));
        var vm = new WizardTasksViewModel(client);
        await vm.RefreshAsync();
        client.WizardTasks.Clear();

        await vm.RefreshAsync();

        Assert.False(vm.HasTasks);
        Assert.Empty(vm.Tasks);
    }

    private static WizardTaskDto Task(
        string id,
        string kind,
        string status,
        DateTimeOffset createdAt) =>
        new(
            TaskId: id,
            Kind: kind,
            Status: status,
            CreatedAt: createdAt,
            StartedAt: createdAt,
            CompletedAt: status is "Succeeded" or "Failed" or "Cancelled" ? createdAt.AddSeconds(1) : null,
            Progress: new WizardTaskProgressDto($"{kind} {status}", 3, 0, 123, @"dir\file.txt"),
            ScanResult: kind == "Scan" ? new ScanResultDto("scratch/scan.manifest.jsonl", 3, 0, 123) : null,
            PlanResult: kind == "Plan"
                ? new PlanResultDto("scratch/plan.json", "L", "R", "OneWayLeftToRight", "Checksum", 0, 0, 0, 0, 0, 0, [])
                : null,
            PreflightResult: null,
            ErrorMessage: null);
}
