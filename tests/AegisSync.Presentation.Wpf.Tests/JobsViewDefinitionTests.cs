using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using AegisSync.Application;
using AegisSync.Infrastructure;
using AegisSync.Presentation;
using AegisSync.Presentation.Wpf.Services;
using AegisSync.Presentation.Wpf.Views;

namespace AegisSync.Presentation.Wpf.Tests;

// Exercises the folder-pair grids and saved job identity across deletion, creation, and reopening.
public sealed class JobsViewDefinitionTests
{
    [UiFact]
    public async Task RecreatedJob_ShowsItsOwnSavedPairsInTheJobsPaneAndEditor()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        await using var harness = await AegisSyncProcessHarness.StartAsync(ct);
        using var client = new HttpOrchestratorControlClient(harness.OrchestratorUrl);

        await RunOnStaThreadAsync(async () =>
        {
            const string jobName = "Recreated job";
            var editor = new ProfileEditorViewModel(client);
            var jobs = new JobsListViewModel(client, definitionEditor: editor);
            var jobsView = new JobsView { DataContext = jobs };

            Assert.True(await jobs.PrepareEmptyDefinitionForEditingAsync(ct));
            editor.ProfileDisplayName = jobName;
            SetPair(Assert.Single(editor.FolderPairs), harness.Left, harness.Right, "OneWayLeftToRight");
            await editor.SaveAsync(ct);
            await jobs.RefreshAsync(ct);
            var originalId = jobs.SelectedDefinition!.Id;
            var key = jobs.SelectedDefinition.Key;
            Assert.Equal([(harness.Left, harness.Right, "OneWayLeftToRight")], DisplayedPairs(jobsView));

            Assert.Single(jobs.InlineDefinitionEditor.FolderPairs).SyncMode = "OneWayRightToLeft";
            await jobs.SaveInlineDefinitionAsync(ct);
            var original = Assert.IsType<ProfileDto>(await client.GetProfileAsync(key, ct));
            Assert.Equal("OneWayRightToLeft", Assert.Single(original.FolderPairs).SyncMode);
            jobs.RemoveInlineFolderPair();
            await jobs.RunAsync(ct);
            Assert.Contains("Complete the folder-pair edits", jobs.CurrentJobActionErrorMessage);

            await jobs.DeleteSelectedDefinitionAsync(ct);
            Assert.Null(await client.GetProfileAsync(key, ct));
            Assert.True(await jobs.PrepareEmptyDefinitionForEditingAsync(ct));
            editor.ProfileDisplayName = jobName;
            var first = (Left: Path.Combine(harness.Left, "A"), Right: Path.Combine(harness.Right, "A"), Sync: "TwoWay");
            var second = (Left: Path.Combine(harness.Left, "B"), Right: Path.Combine(harness.Right, "B"), Sync: "OneWayLeftToRight");
            SetPair(Assert.Single(editor.FolderPairs), first.Left, first.Right, first.Sync);
            editor.AddPair();
            SetPair(editor.FolderPairs[1], second.Left, second.Right, second.Sync);
            await editor.SaveAsync(ct);
            await jobs.RefreshAsync(ct);

            Assert.NotEqual(originalId, jobs.SelectedDefinition?.Id);
            Assert.Null(jobs.CurrentJobActionErrorMessage);
            Assert.Equal([first, second], DisplayedPairs(jobsView));

            Assert.True(await jobs.LoadSelectedDefinitionForEditingAsync(ct));
            var dialog = new JobDefinitionEditorView { DataContext = editor };
            Assert.Equal([first, second], DisplayedPairs(dialog));
            editor.FolderPairs[0].SyncMode = "OneWayRightToLeft";
            dialog.DataContext = null;

            Assert.True(await jobs.LoadSelectedDefinitionForEditingAsync(ct));
            var reopened = new JobDefinitionEditorView { DataContext = editor };
            Assert.Equal([first, second], DisplayedPairs(reopened));
            Assert.Equal([first, second], DisplayedPairs(jobsView));

            var saved = Assert.IsType<ProfileDto>(await client.GetProfileAsync(key, ct));
            Assert.Equal(jobs.SelectedDefinition?.Id, saved.Id);
            Assert.Equal([first, second], saved.FolderPairs.Select(pair => (pair.LeftPath, pair.RightPath, pair.SyncMode)));
        });
    }

    [UiFact]
    public async Task ClosingJobsWindow_RespectsCancelDiscardsIncompleteEditsAndSavesValidEdits()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        await using var harness = await AegisSyncProcessHarness.StartAsync(ct);
        using var client = new HttpOrchestratorControlClient(harness.OrchestratorUrl);
        using var temporary = new TempDirectory();
        var layout = new UiLayoutStore(temporary.PathFor("layout.json"));

        await RunOnStaThreadAsync(async () =>
        {
            var editor = new ProfileEditorViewModel(client);
            editor.NewProfile();
            editor.ProfileDisplayName = "Close test";
            SetPair(Assert.Single(editor.FolderPairs), harness.Left, harness.Right, "OneWayLeftToRight");
            await editor.SaveAsync(ct);
            var key = Assert.IsType<string>(editor.ProfileName);
            var original = Assert.IsType<ProfileDto>(await client.GetProfileAsync(key, ct));

            var prompts = new List<(string Message, MessageBoxButton Buttons)>();
            var answer = MessageBoxResult.Cancel;
            MessageBoxResult AnswerPrompt(Window? owner, string message, MessageBoxButton buttons)
            {
                prompts.Add((message, buttons));
                return answer;
            }

            var jobs = new JobsListViewModel(client);
            await jobs.RefreshAsync(ct);
            var window = CreateOffscreenJobsWindow(jobs, layout, AnswerPrompt);
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            try
            {
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                jobs.RemoveInlineFolderPair();
                Assert.Empty(jobs.InlineDefinitionEditor.FolderPairs);

                window.Close();
                window.Close();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var prompt = Assert.Single(prompts);
                Assert.Equal(MessageBoxButton.OKCancel, prompt.Buttons);
                Assert.Contains("Add at least one folder pair", prompt.Message);
                Assert.Contains("Discard", prompt.Message);
                Assert.True(window.IsVisible);
                Assert.True(jobs.HasUnsavedInlineDefinitionChanges);

                answer = MessageBoxResult.OK;
                window.Close();
                await closed.Task.WaitAsync(ct);
                Assert.False(jobs.HasUnsavedInlineDefinitionChanges);
            }
            finally
            {
                if (!closed.Task.IsCompleted)
                {
                    jobs.AbandonInlineDefinitionChanges();
                    window.Close();
                }
            }

            var afterDiscard = Assert.IsType<ProfileDto>(await client.GetProfileAsync(key, ct));
            Assert.Equal(original.Revision, afterDiscard.Revision);
            Assert.Equal("OneWayLeftToRight", Assert.Single(afterDiscard.FolderPairs).SyncMode);

            var reopened = new JobsListViewModel(client);
            await reopened.RefreshAsync(ct);
            var reopenedWindow = CreateOffscreenJobsWindow(reopened, layout, AnswerPrompt);
            var reopenedClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            reopenedWindow.Closed += (_, _) => reopenedClosed.TrySetResult();
            try
            {
                reopenedWindow.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Single(reopened.InlineDefinitionEditor.FolderPairs).SyncMode = "OneWayRightToLeft";
                prompts.Clear();
                answer = MessageBoxResult.Yes;

                reopenedWindow.Close();
                await reopenedClosed.Task.WaitAsync(ct);
                Assert.Equal(MessageBoxButton.YesNoCancel, Assert.Single(prompts).Buttons);
            }
            finally
            {
                if (!reopenedClosed.Task.IsCompleted)
                {
                    reopened.AbandonInlineDefinitionChanges();
                    reopenedWindow.Close();
                }
            }

            var afterSave = Assert.IsType<ProfileDto>(await client.GetProfileAsync(key, ct));
            Assert.Equal("OneWayRightToLeft", Assert.Single(afterSave.FolderPairs).SyncMode);
        });
    }

    private static Window CreateOffscreenJobsWindow(
        JobsListViewModel jobs,
        UiLayoutStore layout,
        Func<Window?, string, MessageBoxButton, MessageBoxResult> answerPrompt) =>
        new()
        {
            Content = new JobsView(layout, answerPrompt) { DataContext = jobs },
            Width = 1200,
            Height = 800,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Opacity = 0,
            ShowInTaskbar = false,
            ShowActivated = false
        };

    private static void SetPair(EditableFolderPair pair, string left, string right, string sync)
    {
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        pair.LeftPath = left;
        pair.RightPath = right;
        pair.SyncMode = sync;
    }

    private static (string Left, string Right, string Sync)[] DisplayedPairs(UserControl view)
    {
        var size = new Size(1440, 1000);
        view.Measure(size);
        view.Arrange(new Rect(size));
        view.UpdateLayout();
        var grid = Assert.IsType<DataGrid>(view.FindName("FolderPairsGrid"));
        Assert.DoesNotContain(grid.Columns, column => Equals(column.Header, "Compare"));
        return grid.Items.Cast<object>().Select(item =>
        {
            var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(item));
            var fields = Descendants<TextBox>(row).ToArray();
            var left = Assert.Single(fields, box => BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path.Path == nameof(EditableFolderPair.LeftPath));
            var right = Assert.Single(fields, box => BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path.Path == nameof(EditableFolderPair.RightPath));
            var direction = Assert.Single(Descendants<ComboBox>(row));
            Assert.Equal(nameof(EditableFolderPair.SyncMode),
                BindingOperations.GetBinding(direction, ComboBox.SelectedValueProperty)?.Path.Path);
            return (left.Text, right.Text, Assert.IsType<string>(direction.SelectedValue));
        }).ToArray();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
                yield return match;
            foreach (var descendant in Descendants<T>(child))
                yield return descendant;
        }
    }

    internal static Task RunOnStaThreadAsync(Func<Task> action)
    {
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); }
                catch (Exception ex) { complete.TrySetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
            complete.TrySetResult();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return complete.Task;
    }
}
