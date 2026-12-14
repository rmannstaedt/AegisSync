using System.Text.Json;
using AegisSync.Application;
using AegisSync.Domain;
using AegisSync.Infrastructure;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf.Tests;

// Verifies run preparation view model smoke behavior against its callers' expectations.
public sealed class RunPreparationViewModelSmokeTests
{
    [UiFact]
    public async Task CompareStep_RunPreparationAsync_PreparesSmokeJobThroughRealServices()
    {
        await using var harness = await AegisSyncProcessHarness.StartAsync();
        Directory.CreateDirectory(harness.Left);
        Directory.CreateDirectory(harness.Right);
        await File.WriteAllTextAsync(Path.Combine(harness.Left, "hello.txt"), "hello from ui");
        using var client = new HttpOrchestratorControlClient(harness.OrchestratorUrl);
        await client.SaveProfileAsync(new SaveProfileRequestDto(
            "smoke-test-job",
            new ProfileDto(
                SchemaVersion: "1",
                Id: "smoke-test-job",
                Name: "Smoke test job",
                FolderPairs:
                [
                    new FolderPairDto(
                        "pair-1", "Pair 1", true,
                        harness.Left, harness.Right,
                        null, null,
                        "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                        "ReportOnly", "LeaveUnresolved")
                ],
                Endpoints: [])));
        var vm = new CompareStepViewModel(client);

        var result = await vm.RunPreparationAsync(new RunPreparationRequestDto(
            JobName: "Smoke test job",
            FolderPairs:
            [
                new RunPreparationFolderPairDto(
                    "pair-1",
                    "Pair 1",
                    IsEnabled: true,
                    harness.Left,
                    harness.Right,
                    LeftEndpointId: null,
                    RightEndpointId: null,
                    "OneWayLeftToRight",
                    "Checksum")
            ],
            JobDefinitionName: "smoke-test-job"));

        var plan = Assert.Single(result.Plans);
        Assert.Equal(1, plan.CopyNew);
        var pairResult = Assert.Single(result.PairResults);
        Assert.Equal("Planned", pairResult.Status);
    }

    [UiFact]
    public async Task CompareStep_SynchroniseSettlesBothDirectionsThroughRealServices()
    {
        const string definition = "two-way-smoke";
        const string job = "Two-way smoke";
        const string pair = "pair-1";
        var ct = TestContext.Current.CancellationToken;
        await using var harness = await AegisSyncProcessHarness.StartAsync(ct);
        Directory.CreateDirectory(harness.Left);
        Directory.CreateDirectory(harness.Right);
        await File.WriteAllTextAsync(Path.Combine(harness.Left, "left.txt"), "from left", ct);
        await File.WriteAllTextAsync(Path.Combine(harness.Right, "right.txt"), "from right", ct);
        using var client = new HttpOrchestratorControlClient(harness.OrchestratorUrl);
        var saved = await client.SaveProfileAsync(new(definition, new ProfileDto("1", definition, job,
            [new(pair, "Pair 1", true, harness.Left, harness.Right, null, null,
                "TwoWay", "Checksum", "ModifiedAndNewFilesOnly", "ReportOnly", "LeaveUnresolved")], [])), ct);
        var vm = new CompareStepViewModel(client);

        var prepared = await vm.RunPreparationAsync(new(job,
            [new(pair, "Pair 1", true, harness.Left, harness.Right, null, null, "TwoWay", "Checksum")],
            definition, saved.DefinitionId), ct);
        Assert.True(prepared.Plans.Count == 1, string.Join(" ", prepared.PairResults.Select(result => result.FailureMessage)));
        var plan = prepared.Plans[0];
        Assert.True(plan.IsInitialTwoWayComparison);
        var approved = await client.SavePlanApprovalsAsync(new(plan.PlanPath, [], plan.PlanRevision,
            [new("left.txt", false, nameof(TwoWayChoice.LeftToRight)), new("right.txt", false, nameof(TwoWayChoice.RightToLeft))]), ct);
        var submission = await client.SubmitGroupAsync(new(
            [new(approved.PlanPath, pair, "Pair 1", JobDefinitionName: definition, JobName: job,
                PlanRevision: approved.PlanRevision)], Guid.NewGuid()), ct);
        var run = Assert.Single(submission.Children);
        await harness.WaitForJobAsync(run.RunId, JobStatus.Completed, ct);

        Assert.Equal("from left", await File.ReadAllTextAsync(Path.Combine(harness.Right, "left.txt"), ct));
        Assert.Equal("from right", await File.ReadAllTextAsync(Path.Combine(harness.Left, "right.txt"), ct));
        var reportPath = Path.Combine(harness.OrchestratorJobs, run.RunId, "reports", "report.json");
        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(reportPath, ct));
        Assert.False(string.IsNullOrWhiteSpace(report.RootElement.GetProperty("baselineGeneration").GetString()));

        await JobsViewDefinitionTests.RunOnStaThreadAsync(async () =>
        {
            var details = new JobDetailsViewModel(client);
            var view = new Views.JobsView { DataContext = new JobsListViewModel(client, details) };
            var button = Assert.IsType<System.Windows.Controls.Button>(view.FindName("RunAgainButton"));
            await details.LoadGroupAsync(submission.GroupId, ct);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal(System.Windows.Visibility.Visible, button.Visibility);
            Assert.Same(details.RunAgainCommand, button.Command);
            Assert.True(button.IsEnabled);
            string? selected = null;
            details.RunAgainRequested += (_, id) => selected = id;
            await details.RunAgainCommand.ExecuteAsync(null);
            Assert.Equal(submission.GroupId, selected);
            var next = new NewJobWizardViewModel(client);
            await next.LoadJobDefinitionAsync(selected!, ct);
            Assert.Equal(WizardStep.PlanReview, next.CurrentStep);
            Assert.Single(next.PairsStep.JobPairs);
            Assert.Null(next.LastSubmittedRunId);
        });
    }
}
