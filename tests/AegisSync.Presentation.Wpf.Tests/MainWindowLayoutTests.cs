using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AegisSync.Application;
using AegisSync.Infrastructure;
using AegisSync.Presentation;
using AegisSync.Presentation.Wpf.Services;
using AegisSync.Presentation.Wpf.Views;

namespace AegisSync.Presentation.Wpf.Tests;

public sealed class MainWindowLayoutTests
{
    [UiFact]
    public async Task SettingsMenuResetsLayoutInPlaceAndKeepsUnsavedFolderPairEdits()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        await using var harness = await AegisSyncProcessHarness.StartAsync(ct);
        using var client = new HttpOrchestratorControlClient(harness.OrchestratorUrl);
        using var temp = new TempDirectory();
        var layoutPath = Path.Combine(temp.Root, "ui-layout.json");
        var layoutStore = new UiLayoutStore(layoutPath);
        layoutStore.Update(state =>
        {
            state.Jobs.JobsListWeight = 5;
            state.Jobs.DetailsWeight = 2;
            state.Jobs.LeftPanes = ["Runs", "NamedJobs"];
            state.Jobs.RightPanes = ["SelectedJob", "RunDetails"];
            state.Jobs.JobDefinitionColumns = ["Status", "Name"];
        });

        await JobsViewDefinitionTests.RunOnStaThreadAsync(async () =>
        {
            var editor = new ProfileEditorViewModel(client);
            editor.NewProfile();
            editor.ProfileDisplayName = "Layout reset test";
            var pair = Assert.Single(editor.FolderPairs);
            Directory.CreateDirectory(harness.Left);
            Directory.CreateDirectory(harness.Right);
            pair.LeftPath = harness.Left;
            pair.RightPath = harness.Right;
            await editor.SaveAsync(ct);
            var key = Assert.IsType<string>(editor.ProfileName);
            var original = Assert.IsType<ProfileDto>(await client.GetProfileAsync(key, ct));
            var jobs = new JobsListViewModel(client);
            await jobs.RefreshAsync(ct);

            var main = new MainWindow(layoutStore) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
            var jobsView = new JobsView(layoutStore, (_, _, _) => MessageBoxResult.Cancel) { DataContext = jobs };
            var host = Assert.Single(Assert.IsType<Grid>(main.Content).Children.OfType<ContentControl>());
            host.Content = jobsView;
            try
            {
                main.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

                var menuButton = Assert.IsType<Button>(main.FindName("SettingsMenuButton"));
                var reset = Assert.Single(menuButton.ContextMenu.Items.OfType<MenuItem>(),
                    item => Equals(item.Header, "Reset to default layout"));
                var definitions = Assert.IsType<DataGrid>(jobsView.FindName("JobDefinitionsGrid"));
                var nameColumn = Assert.IsType<DataGridColumn>(jobsView.FindName("JobDefinitionNameColumn"), exactMatch: false);
                var left = Assert.IsType<Grid>(jobsView.FindName("LeftPaneHost"));
                var right = Assert.IsType<Grid>(jobsView.FindName("RightPaneHost"));
                var leftColumn = Assert.IsType<ColumnDefinition>(jobsView.FindName("JobsListColumn"));
                var rightColumn = Assert.IsType<ColumnDefinition>(jobsView.FindName("JobDetailsColumn"));
                var folderPairs = Assert.IsType<Expander>(jobsView.FindName("FolderPairsExpander"));
                Assert.Equal(["Runs", "NamedJobs"], PaneNames(left));
                Assert.Equal(new GridLength(5, GridUnitType.Star), leftColumn.Width);
                Assert.Equal("Status", definitions.Columns.Single(column => column.DisplayIndex == 0).Header);

                nameColumn.Width = new DataGridLength(350);
                right.RowDefinitions[0].Height = new GridLength(265);
                folderPairs.IsExpanded = false;
                var draft = Assert.Single(jobs.InlineDefinitionEditor.FolderPairs);
                draft.SyncMode = "OneWayRightToLeft";
                main.WindowState = WindowState.Maximized;

                reset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

                Assert.Equal(WindowState.Normal, main.WindowState);
                Assert.Equal(Math.Clamp(SystemParameters.WorkArea.Width, main.MinWidth, 1100), main.Width);
                Assert.Equal(Math.Clamp(SystemParameters.WorkArea.Height, main.MinHeight, 700), main.Height);
                Assert.Equal(["NamedJobs"], PaneNames(left));
                Assert.Equal(["SelectedJob", "Runs", "RunDetails"], PaneNames(right));
                Assert.Equal(GridLength.Auto, right.RowDefinitions[0].Height);
                Assert.Equal(new GridLength(170), right.RowDefinitions[2].Height);
                Assert.Equal(new GridLength(2, GridUnitType.Star), leftColumn.Width);
                Assert.Equal(new GridLength(3, GridUnitType.Star), rightColumn.Width);
                Assert.Equal(0, nameColumn.DisplayIndex);
                Assert.Equal(new DataGridLength(220), nameColumn.Width);
                Assert.True(folderPairs.IsExpanded);
                Assert.Same(draft, Assert.Single(jobs.InlineDefinitionEditor.FolderPairs));
                Assert.True(jobs.HasUnsavedInlineDefinitionChanges);
                Assert.Equal("OneWayRightToLeft", draft.SyncMode);
                Assert.Equal(original.Revision, (await client.GetProfileAsync(key, ct))?.Revision);

                var persisted = new UiLayoutStore(layoutPath).Load();
                Assert.Null(persisted.Jobs.LeftPanes);
                Assert.Null(persisted.Window.Width);
            }
            finally
            {
                jobs.AbandonInlineDefinitionChanges();
                main.Close();
            }
        });
    }

    private static string[] PaneNames(Grid host) =>
        host.Children.OfType<GroupBox>().Select(pane => Assert.IsType<string>(pane.Tag)).ToArray();
}
