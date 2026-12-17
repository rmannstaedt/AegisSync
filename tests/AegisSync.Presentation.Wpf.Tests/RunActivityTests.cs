using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using AegisSync.Application;
using AegisSync.Domain;
using AegisSync.Infrastructure;
using AegisSync.Presentation;
using AegisSync.Presentation.Wpf.Services;
using AegisSync.Presentation.Wpf.Views;

namespace AegisSync.Presentation.Wpf.Tests;

public sealed class RunActivityTests
{
    [UiFact]
    public async Task MoreAndActivityFollowSelectionBetweenOneAndTwoSubmittedPairs()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        var ct = limit.Token;
        await using var harness = await AegisSyncProcessHarness.StartAsync(ct);
        using var client = new HttpOrchestratorControlClient(harness.OrchestratorUrl);
        var pairs = new[] { "1", "2" }.Select(n => new FolderPairDto(
            $"pair-{n}", $"Pair {n}", true, Path.Combine(harness.Left, n), Path.Combine(harness.Right, n),
            null, null, "OneWayLeftToRight", "Fast", "ModifiedAndNewFilesOnly", "Delete", "LeaveUnresolved")).ToArray();
        foreach (var pair in pairs)
        {
            Directory.CreateDirectory(pair.LeftPath);
            Directory.CreateDirectory(pair.RightPath);
            await File.WriteAllTextAsync(Path.Combine(pair.LeftPath, "shared.txt"), pair.Id, ct);
        }
        await client.SaveProfileAsync(new("activity", new ProfileDto("1", "activity", "Activity", pairs, [])), ct);
        var profile = Assert.Single(await client.ListProfilesAsync(ct));

        await JobsViewDefinitionTests.RunOnStaThreadAsync(async () =>
        {
            async Task<string> SubmitAsync()
            {
                var wizard = new NewJobWizardViewModel(client);
                await wizard.StartRunFromProfileAsync(profile, ct);
                await wizard.SubmitAsync(ct);
                Assert.False(string.IsNullOrEmpty(wizard.LastSubmittedRunId), wizard.SubmitMessage);
                return wizard.LastSubmittedRunId;
            }

            var groupId = await SubmitAsync();
            var group = Assert.IsType<JobGroupSummaryDto>(await client.GetJobGroupAsync(groupId, ct));
            Assert.Equal(2, group.Children.Count);
            foreach (var child in group.Children)
                await harness.WaitForJobAsync(child.RunId, JobStatus.Completed, ct);
            await File.WriteAllTextAsync(Path.Combine(pairs[1].LeftPath, "next.txt"), "another", ct);
            var singleId = await SubmitAsync();
            await harness.WaitForJobAsync(singleId, JobStatus.Completed, ct);

            var opener = new RecordingOpener();
            var details = new JobDetailsViewModel(client, opener);
            var jobs = new JobsListViewModel(client, details);
            await jobs.RefreshAsync(ct);
            using var temp = new TempDirectory();
            var view = new JobsView(new UiLayoutStore(Path.Combine(temp.Root, "layout.json")),
                (_, _, _) => MessageBoxResult.Cancel) { DataContext = jobs };
            var window = new Window
            {
                Content = view, Width = 1350, Height = 920, Opacity = 0, ShowInTaskbar = false, ShowActivated = false
            };
            var runs = Assert.IsType<DataGrid>(view.FindName("RunsGrid"));
            var events = Assert.IsType<DataGrid>(view.FindName("JobDetailsEventsGrid"));
            var more = Assert.IsType<Button>(view.FindName("JobDetailsMoreButton"));
            var menu = more.ContextMenu!;
            var report = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Open report"));
            var folder = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Open report folder"));
            try
            {
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                foreach (var id in new[] { singleId, groupId, singleId })
                {
                    var grouped = id == groupId;
                    runs.SelectedItem = runs.Items.Cast<JobRunRowViewModel>().Single(row => row.RunId == id);
                    while (details.RunId != id || details.IsLoading || !details.HasJobFolder)
                        await Task.Delay(20, ct);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert.True(events.IsVisible);
                    Assert.Equal(grouped ? 2 : 1, events.Items.Count);
                    var expectedPairs = grouped ? new[] { "Pair 1", "Pair 2" } : ["Pair 2"];
                    for (var i = 0; i < events.Items.Count; i++)
                    {
                        var row = Assert.IsType<DataGridRow>(events.ItemContainerGenerator.ContainerFromIndex(i));
                        Assert.Equal(expectedPairs[i], Assert.IsType<TextBlock>(events.Columns[1].GetCellContent(row)).Text);
                        Assert.Equal(grouped ? "shared.txt" : "next.txt",
                            Assert.IsType<TextBlock>(events.Columns[2].GetCellContent(row)).Text);
                    }

                    more.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert.True(folder.IsEnabled);
                    Assert.Same(details.OpenReportFolderCommand, folder.Command);
                    await details.OpenReportFolderCommand.ExecuteAsync(null);
                    Assert.Equal(grouped ? group.GroupFolder : Path.Combine(harness.OrchestratorJobs, id, "reports"),
                        opener.Folder);
                    Assert.True(Directory.Exists(opener.Folder));
                    Assert.True(report.IsEnabled);
                    Assert.Equal(grouped, report.HasItems);
                    if (grouped)
                    {
                        report.IsSubmenuOpen = true;
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        var second = Assert.IsType<MenuItem>(report.ItemContainerGenerator.ContainerFromIndex(1));
                        Assert.Equal("Pair 2", second.Header);
                        Assert.True(second.IsEnabled);
                        Assert.Same(details.OpenChildReportCommand, second.Command);
                        await details.OpenChildReportCommand.ExecuteAsync(second.CommandParameter);
                        Assert.Contains(group.Children[1].RunId, opener.Report);
                    }
                    else
                    {
                        Assert.Same(details.OpenReportFileCommand, report.Command);
                        await details.OpenReportFileCommand.ExecuteAsync(null);
                        Assert.Contains(id, opener.Report);
                    }
                    menu.IsOpen = false;
                }
            }
            finally
            {
                menu.IsOpen = false;
                window.Close();
            }
        });
    }

    private sealed class RecordingOpener : IFileOpener
    {
        public string? Folder { get; private set; }
        public string? Report { get; private set; }
        public bool RevealInFolder(string path) => Directory.Exists(Folder = path);

        public async Task OpenDownloadedReportAsync(string fileName, Func<Stream, CancellationToken, Task> download,
            CancellationToken cancellationToken)
        {
            using var stream = new MemoryStream();
            await download(stream, cancellationToken);
            Report = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }
    }
}
