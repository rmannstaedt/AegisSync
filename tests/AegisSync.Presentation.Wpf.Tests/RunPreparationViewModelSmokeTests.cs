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
    public async Task PreparationSummaryShowsProvenWorkAcrossFastAndDeepLaunches()
    {
        const string definition = "hash-summary";
        var ct = TestContext.Current.CancellationToken;
        await using var harness = await AegisSyncProcessHarness.StartAsync(ct);
        Directory.CreateDirectory(harness.Left);
        Directory.CreateDirectory(harness.Right);
        var left = Path.Combine(harness.Left, "keep.txt");
        var right = Path.Combine(harness.Right, "keep.txt");
        var extra = Path.Combine(harness.Right, "extra.txt");
        await File.WriteAllTextAsync(left, new string('a', 1000), ct);
        File.Copy(left, right);
        await File.WriteAllTextAsync(extra, "extra", ct);
        using var client = new HttpOrchestratorControlClient(harness.OrchestratorUrl);
        await client.SaveProfileAsync(new(definition, new ProfileDto("1", definition, "Hash summary",
            [new("pair-1", "Pair 1", true, harness.Left, harness.Right, null, null,
                "OneWayLeftToRight", "Fast", "ModifiedAndNewFilesOnly", "Delete", "LeaveUnresolved")], [])), ct);
        var profile = Assert.Single(await client.ListProfilesAsync(ct), item => item.Name == definition);

        await JobsViewDefinitionTests.RunOnStaThreadAsync(async () =>
        {
            var wizard = new NewJobWizardViewModel(client);
            await wizard.StartRunFromProfileAsync(profile, ct);
            var fast = wizard.CompareStep.PreparationResult!.Snapshot;
            Assert.Equal((0L, 0L), (fast.ContentFilesHashed, fast.ContentBytesHashed));
            Assert.DoesNotContain("hashed", wizard.PreparationSummaryText);

            await wizard.StartRunFromProfileWithDeepVerifyAsync(profile, ct);
            var deep = wizard.CompareStep.PreparationResult!.Snapshot;
            Assert.NotEqual(fast.RunId, deep.RunId);
            Assert.Equal((2L, 2000L), (deep.ContentFilesHashed, deep.ContentBytesHashed));
            Assert.Equal(1000, Assert.Single(deep.Endpoints, endpoint => endpoint.Side == "Left").ContentBytesHashed);
            Assert.Equal(1000, Assert.Single(deep.Endpoints, endpoint => endpoint.Side == "Right").ContentBytesHashed);
            Assert.Contains("2 files hashed", wizard.PreparationSummaryText);
            Assert.DoesNotContain("1 file hashed", wizard.PreparationSummaryText);
        });
        Assert.True(File.Exists(extra));
    }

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
                        "Ignore", "LeaveUnresolved")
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
    public async Task RefreshReviewRescansAndSubmitsOnlyIncludedFilesThroughRealServices()
    {
        const string definition = "refresh-smoke";
        const string job = "Review refresh smoke";
        var ct = TestContext.Current.CancellationToken;
        await using var harness = await AegisSyncProcessHarness.StartAsync(ct);
        Directory.CreateDirectory(harness.Left);
        Directory.CreateDirectory(harness.Right);
        var expired = Path.Combine(harness.Left, "expired.txt");
        await File.WriteAllTextAsync(expired, "before refresh", ct);
        await File.WriteAllTextAsync(Path.Combine(harness.Left, "skip.txt"), "skip me", ct);
        using var client = new HttpOrchestratorControlClient(harness.OrchestratorUrl);
        await client.SaveProfileAsync(new(definition, new ProfileDto("1", definition, job,
            [new("pair-1", "Pair 1", true, harness.Left, harness.Right, null, null,
                "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly", "Ignore", "LeaveUnresolved")], [])), ct);
        var summary = Assert.Single(await client.ListProfilesAsync(ct), item => item.Name == definition);

        await JobsViewDefinitionTests.RunOnStaThreadAsync(async () =>
        {
            var wizard = new NewJobWizardViewModel(client);
            await wizard.StartRunFromProfileAsync(summary, ct);
            var oldPath = Assert.Single(wizard.PlanReviewStep.Review.Plans).PlanPath;
            var skipRow = Assert.Single(wizard.PlanReviewStep.ReviewRows.OfType<FileSyncRowViewModel>(),
                row => row.RelativePath == "skip.txt");
            await wizard.ApplyReviewActionAsync([skipRow], ReviewActionChoice.Skip, ct);
            var view = new Views.NewJobView { DataContext = wizard };
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var button = Assert.IsType<System.Windows.Controls.Button>(view.FindName("RefreshReviewButton"));
            Assert.Equal(System.Windows.Visibility.Visible, button.Visibility);
            Assert.Same(wizard.RefreshReviewCommand, button.Command);
            Assert.True(button.IsEnabled);
            Assert.True(button.IsTabStop);

            File.Delete(expired);
            await File.WriteAllTextAsync(Path.Combine(harness.Left, "new.txt"), "added before refresh", ct);
            await wizard.RefreshReviewCommand.ExecuteAsync(null);

            Assert.NotEqual(oldPath, Assert.Single(wizard.PlanReviewStep.Review.Plans).PlanPath);
            Assert.DoesNotContain(wizard.PlanReviewStep.Actions, row => row.RelativePath == "expired.txt");
            Assert.True(wizard.PlanReviewStep.Actions.Single(row => row.RelativePath == "skip.txt").IsSkipped);
            Assert.True(wizard.PlanReviewStep.Actions.Single(row => row.RelativePath == "new.txt").IsIncluded);
            await wizard.SubmitAsync(ct);
            Assert.False(string.IsNullOrWhiteSpace(wizard.LastSubmittedRunId), wizard.SubmitMessage);
            await harness.WaitForJobAsync(wizard.LastSubmittedRunId!, JobStatus.Completed, ct);
            await wizard.RefreshReviewedRunExecutionAsync(ct);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var completion = Assert.IsType<System.Windows.Controls.TextBlock>(view.FindName("SubmitMessageText"));
            Assert.Equal("Run succeeded.", completion.Text);
            Assert.Equal(18, completion.FontSize);
            Assert.False(File.Exists(Path.Combine(harness.Right, "skip.txt")));
            Assert.Equal("added before refresh", await File.ReadAllTextAsync(Path.Combine(harness.Right, "new.txt"), ct));
            var report = Assert.IsType<RunReport>(await client.GetReportAsync(wizard.LastSubmittedRunId!, ct));
            var skipped = Assert.Single(report.Actions, row => row.RelativePath == "skip.txt");
            Assert.Equal(SyncActionType.CopyNew, skipped.Type);
            Assert.Equal(ActionState.Skipped, skipped.FinalState);
            Assert.Equal(System.Windows.Visibility.Collapsed, button.Visibility);
        });
    }

    [UiFact]
    public async Task ReviewOverridesOneWayDefaultAndKeepsChoicesThroughRefresh()
    {
        const string definition = "direction-smoke";
        const string pair = "pair-1";
        var ct = TestContext.Current.CancellationToken;
        await using var harness = await AegisSyncProcessHarness.StartAsync(ct);
        Directory.CreateDirectory(harness.Left);
        Directory.CreateDirectory(Path.Combine(harness.Right, "album", "reviewed-empty"));
        await File.WriteAllTextAsync(Path.Combine(harness.Left, "default.txt"), "default direction", ct);
        await File.WriteAllTextAsync(Path.Combine(harness.Left, "skip.txt"), "skip me", ct);
        await File.WriteAllTextAsync(Path.Combine(harness.Left, "gone.txt"), "gone after refresh", ct);
        await File.WriteAllTextAsync(Path.Combine(harness.Right, "album", "reverse.txt"), "reverse direction", ct);
        await File.WriteAllTextAsync(Path.Combine(harness.Right, "album", "hidden.txt"), "hidden by Review filter", ct);
        await File.WriteAllTextAsync(Path.Combine(harness.Right, "unchanged.txt"), "keep receiver-only file", ct);
        using var client = new HttpOrchestratorControlClient(harness.OrchestratorUrl);
        await client.SaveProfileAsync(new(definition, new ProfileDto("1", definition, "Review directions",
            [new(pair, "Pair 1", true, harness.Left, harness.Right, null, null,
                "OneWayLeftToRight", "Fast", "ModifiedAndNewFilesOnly", "Ignore", "LeaveUnresolved")], [])), ct);
        var summary = Assert.Single(await client.ListProfilesAsync(ct), item => item.Name == definition);

        var wizard = new NewJobWizardViewModel(client);
        await wizard.StartRunFromProfileAsync(summary, ct);
        await wizard.ApplyReviewActionAsync([Row("skip.txt")], ReviewActionChoice.Skip, ct);
        wizard.PlanReviewStep.FilterText = "reverse.txt";
        Assert.DoesNotContain(wizard.PlanReviewStep.FilteredActions, action => action.RelativePath == "album/hidden.txt");
        var undiscovered = Path.Combine(harness.Left, "not-reviewed.txt");
        await File.WriteAllTextAsync(undiscovered, "appears only after refresh", ct);
        await wizard.ApplyReviewActionAsync(
            [Folder("album")], ReviewActionChoice.RightToLeft, ct);
        Assert.Equal("reverse.txt", wizard.PlanReviewStep.FilterText);
        Assert.DoesNotContain(wizard.PlanReviewStep.Actions, action => action.RelativePath == "not-reviewed.txt");
        Assert.Single(await client.ListWizardTasksAsync(ct), task => task.Kind == "RunPreparation");
        File.Delete(undiscovered);
        wizard.PlanReviewStep.FilterText = "";
        Assert.Equal("Right", Action("album/reverse.txt").ReviewedSourceSide);
        Assert.Equal("Right", Action("album/hidden.txt").ReviewedSourceSide);
        Assert.Equal("Left", Action("default.txt").ReviewedSourceSide);
        Assert.True(Action("skip.txt").IsSkipped);
        Assert.False(File.Exists(Path.Combine(harness.Left, "album", "reverse.txt")));

        await wizard.ApplyReviewActionAsync([Row("default.txt"), Row("gone.txt")], ReviewActionChoice.TwoWay, ct);
        Assert.True(Action("default.txt").NeedsResolution);
        Assert.True(Action("gone.txt").NeedsResolution);
        Assert.False(wizard.CanSubmit);
        await wizard.ApplyReviewActionAsync([Row("default.txt")], ReviewActionChoice.LeftToRight, ct);
        File.Delete(Path.Combine(harness.Left, "gone.txt"));
        Directory.CreateDirectory(Path.Combine(harness.Right, "album", "new-empty"));
        Directory.CreateDirectory(Path.Combine(harness.Left, "album"));
        await File.WriteAllTextAsync(Path.Combine(harness.Left, "album", "new.txt"), "new file uses saved default", ct);
        await wizard.RefreshReviewCommand.ExecuteAsync(null);

        Assert.DoesNotContain(wizard.PlanReviewStep.Actions, row => row.RelativePath == "gone.txt");
        Assert.Equal("Right", Action("album/reverse.txt").ReviewedSourceSide);
        Assert.Equal("Right", Action("album/hidden.txt").ReviewedSourceSide);
        Assert.Equal("Left", Action("album/new.txt").ReviewedSourceSide);
        Assert.Equal("Left", Action("default.txt").ReviewedSourceSide);
        Assert.True(Action("skip.txt").IsSkipped);
        Assert.Equal("Delete", Action("unchanged.txt").Type);
        Assert.True(wizard.CanSubmit, wizard.SubmitMessage);
        await wizard.SubmitAsync(ct);
        Assert.False(string.IsNullOrWhiteSpace(wizard.LastSubmittedRunId), wizard.SubmitMessage);
        await harness.WaitForJobAsync(wizard.LastSubmittedRunId!, JobStatus.Completed, ct);

        Assert.Equal("reverse direction", await File.ReadAllTextAsync(Path.Combine(harness.Left, "album", "reverse.txt"), ct));
        Assert.Equal("hidden by Review filter", await File.ReadAllTextAsync(Path.Combine(harness.Left, "album", "hidden.txt"), ct));
        Assert.Equal("new file uses saved default", await File.ReadAllTextAsync(Path.Combine(harness.Right, "album", "new.txt"), ct));
        Assert.True(Directory.Exists(Path.Combine(harness.Left, "album", "reviewed-empty")));
        Assert.False(Directory.Exists(Path.Combine(harness.Left, "album", "new-empty")));
        Assert.Equal("default direction", await File.ReadAllTextAsync(Path.Combine(harness.Right, "default.txt"), ct));
        Assert.False(File.Exists(Path.Combine(harness.Right, "skip.txt")));
        Assert.False(File.Exists(Path.Combine(harness.Left, "unchanged.txt")));
        Assert.False(File.Exists(Path.Combine(harness.Right, "unchanged.txt")));
        var saved = Assert.IsType<ProfileDto>(await client.GetProfileAsync(definition, ct));
        Assert.Equal("OneWayLeftToRight", Assert.Single(saved.FolderPairs).SyncMode);

        PlanActionReviewViewModel Action(string path) =>
            Assert.Single(wizard.PlanReviewStep.Actions, row => row.RelativePath == path);
        SyncPlanRowViewModel Row(string path) =>
            Assert.Single(wizard.PlanReviewStep.ReviewRows.OfType<FileSyncRowViewModel>(), row => row.RelativePath == path);
        SyncPlanRowViewModel Folder(string path) =>
            Assert.Single(wizard.PlanReviewStep.ReviewRows.OfType<FolderTreeHeaderRowViewModel>(),
                row => row.RelativeFolderPath == path);
    }

    [UiFact]
    public async Task DeepRun_ReversingAnOverwriteReusesBothChecksumsFromTheOriginalReview()
    {
        const string definition = "reverse-checksum";
        const string pair = "pair-1";
        var ct = TestContext.Current.CancellationToken;
        await using var harness = await AegisSyncProcessHarness.StartAsync(ct);
        Directory.CreateDirectory(harness.Left);
        Directory.CreateDirectory(harness.Right);
        string[] paths = ["score.txt", "song.txt"];
        foreach (var path in paths)
        {
            await File.WriteAllTextAsync(Path.Combine(harness.Left, path), "left!", ct);
            await File.WriteAllTextAsync(Path.Combine(harness.Right, path), "right", ct);
        }
        using var client = new HttpOrchestratorControlClient(harness.OrchestratorUrl);
        await client.SaveProfileAsync(new(definition, new ProfileDto("1", definition, "Review directions",
            [new(pair, "Pair 1", true, harness.Left, harness.Right, null, null,
                "OneWayLeftToRight", "Fast", "ModifiedAndNewFilesOnly", "Ignore", "LeaveUnresolved")], [])), ct);
        var summary = Assert.Single(await client.ListProfilesAsync(ct), item => item.Name == definition);
        await JobsViewDefinitionTests.RunOnStaThreadAsync(async () =>
        {
            var wizard = new NewJobWizardViewModel(client);
            await wizard.StartRunFromProfileWithDeepVerifyAsync(summary, ct);
            var initial = wizard.PlanReviewStep.Actions.ToArray();
            Assert.Equal(paths, initial.Select(action => action.RelativePath).Order());
            Assert.All(initial, action => Assert.NotNull(action.ExpectedChecksum));
            var endpointResults = CountEndpointResults();
            Assert.Equal(4, endpointResults);

            var view = new Views.NewJobView { DataContext = wizard };
            var grid = Assert.IsType<System.Windows.Controls.DataGrid>(view.FindName("PlanReviewGrid"));
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            foreach (var row in wizard.PlanReviewStep.ReviewRows.OfType<FileSyncRowViewModel>())
                grid.SelectedItems.Add(row);

            await ApplyToSelectionAsync(ReviewActionChoice.RightToLeft);
            var reversed = wizard.PlanReviewStep.Actions.ToArray();
            Assert.All(reversed, action => Assert.Equal("Right", action.ReviewedSourceSide));
            Assert.All(reversed, action => Assert.NotEqual(
                initial.Single(before => before.RelativePath == action.RelativePath).ExpectedChecksum, action.ExpectedChecksum));
            Assert.Equal(endpointResults, CountEndpointResults());
            Assert.Single(await client.ListWizardTasksAsync(ct), task => task.Kind == "RunPreparation");

            await ApplyToSelectionAsync(ReviewActionChoice.Skip);
            Assert.All(Selection(), row => Assert.True(row.IsSkipped));
            await ApplyToSelectionAsync(ReviewActionChoice.RightToLeft);
            Assert.All(Selection(), row => Assert.False(row.IsSkipped));
            Assert.Equal(reversed.Select(action => action.ExpectedChecksum),
                wizard.PlanReviewStep.Actions.Select(action => action.ExpectedChecksum));
            Assert.Equal(endpointResults, CountEndpointResults());

            FileSyncRowViewModel[] Selection() => grid.SelectedItems.OfType<FileSyncRowViewModel>().ToArray();

            async Task ApplyToSelectionAsync(ReviewActionChoice choice)
            {
                var previous = Selection();
                Assert.Equal(paths, previous.Select(row => row.RelativePath).Order());
                await wizard.ApplyReviewActionAsync(previous, choice, ct);
                var retained = Selection();
                Assert.Equal(paths, retained.Select(row => row.RelativePath).Order());
                Assert.All(retained, row => Assert.DoesNotContain(row, previous));
            }
        });

        int CountEndpointResults() => new[] { harness.FirebirdEndpointJobs, harness.AegisEndpointJobs }
            .Sum(root => Directory.EnumerateFiles(Path.Combine(root, EndpointJobLayout.CompletedDir),
                "result.json", SearchOption.AllDirectories).Count());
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
                "TwoWay", "Checksum", "ModifiedAndNewFilesOnly", "Ignore", "LeaveUnresolved")], [])), ct);
        var vm = new CompareStepViewModel(client);

        var prepared = await vm.RunPreparationAsync(new(job,
            [new(pair, "Pair 1", true, harness.Left, harness.Right, null, null, "TwoWay", "Checksum")],
            definition, saved.DefinitionId), ct);
        Assert.True(prepared.Plans.Count == 1, string.Join(" ", prepared.PairResults.Select(result => result.FailureMessage)));
        var plan = prepared.Plans[0];
        Assert.True(plan.IsInitialTwoWayComparison);
        var approved = await client.SavePlanApprovalsAsync(new(plan.PlanPath, [], plan.PlanRevision,
            [new("left.txt", false, nameof(TwoWayChoice.LeftToRight)), new("right.txt", false, nameof(TwoWayChoice.RightToLeft))]), ct);
        var automatic = await client.SavePlanApprovalsAsync(new(approved.PlanPath, [], approved.PlanRevision,
            [new("left.txt", false, nameof(TwoWayChoice.TwoWay))]), ct);
        Assert.True(Assert.Single(automatic.Actions, row => row.RelativePath == "left.txt").NeedsResolution);
        Assert.False(Assert.Single(automatic.Actions, row => row.RelativePath == "right.txt").NeedsResolution);
        approved = await client.SavePlanApprovalsAsync(new(automatic.PlanPath, [], automatic.PlanRevision,
            [new("left.txt", false, nameof(TwoWayChoice.LeftToRight))]), ct);
        var submission = await client.SubmitGroupAsync(new(
            [new(approved.PlanPath, pair, "Pair 1", JobDefinitionName: definition, JobName: job,
                PlanRevision: approved.PlanRevision)], Guid.NewGuid()), ct);
        var run = Assert.Single(submission.Children);
        await harness.WaitForJobAsync(run.RunId, JobStatus.Completed, ct);

        Assert.Equal("from left", await File.ReadAllTextAsync(Path.Combine(harness.Right, "left.txt"), ct));
        Assert.Equal("from right", await File.ReadAllTextAsync(Path.Combine(harness.Left, "right.txt"), ct));
        var reportPath = Path.Combine(submission.GroupFolder, "pair-001", "reports", "report.json");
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
