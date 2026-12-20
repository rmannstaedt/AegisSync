using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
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
    [Fact]
    public Task RecoveryFieldBindsWholeHoursAndKeepsInvalidInputForValidation() =>
        RunOnStaThreadAsync(async () =>
        {
            using var client = new HttpOrchestratorControlClient(new HttpClient());
            var settings = new SettingsViewModel(client);
            var window = new ConfigurationWindow { DataContext = settings };
            try
            {
                window.Measure(new Size(window.Width, window.Height));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var input = Assert.IsType<TextBox>(window.FindName("RecoveryHoursBox"));
                Assert.Equal("24", input.Text);
                var lockInput = Assert.IsType<TextBox>(window.FindName("FileLockMinutesBox"));
                Assert.Equal("10", lockInput.Text);
                lockInput.SetCurrentValue(TextBox.TextProperty, "0");
                Assert.Equal("0", settings.FileLockMinutes);
                Assert.Equal("2", Assert.IsType<TextBox>(window.FindName("TransferRecordMinutesBox")).Text);
                Assert.Equal("2", Assert.IsType<TextBox>(window.FindName("JobRecordMinutesBox")).Text);
                Assert.Equal("5", Assert.IsType<TextBox>(window.FindName("PreparationPickupMinutesBox")).Text);
                Assert.Equal("2", Assert.IsType<TextBox>(window.FindName("StalledEndpointMinutesBox")).Text);
                input.SetCurrentValue(TextBox.TextProperty, "0");
                Assert.Equal("0", settings.RecoveryHours);
                input.SetCurrentValue(TextBox.TextProperty, "1.5");
                Assert.Equal("1.5", settings.RecoveryHours);
                settings.ResetConfigurationDefaults();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal("24", input.Text);
                Assert.Equal("10", lockInput.Text);
            }
            finally { window.Close(); }
        });

    [Fact]
    public Task RunHistoryShowsDatesAndStatusAndOneActivityGridForAllPairs() =>
        RunOnStaThreadAsync(() =>
        {
            var view = new JobsView();
            var definitions = Assert.IsType<DataGrid>(view.FindName("JobDefinitionsGrid"));
            var runs = Assert.IsType<DataGrid>(view.FindName("RunsGrid"));
            var activity = Assert.IsType<DataGrid>(view.FindName("JobDetailsEventsGrid"));

            Assert.Equal(["Started", "Status", "Updated"],
                runs.Columns.Select(column => Assert.IsType<string>(column.Header)));
            Assert.Equal(["Time", "Pair", "File", "State", "Message"],
                activity.Columns.Select(column => Assert.IsType<string>(column.Header)));
            Assert.Null(view.FindName("GroupChildrenGrid"));
            Assert.Contains("Two-way", HeaderHelp(Assert.Single(definitions.Columns, column => Equals(column.Header, "Sync type"))));
            return Task.CompletedTask;
        });

    private static string HeaderHelp(DataGridColumn column) =>
        Assert.IsType<string>(Assert.Single(column.HeaderStyle.Setters.OfType<Setter>(),
            setter => setter.Property == ToolTipService.ToolTipProperty).Value);

    [UiFact]
    public Task MoreRunOptionsShowsADropDownChevronAndOpensItsMenu() =>
        RunOnStaThreadAsync(async () =>
        {
            using var temp = new TempDirectory();
            var view = new JobsView(new UiLayoutStore(Path.Combine(temp.Root, "layout.json")),
                (_, _, _) => MessageBoxResult.Cancel);
            var window = new Window
            {
                Content = view, Width = 1200, Height = 800, Opacity = 0, ShowInTaskbar = false, ShowActivated = false
            };
            try
            {
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var button = Assert.IsType<Button>(view.FindName("JobDetailsMoreButton"));
                var chevron = Assert.IsType<System.Windows.Shapes.Path>(view.FindName("JobDetailsMoreChevron"));
                Assert.Contains(chevron, Descendants<System.Windows.Shapes.Path>(button));
                Assert.True(chevron.IsVisible);

                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.True(button.ContextMenu.IsOpen);
                Assert.Same(button, button.ContextMenu.PlacementTarget);
                Assert.Equal(PlacementMode.Bottom, button.ContextMenu.Placement);
            }
            finally
            {
                window.Close();
            }
        });

    [UiFact]
    public Task AddJobFocusesJobNameOnEachOpen() =>
        RunOnStaThreadAsync(async () =>
        {
            using var temp = new TempDirectory();
            using var client = new HttpOrchestratorControlClient(new HttpClient());
            var view = new JobsView(new UiLayoutStore(Path.Combine(temp.Root, "layout.json")),
                (_, _, _) => MessageBoxResult.Cancel)
            {
                DataContext = new JobsListViewModel(client)
            };
            var owner = new Window { Content = view, Width = 1200, Height = 800, Opacity = 0, ShowInTaskbar = false };
            try
            {
                owner.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var button = Assert.Single(Descendants<Button>(view),
                    item => AutomationProperties.GetAutomationId(item) == "Jobs.AddDefinition");

                for (var attempt = 0; attempt < 2; attempt++)
                {
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    var dialog = Assert.Single(owner.OwnedWindows.Cast<Window>());
                    var content = Assert.IsType<JobDefinitionEditorView>(dialog.Content);
                    var name = Assert.IsType<TextBox>(content.FindName("JobNameTextBox"));
                    Assert.Same(name, FocusManager.GetFocusedElement(dialog));
                    if (dialog.IsActive)
                        Assert.True(name.IsKeyboardFocused);
                    Assert.Empty(name.Text);
                    name.SetCurrentValue(TextBox.TextProperty, "Discarded draft");
                    dialog.Close();
                }
            }
            finally
            {
                owner.Close();
            }
        });

    [UiFact]
    public async Task SyncPickerHoverEditsOnlyItsPairAndStillOpensWithTheKeyboard()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        await using var harness = await AegisSyncProcessHarness.StartAsync(ct);
        using var client = new HttpOrchestratorControlClient(harness.OrchestratorUrl);

        await RunOnStaThreadAsync(async () =>
        {
            var editor = new ProfileEditorViewModel(client);
            editor.NewProfile();
            editor.ProfileDisplayName = "Hover test";
            SetPair(Assert.Single(editor.FolderPairs), harness.Left, harness.Right, "OneWayLeftToRight");
            editor.AddPair();
            SetPair(editor.FolderPairs[1], Path.Combine(harness.Left, "B"), Path.Combine(harness.Right, "B"), "OneWayLeftToRight");
            await editor.SaveAsync(ct);
            var jobs = new JobsListViewModel(client);
            await jobs.RefreshAsync(ct);

            await CheckSyncPickerAsync(new JobsView { DataContext = jobs }, ct);
            await CheckSyncPickerAsync(new JobDefinitionEditorView { DataContext = editor }, ct);

            var saved = Assert.IsType<ProfileDto>(await client.GetProfileAsync(editor.ProfileName!, ct));
            Assert.All(saved.FolderPairs, pair => Assert.Equal("OneWayLeftToRight", pair.SyncMode));
        });
    }

    [UiFact]
    public async Task ThreeOpenJobWindows_SaveOnlyTheIntendedDefinition()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(35));
        var ct = limit.Token;
        await using var harness = await AegisSyncProcessHarness.StartAsync(ct);
        using var client = new HttpOrchestratorControlClient(harness.OrchestratorUrl);
        await RunOnStaThreadAsync(async () =>
        {
            var jobs = new JobsListViewModel(client);
            foreach (var name in new[] { "Alpha", "Beta" })
            {
                var draft = jobs.CreateDefinitionDraft();
                draft.ProfileDisplayName = name;
                SetPair(Assert.Single(draft.FolderPairs), harness.Left, harness.Right, "OneWayLeftToRight");
                await draft.SaveAsync(ct);
                Assert.Null(draft.ErrorMessage);
            }
            await jobs.RefreshAsync(ct);
            var view = new JobsView { DataContext = jobs };
            var owner = new Window { Content = view, Width = 1200, Height = 800, Opacity = 0, ShowInTaskbar = false };
            async Task<JobDefinitionEditorView> Open(string? key)
            {
                if (key is not null)
                    jobs.SelectedDefinition = jobs.JobDefinitions.Single(j => j.Key == key);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var existing = owner.OwnedWindows.Cast<Window>().ToHashSet();
                var id = key is null ? "Jobs.AddDefinition" : "Jobs.EditDefinition";
                var button = Assert.Single(Descendants<Button>(view), b => AutomationProperties.GetAutomationId(b) == id);
                Assert.True(button.IsEnabled);
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                while (owner.OwnedWindows.Count == existing.Count)
                    await Task.Delay(20, ct);
                var dialog = Assert.Single(owner.OwnedWindows.Cast<Window>().Except(existing));
                dialog.Opacity = 0;
                return Assert.IsType<JobDefinitionEditorView>(dialog.Content);
            }
            static TextBox NameBox(JobDefinitionEditorView content) =>
                Assert.IsType<TextBox>(content.FindName("JobNameTextBox"));
            static void Click(JobDefinitionEditorView content, string label) =>
                Assert.Single(Descendants<Button>(content), button => Equals(button.Content, label))
                    .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            try
            {
                owner.Show();
                var names = await client.ListProfilesAsync(ct);
                var a = names.Single(item => item.DisplayName == "Alpha");
                var b = names.Single(item => item.DisplayName == "Beta");
                var alpha = await Open(a.Name);
                NameBox(alpha).SetCurrentValue(TextBox.TextProperty, "Saved Alpha");
                var beta = await Open(b.Name);
                NameBox(beta).SetCurrentValue(TextBox.TextProperty, "Discarded Beta");
                var gamma = await Open(null);
                Assert.Empty(NameBox(gamma).Text);
                NameBox(gamma).SetCurrentValue(TextBox.TextProperty, "Discarded Gamma");
                Assert.Equal("Saved Alpha", NameBox(alpha).Text);
                Assert.Equal("Discarded Beta", NameBox(beta).Text);
                Click(beta, "Cancel");
                Click(alpha, "OK");
                while (owner.OwnedWindows.Count != 1 || jobs.IsLoading)
                    await Task.Delay(20, ct);
                Assert.Equal("Discarded Gamma", NameBox(gamma).Text);
                Click(gamma, "Cancel");
                while (jobs.IsLoading) await Task.Delay(20, ct);
                Assert.Equal(2, (await client.ListProfilesAsync(ct)).Count);
                var saved = Assert.IsType<ProfileDto>(await client.GetProfileAsync(a.Name, ct));
                Assert.Equal(a.DefinitionId, saved.Id);
                Assert.NotEqual(a.Revision, saved.Revision);
                Assert.Equal(b.Revision, (await client.GetProfileAsync(b.Name, ct))?.Revision);
                Assert.Equal("Saved Alpha", NameBox(await Open(a.Name)).Text);
                Assert.Equal("Beta", NameBox(await Open(b.Name)).Text);
                Assert.Empty(NameBox(await Open(null)).Text);
            }
            finally { owner.Close(); }
        });
    }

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
            var jobs = new JobsListViewModel(client);
            var jobsView = new JobsView { DataContext = jobs };

            var editor = jobs.CreateDefinitionDraft();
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
            editor = jobs.CreateDefinitionDraft();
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

            editor = Assert.IsType<ProfileEditorViewModel>(await jobs.OpenDefinitionDraftAsync(copy: false, ct));
            var dialog = new JobDefinitionEditorView { DataContext = editor };
            Assert.Equal([first, second], DisplayedPairs(dialog));
            editor.FolderPairs[0].SyncMode = "OneWayRightToLeft";
            dialog.DataContext = null;

            editor = Assert.IsType<ProfileEditorViewModel>(await jobs.OpenDefinitionDraftAsync(copy: false, ct));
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
        Assert.DoesNotContain(grid.Columns, column => column.Header is "Compare" or "Removals");
        return grid.Items.Cast<object>().Select(item =>
        {
            var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(item));
            var fields = Descendants<TextBox>(row).ToArray();
            var left = Assert.Single(fields, box => BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path.Path == nameof(EditableFolderPair.LeftPath));
            var right = Assert.Single(fields, box => BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path.Path == nameof(EditableFolderPair.RightPath));
            var direction = Assert.Single(Descendants<ComboBox>(row));
            Assert.Equal(nameof(EditableFolderPair.SyncMode),
                BindingOperations.GetBinding(direction, ComboBox.SelectedValueProperty)?.Path.Path);
            Assert.Collection(direction.Items.Cast<object>(),
                option => AssertDirectionLabel(direction, option, "Mirror left to right"),
                option => AssertDirectionLabel(direction, option, "Mirror right to left"),
                option => AssertDirectionLabel(direction, option, "Synchronise"));
            if (Equals(direction.SelectedValue, "TwoWay"))
            {
                var buttonBody = Assert.Single(Descendants<Border>(direction), border => border.Name == "SyncModeButtonBody");
                var chevron = Assert.Single(Descendants<System.Windows.Shapes.Path>(buttonBody),
                    path => path.Name == "SyncModeDropDownChevron");
                Assert.Equal(Color.FromRgb(203, 234, 255), Assert.IsType<SolidColorBrush>(buttonBody.Background).Color);
                Assert.Equal(direction.ActualWidth, buttonBody.ActualWidth);
                Assert.True(chevron.ActualWidth > 0);
            }
            return (left.Text, right.Text, Assert.IsType<string>(direction.SelectedValue));
        }).ToArray();
    }

    private static void AssertDirectionLabel(ComboBox direction, object option, string expected)
    {
        var presenter = new ContentPresenter { Content = option, ContentTemplate = direction.ItemTemplate };
        presenter.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        presenter.Arrange(new Rect(presenter.DesiredSize));
        var label = Assert.Single(Descendants<TextBlock>(presenter));
        Assert.Equal(expected, label.Text);
    }

    private static async Task CheckSyncPickerAsync(UserControl view, CancellationToken ct)
    {
        var window = new Window
        {
            Content = view, Width = 1200, Height = 800, Opacity = 0, ShowInTaskbar = false
        };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var grid = Assert.IsType<DataGrid>(view.FindName("FolderPairsGrid"));
            var pickers = Descendants<FolderPairSyncPicker>(grid).ToArray();
            Assert.Equal(2, pickers.Length);
            var picker = pickers[1];
            var from = Assert.IsType<EditableFolderPair>(pickers[0].DataContext);
            var target = Assert.IsType<EditableFolderPair>(picker.DataContext);
            var popup = Assert.IsType<Popup>(picker.Template.FindName("PART_HoverPopup", picker));
            var choices = Assert.IsType<StackPanel>(picker.Template.FindName("PART_HoverChoices", picker));
            var focus = Keyboard.FocusedElement;
            var originalSelection = grid.SelectedItem;

            RaiseMouse(picker, Mouse.MouseEnterEvent);
            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
            Assert.True(popup.IsOpen);
            Assert.False(picker.IsDropDownOpen);
            Assert.Same(focus, Keyboard.FocusedElement);
            Assert.Same(originalSelection, grid.SelectedItem);
            Assert.Equal("OneWayLeftToRight", target.SyncMode);
            Assert.Equal(["Mirror left to right", "Mirror right to left", "Synchronise"],
                choices.Children.OfType<Button>().Select(AutomationProperties.GetName));

            RaiseMouse(picker, Mouse.MouseLeaveEvent);
            RaiseMouse(popup.Child, Mouse.MouseEnterEvent);
            await Task.Delay(TimeSpan.FromMilliseconds(350), ct);
            Assert.True(popup.IsOpen);
            RaiseMouse(popup.Child, Mouse.MouseLeaveEvent);
            await Task.Delay(TimeSpan.FromMilliseconds(350), ct);
            Assert.False(popup.IsOpen);

            RaiseMouse(picker, Mouse.MouseEnterEvent);
            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
            Assert.IsType<Button>(choices.Children[1]).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.False(popup.IsOpen);
            Assert.Equal("OneWayRightToLeft", target.SyncMode);
            Assert.Equal("OneWayLeftToRight", from.SyncMode);
            Assert.True(BindingOperations.IsDataBound(picker, Selector.SelectedValueProperty));

            picker.Focus();
            var source = PresentationSource.FromVisual(picker)!;
            picker.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.F4)
            {
                RoutedEvent = Keyboard.KeyDownEvent
            });
            Assert.True(picker.IsDropDownOpen);
            Assert.False(popup.IsOpen);
            picker.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Escape)
            {
                RoutedEvent = Keyboard.KeyDownEvent
            });
            Assert.False(picker.IsDropDownOpen);
        }
        finally
        {
            if (view.DataContext is JobsListViewModel jobs)
                jobs.AbandonInlineDefinitionChanges();
            window.Close();
        }
    }

    private static void RaiseMouse(UIElement element, RoutedEvent routedEvent) =>
        element.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = routedEvent });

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
