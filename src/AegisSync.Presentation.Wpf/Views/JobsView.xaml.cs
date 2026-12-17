using System;
using System.ComponentModel;
using System.Media;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AegisSync.Presentation;
using AegisSync.Presentation.Wpf.Services;

namespace AegisSync.Presentation.Wpf.Views;

// Coordinates WPF selection, editor focus and polling for the current jobs view.
public partial class JobsView : UserControl
{
    private const string PaneDragFormat = "AegisSync.JobsPane";
    private const double PaneTitleDragHeight = 30;
    private static readonly PaneId[] DefaultLeftPaneOrder = [PaneId.NamedJobs];
    private static readonly PaneId[] DefaultRightPaneOrder = [PaneId.SelectedJob, PaneId.Runs, PaneId.RunDetails];
    private static readonly string[] DefaultJobDefinitionColumnOrder =
        ["Name", "Kind", "Pairs", "Status", "LastRun", "TotalRuns"];
    private readonly DispatcherTimer _timer;
    private readonly ProgressPollCadence _progressCadence = new();
    private readonly UiLayoutStore _layoutStore;
    private readonly Func<Window?, string, MessageBoxButton, MessageBoxResult> _promptForUnsavedEdits;
    private readonly GridLength _defaultJobsListWidth;
    private readonly GridLength _defaultJobDetailsWidth;
    private readonly (DataGridColumn Column, DataGridLength Width, int Index)[] _defaultColumns;
    private JobsLayoutState? _appliedLayout;
    private bool _isRefreshing;
    private CancellationTokenSource? _activeDetailsPoll;
    private Window? _ownerWindow;
    private JobDetailsViewModel? _subscribedRunDetails;
    private JobsListViewModel? _subscribedJobsList;
    private bool _isApplyingDefinitionSelection;
    private bool _isResolvingOwnerClose;
    private int _openInlineDropDowns;
    private Point? _folderPairDragStart;
    private EditableFolderPair? _draggedFolderPair;
    private Point? _paneDragStart;
    private PaneId? _draggedPane;
    private bool _isApplyingJobDefinitionColumnOrder;

    public JobsView()
        : this(UiLayoutStore.Shared, ShowUnsavedEditsPrompt)
    {
    }

    internal JobsView(UiLayoutStore layoutStore, Func<Window?, string, MessageBoxButton, MessageBoxResult> promptForUnsavedEdits)
    {
        _layoutStore = layoutStore;
        _promptForUnsavedEdits = promptForUnsavedEdits;
        InitializeComponent();
        _defaultJobsListWidth = JobsListColumn.Width;
        _defaultJobDetailsWidth = JobDetailsColumn.Width;
        DataGrid[] grids = [JobDefinitionsGrid, FolderPairsGrid, RunsGrid, JobDetailsEventsGrid];
        _defaultColumns = grids.SelectMany(grid =>
            grid.Columns.Select((column, index) => (column, column.Width, index))).ToArray();
        // Poll only live run details. The job list/editor refresh is user-triggered so editing
        // controls, drop-downs, and context menus keep ownership of their interaction state.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += OnTimerTick;
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) => UpdateDetailsPolling();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _layoutStore.LayoutReset += OnLayoutReset;
        ApplySavedLayout();
        AttachOwnerWindow();
        SubscribeToRunDetails();
        SubscribeToJobsList(DataContext as JobsListViewModel);
        ResetFolderPairsPaneHeight();
        UpdateDetailsPolling();
        await RefreshJobsViewAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        CancelDetailsPoll();
        _layoutStore.LayoutReset -= OnLayoutReset;
        SaveLayout();
        if (_ownerWindow is not null)
        {
            _ownerWindow.Closing -= OnOwnerWindowClosing;
            _ownerWindow = null;
        }
        SubscribeToRunDetails(null);
        SubscribeToJobsList(null);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        CancelDetailsPoll();
        SubscribeToRunDetails();
        SubscribeToJobsList(DataContext as JobsListViewModel);
        UpdateDetailsPolling();
    }

    private void AttachOwnerWindow()
    {
        var owner = Window.GetWindow(this);
        if (owner is null || ReferenceEquals(owner, _ownerWindow))
            return;

        if (_ownerWindow is not null)
            _ownerWindow.Closing -= OnOwnerWindowClosing;

        _ownerWindow = owner;
        _ownerWindow.Closing += OnOwnerWindowClosing;
    }

    private async void OnOwnerWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        SaveLayout();

        if (e.Cancel || sender is not Window owner)
            return;

        if (_isResolvingOwnerClose)
        {
            e.Cancel = true;
            return;
        }
        if (DataContext is not JobsListViewModel { HasUnsavedInlineDefinitionChanges: true } vm)
            return;

        e.Cancel = true;
        _isResolvingOwnerClose = true;
        bool canClose;
        try
        {
            // WPF completes the cancelled Closing event before a save or discard can close the window again.
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            canClose = IsCurrentOwner(owner, vm) &&
                (!vm.HasUnsavedInlineDefinitionChanges ||
                 await ResolveUnsavedInlineDefinitionEditsAsync(vm, UnsavedInlineEditAction.CloseApplication));
        }
        finally
        {
            _isResolvingOwnerClose = false;
        }

        if (canClose && IsCurrentOwner(owner, vm))
            owner.Close();
    }

    private bool IsCurrentOwner(Window owner, JobsListViewModel vm) =>
        ReferenceEquals(_ownerWindow, owner) && ReferenceEquals(DataContext, vm);

    private void OnSplitterDragCompleted(object sender, DragCompletedEventArgs e) => SaveLayout();

    private void OnJobDefinitionsGridColumnReordered(object sender, DataGridColumnEventArgs e)
    {
        if (_isApplyingJobDefinitionColumnOrder)
            return;

        SaveLayout();
    }

    private void OnPaneHeaderPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _paneDragStart = null;
        _draggedPane = null;

        if (IsPaneHeaderInteractiveElement(e.OriginalSource as DependencyObject))
            return;

        if (sender is not FrameworkElement { Tag: string paneIdText } ||
            !TryParsePaneId(paneIdText, out var paneId) ||
            !IsPaneTitleDragSurface(sender, e))
        {
            return;
        }

        _paneDragStart = e.GetPosition(JobsLayoutRoot);
        _draggedPane = paneId;
        e.Handled = true;
    }

    private void OnPaneHeaderPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed ||
            _paneDragStart is not { } start ||
            _draggedPane is not { } paneId)
        {
            return;
        }

        var current = e.GetPosition(JobsLayoutRoot);
        if (Math.Abs(current.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var data = new DataObject();
        data.SetData(PaneDragFormat, paneId.ToString());
        DragDrop.DoDragDrop(JobsLayoutRoot, data, DragDropEffects.Move);
        _paneDragStart = null;
        _draggedPane = null;
        e.Handled = true;
    }

    private void OnPaneHostDragOver(object sender, DragEventArgs e)
    {
        e.Effects = TryGetDraggedPane(e, out _)
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnPaneHostDrop(object sender, DragEventArgs e)
    {
        if (sender is not Grid host ||
            !TryGetDraggedPane(e, out var paneId))
        {
            return;
        }

        var leftOrder = GetPaneOrder(LeftPaneHost);
        var rightOrder = GetPaneOrder(RightPaneHost);
        leftOrder.Remove(paneId);
        rightOrder.Remove(paneId);

        var targetOrder = ReferenceEquals(host, LeftPaneHost) ? leftOrder : rightOrder;
        var targetIndex = ResolvePaneDropIndex(host, e.GetPosition(host));
        targetOrder.Insert(Math.Clamp(targetIndex, 0, targetOrder.Count), paneId);

        ApplyPaneLayout(leftOrder, rightOrder);
        SaveLayout();
        e.Handled = true;
    }

    private void SubscribeToRunDetails()
    {
        var details = DataContext is JobsListViewModel vm ? vm.Details : null;
        SubscribeToRunDetails(details);
    }

    private void SubscribeToRunDetails(JobDetailsViewModel? details)
    {
        if (ReferenceEquals(_subscribedRunDetails, details))
            return;

        if (_subscribedRunDetails is not null)
        {
            _subscribedRunDetails.LiveFileEventsChanged -= OnLiveFileEventsChanged;
            _subscribedRunDetails.LiveRunTerminalStatusReached -= OnLiveRunTerminalStatusReached;
        }

        _subscribedRunDetails = details;

        if (_subscribedRunDetails is not null)
        {
            _subscribedRunDetails.LiveFileEventsChanged += OnLiveFileEventsChanged;
            _subscribedRunDetails.LiveRunTerminalStatusReached += OnLiveRunTerminalStatusReached;
        }
    }

    private void OnLiveRunTerminalStatusReached(object? sender, EventArgs e)
    {
        if (sender is JobDetailsViewModel { PlayCompletionSounds: true })
            PlayCompletionSound();
    }

    private static void PlayCompletionSound()
    {
        try { SystemSounds.Asterisk.Play(); }
        catch { }
    }

    private void SubscribeToJobsList(JobsListViewModel? jobsList)
    {
        if (ReferenceEquals(_subscribedJobsList, jobsList))
            return;

        if (_subscribedJobsList is not null)
            _subscribedJobsList.PropertyChanged -= OnJobsListPropertyChanged;

        _subscribedJobsList = jobsList;

        if (_subscribedJobsList is not null)
            _subscribedJobsList.PropertyChanged += OnJobsListPropertyChanged;

        ResetFolderPairsPaneHeight();
    }

    private void OnJobsListPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(JobsListViewModel.SelectedDefinition))
            ResetFolderPairsPaneHeight();
    }

    private void ResetFolderPairsPaneHeight()
    {
        if (!IsLoaded)
            return;

        FolderPairsPaneRow.Height = GridLength.Auto;
    }

    private void OnLiveFileEventsChanged(object? sender, EventArgs e)
    {
        if (sender is not JobDetailsViewModel { IsRunning: true, IsDeepVerification: false, LiveFileEvents.Count: > 0 } details)
            return;

        var last = details.LiveFileEvents[details.LiveFileEvents.Count - 1];
        Dispatcher.BeginInvoke(
            () => JobDetailsEventsGrid.ScrollIntoView(last),
            DispatcherPriority.Background);
    }

    private async void OnAddDefinitionClick(object sender, RoutedEventArgs e) =>
        await OpenNewDefinitionEditorAsync();

    private async void OnEditDefinitionClick(object sender, RoutedEventArgs e) =>
        await OpenSelectedDefinitionEditorAsync();

    private async void OnCopyDefinitionClick(object sender, RoutedEventArgs e) =>
        await OpenSelectedDefinitionCopyEditorAsync();

    private async void OnDeleteDefinitionClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not JobsListViewModel { SelectedDefinition: { } selected } vm)
            return;

        var owner = Window.GetWindow(this);
        var confirmed = MessageBox.Show(
            owner,
            $"Delete job '{selected.Name}'?\n\nThis removes the saved job definition and discards any unsaved folder-pair edits for it in the Jobs pane. Existing run history is not deleted.",
            "Delete job",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (confirmed != MessageBoxResult.Yes)
            return;

        await vm.DeleteSelectedDefinitionAsync();
    }

    private async void OnDefinitionGridMouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is DataGrid { SelectedItem: JobDefinitionRowViewModel })
            await OpenSelectedDefinitionEditorAsync();
    }

    private async void OnDefinitionsGridPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isApplyingDefinitionSelection || DataContext is not JobsListViewModel vm)
            return;

        var row = FindVisualParent<DataGridRow>(e.OriginalSource as DependencyObject);
        if (row?.Item is not JobDefinitionRowViewModel target ||
            ReferenceEquals(target, vm.SelectedDefinition) ||
            !vm.InlineDefinitionEditor.IsDirty)
        {
            return;
        }

        e.Handled = true;
        if (!await ResolveUnsavedInlineDefinitionEditsAsync(vm, UnsavedInlineEditAction.SwitchJob))
            return;

        ApplyDefinitionSelection(target);
    }

    private async void OnDefinitionsGridPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isApplyingDefinitionSelection ||
            DataContext is not JobsListViewModel vm ||
            !vm.InlineDefinitionEditor.IsDirty)
        {
            return;
        }

        var target = ResolveKeyboardDefinitionSelection(e.Key);
        if (target is null || ReferenceEquals(target, vm.SelectedDefinition))
            return;

        e.Handled = true;
        if (!await ResolveUnsavedInlineDefinitionEditsAsync(vm, UnsavedInlineEditAction.SwitchJob))
            return;

        ApplyDefinitionSelection(target);
    }

    private async Task<bool> ResolveUnsavedInlineDefinitionEditsAsync(
        JobsListViewModel vm,
        UnsavedInlineEditAction action)
    {
        var displayName = string.IsNullOrWhiteSpace(vm.InlineDefinitionEditor.ProfileDisplayName)
            ? "the current job"
            : vm.InlineDefinitionEditor.ProfileDisplayName;
        var target = action == UnsavedInlineEditAction.CloseApplication
            ? "closing AegisSync"
            : "switching jobs";
        var cancelText = action == UnsavedInlineEditAction.CloseApplication
            ? "Cancel keeps AegisSync open."
            : "Cancel keeps the current job selected.";
        var owner = Window.GetWindow(this);

        if (vm.InlineDefinitionEditor.IsBusy)
        {
            _promptForUnsavedEdits(owner, $"Wait for the folder-pair operation to finish before {target}.", MessageBoxButton.OK);
            return false;
        }

        MessageBoxResult result;
        if (vm.CanSaveInlineDefinition)
        {
            result = _promptForUnsavedEdits(owner,
                $"Save folder-pair changes for '{displayName}' before {target}?\n\n" +
                "Yes saves the changes and continues.\n" +
                "No continues without saving.\n" +
                cancelText,
                MessageBoxButton.YesNoCancel);
        }
        else
        {
            var reason = vm.InlineDefinitionEditor.SaveRequirementMessage ?? "The folder-pair changes cannot be saved yet.";
            result = _promptForUnsavedEdits(owner,
                $"{reason}\n\nDiscard the folder-pair changes for '{displayName}' before {target}?",
                MessageBoxButton.OKCancel);
        }

        if (result is MessageBoxResult.No or MessageBoxResult.OK)
        {
            vm.AbandonInlineDefinitionChanges();
            return true;
        }

        return result == MessageBoxResult.Yes && await vm.SaveInlineDefinitionEditsIfNeededAsync();
    }

    private static MessageBoxResult ShowUnsavedEditsPrompt(Window? owner, string message, MessageBoxButton buttons) =>
        MessageBox.Show(owner, message, "Unsaved folder-pair changes", buttons, MessageBoxImage.Warning,
            buttons == MessageBoxButton.OK ? MessageBoxResult.OK : MessageBoxResult.Cancel);

    private void ApplyDefinitionSelection(JobDefinitionRowViewModel target)
    {
        if (DataContext is not JobsListViewModel vm)
            return;

        _isApplyingDefinitionSelection = true;
        try
        {
            vm.SelectedDefinition = target;
            JobDefinitionsGrid.SelectedItem = target;
            JobDefinitionsGrid.ScrollIntoView(target);
        }
        finally
        {
            _isApplyingDefinitionSelection = false;
        }
    }

    private JobDefinitionRowViewModel? ResolveKeyboardDefinitionSelection(Key key)
    {
        if (DataContext is not JobsListViewModel vm || vm.JobDefinitions.Count == 0)
            return null;

        var currentIndex = vm.SelectedDefinition is null
            ? -1
            : vm.JobDefinitions.IndexOf(vm.SelectedDefinition);
        if (currentIndex < 0)
            currentIndex = 0;

        var targetIndex = key switch
        {
            Key.Up => Math.Max(0, currentIndex - 1),
            Key.Down => Math.Min(vm.JobDefinitions.Count - 1, currentIndex + 1),
            Key.Home => 0,
            Key.End => vm.JobDefinitions.Count - 1,
            Key.PageUp => Math.Max(0, currentIndex - 10),
            Key.PageDown => Math.Min(vm.JobDefinitions.Count - 1, currentIndex + 10),
            _ => -1
        };

        return targetIndex < 0 ? null : vm.JobDefinitions[targetIndex];
    }

    private void OnInlineComboBoxDropDownOpened(object sender, EventArgs e) =>
        _openInlineDropDowns++;

    private void OnInlineComboBoxDropDownClosed(object sender, EventArgs e) =>
        _openInlineDropDowns = Math.Max(0, _openInlineDropDowns - 1);

    private async void OnFolderPairsGridMouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is DataGrid { SelectedItem: JobFolderPairRowViewModel })
            await OpenSelectedDefinitionEditorAsync();
    }

    private void OnRunsGridMouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (DataContext is not JobsListViewModel vm ||
            FindVisualParent<DataGridRow>(e.OriginalSource as DependencyObject)?.Item is not JobRunRowViewModel run)
        {
            return;
        }

        vm.SelectedRun = run;
        if (vm.OpenSelectedRunCommand.CanExecute(null))
            vm.OpenSelectedRunCommand.Execute(null);
    }

    private void OnFolderPairDragHandlePreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _folderPairDragStart = null;
        _draggedFolderPair = null;

        if (sender is not FrameworkElement { DataContext: EditableFolderPair pair })
            return;

        _folderPairDragStart = e.GetPosition(FolderPairsGrid);
        _draggedFolderPair = pair;
        e.Handled = true;
    }

    private void OnFolderPairDragHandlePreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed ||
            _folderPairDragStart is not { } start ||
            _draggedFolderPair is not { } pair)
        {
            return;
        }

        var current = e.GetPosition(FolderPairsGrid);
        if (Math.Abs(current.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        DragDrop.DoDragDrop(FolderPairsGrid, pair, DragDropEffects.Move);
        _folderPairDragStart = null;
        _draggedFolderPair = null;
        e.Handled = true;
    }

    private void OnFolderPairsGridDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(EditableFolderPair))
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnFolderPairsGridDrop(object sender, DragEventArgs e)
    {
        if (DataContext is not JobsListViewModel vm ||
            e.Data.GetData(typeof(EditableFolderPair)) is not EditableFolderPair pair)
        {
            return;
        }

        var targetRow = FindVisualParent<DataGridRow>(e.OriginalSource as DependencyObject);
        var targetIndex = targetRow?.Item is EditableFolderPair target
            ? vm.InlineDefinitionEditor.FolderPairs.IndexOf(target)
            : vm.InlineDefinitionEditor.FolderPairs.Count - 1;

        vm.InlineDefinitionEditor.MovePair(pair, targetIndex);
        e.Handled = true;
    }

    private async Task OpenSelectedDefinitionEditorAsync()
    {
        if (DataContext is not JobsListViewModel { DefinitionEditor: { } editor } vm)
            return;

        if (!await vm.LoadSelectedDefinitionForEditingAsync())
            return;

        OpenDefinitionEditorWindow(vm, editor, "Edit job definition");
    }

    private async Task OpenSelectedDefinitionCopyEditorAsync()
    {
        if (DataContext is not JobsListViewModel { DefinitionEditor: { } editor } vm)
            return;

        if (!await vm.PrepareSelectedDefinitionCopyForEditingAsync())
            return;

        OpenDefinitionEditorWindow(vm, editor, "Copy job");
    }

    private async Task OpenNewDefinitionEditorAsync()
    {
        if (DataContext is not JobsListViewModel { DefinitionEditor: { } editor } vm)
            return;

        if (!await vm.PrepareEmptyDefinitionForEditingAsync())
            return;

        OpenDefinitionEditorWindow(vm, editor, "Add job", isNewDefinition: true);
    }

    private void OpenDefinitionEditorWindow(
        JobsListViewModel vm,
        ProfileEditorViewModel editor,
        string title,
        bool isNewDefinition = false)
    {
        var owner = Window.GetWindow(this);
        var editorView = new JobDefinitionEditorView { DataContext = editor };
        var window = new Window
        {
            Title = title,
            Owner = owner,
            FontSize = 14,
            Width = 1050,
            Height = 620,
            MinWidth = 800,
            MinHeight = 450,
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
            WindowStartupLocation = owner is null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner,
            Content = editorView
        };
        if (isNewDefinition)
            FocusManager.SetFocusedElement(window, editorView.JobNameTextBox);

        window.Closed += async (_, _) =>
        {
            var savedName = isNewDefinition ? editor.ProfileName : null;
            try { await vm.RefreshAsync(); }
            catch
            {
                // Refresh errors are surfaced through the view model on the next explicit refresh.
            }

            if (!string.IsNullOrWhiteSpace(savedName))
            {
                vm.SelectedDefinition = vm.JobDefinitions.FirstOrDefault(
                    d => string.Equals(d.Key, savedName, StringComparison.OrdinalIgnoreCase));
            }
        };

        window.Show();
    }

    private static void OpenButtonContextMenu(Button button)
    {
        if (button.ContextMenu is not { } menu)
            return;

        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnJobDetailsMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button button)
            OpenButtonContextMenu(button);
    }

    private async void OnOpenWizardTasksClick(object sender, RoutedEventArgs e)
    {
        var tasks = sender is FrameworkElement { Tag: WizardTasksViewModel taggedTasks }
            ? taggedTasks
            : DataContext is JobsListViewModel { WizardTasks: { } viewModelTasks }
                ? viewModelTasks
                : null;

        if (tasks is null || DataContext is not JobsListViewModel vm)
            return;

        if (!await SaveInlineDefinitionEditsForCurrentJobActionAsync(vm))
            return;

        try
        {
            await tasks.RefreshAsync();
        }
        catch
        {
            // Errors are exposed through the WizardTasksViewModel inside the window.
        }

        var owner = Window.GetWindow(this);
        var window = new Window
        {
            Title = "Preparation tasks",
            Owner = owner,
            FontSize = 14,
            Width = 1050,
            Height = 620,
            MinWidth = 800,
            MinHeight = 450,
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
            WindowStartupLocation = owner is null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner,
            Content = new WizardTasksView { DataContext = tasks }
        };

        window.Show();
    }

    private async void OnTimerTick(object? sender, EventArgs e)
    {
        if (!IsVisible || ShouldDeferAutoRefresh())
            return;

        await RefreshLiveRunDetailsAsync();
    }

    private bool ShouldDeferAutoRefresh() =>
        _openInlineDropDowns > 0 ||
        (FolderPairsExpander.IsExpanded && FolderPairsExpander.IsKeyboardFocusWithin);

    private async Task RefreshLiveRunDetailsAsync()
    {
        if (_isRefreshing || _activeDetailsPoll is not null)
            return;

        if (DataContext is not JobsListViewModel { Details: { NeedsActivityPolling: true, IsLoading: false } details })
            return;

        using var request = new CancellationTokenSource();
        _activeDetailsPoll = request;
        var previousStatus = details.Status;
        var previousEvents = details.Events.Count;
        try
        {
            await details.RefreshAsync(request.Token);
        }
        catch
        {
            // Live refresh errors are surfaced inside the run details view model.
        }
        finally
        {
            if (ReferenceEquals(_activeDetailsPoll, request))
            {
                _activeDetailsPoll = null;
                _timer.Interval = _progressCadence.Observe(
                    details.Status != previousStatus || details.Events.Count != previousEvents);
            }
        }
    }

    private void UpdateDetailsPolling()
    {
        if (!IsLoaded || !IsVisible)
        {
            _timer.Stop();
            CancelDetailsPoll();
            return;
        }

        _timer.Interval = _progressCadence.Observe(changed: true);
        _timer.Start();
    }

    private void CancelDetailsPoll()
    {
        _activeDetailsPoll?.Cancel();
        _activeDetailsPoll = null;
    }

    private async Task RefreshJobsViewAsync()
    {
        if (_isRefreshing)
            return;

        if (DataContext is not JobsListViewModel vm) return;
        _isRefreshing = true;
        try
        {
            await vm.RefreshAsync();
        }
        catch
        {
            // Refresh errors are surfaced via vm.ErrorMessage.
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private void ApplyPaneLayout(IReadOnlyList<PaneId> leftOrder, IReadOnlyList<PaneId> rightOrder)
    {
        var normalized = NormalizePaneLayout(leftOrder, rightOrder);
        ApplyPaneHostLayout(LeftPaneHost, normalized.Left);
        ApplyPaneHostLayout(RightPaneHost, normalized.Right);
    }

    private void ApplyPaneHostLayout(Grid host, IReadOnlyList<PaneId> order)
    {
        host.Children.Clear();
        host.RowDefinitions.Clear();

        for (var i = 0; i < order.Count; i++)
        {
            var pane = GetPane(order[i]);
            RemoveFromCurrentParent(pane);

            host.RowDefinitions.Add(new RowDefinition
            {
                Height = GetDefaultPaneHeight(order[i], isLast: i == order.Count - 1),
                MinHeight = GetPaneMinimumHeight(order[i])
            });

            Grid.SetRow(pane, host.RowDefinitions.Count - 1);
            Grid.SetColumn(pane, 0);
            host.Children.Add(pane);

            if (i == order.Count - 1)
                continue;

            host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            var splitter = new GridSplitter
            {
                Height = 8,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                ResizeDirection = GridResizeDirection.Rows,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                Style = (Style)FindResource("HorizontalSplitterStyle")
            };
            splitter.DragCompleted += OnSplitterDragCompleted;
            Grid.SetRow(splitter, host.RowDefinitions.Count - 1);
            host.Children.Add(splitter);
        }
    }

    private (IReadOnlyList<PaneId> Left, IReadOnlyList<PaneId> Right) NormalizePaneLayout(
        IReadOnlyList<PaneId> leftOrder,
        IReadOnlyList<PaneId> rightOrder)
    {
        var known = new HashSet<PaneId>();
        var left = new List<PaneId>();
        var right = new List<PaneId>();

        AddKnown(leftOrder, left);
        AddKnown(rightOrder, right);

        foreach (var pane in DefaultLeftPaneOrder.Concat(DefaultRightPaneOrder))
        {
            if (known.Add(pane))
                right.Add(pane);
        }

        return left.Count == 0 && right.Count == 0
            ? (DefaultLeftPaneOrder, DefaultRightPaneOrder)
            : (left, right);

        void AddKnown(IEnumerable<PaneId> source, List<PaneId> target)
        {
            foreach (var pane in source)
            {
                if (known.Add(pane))
                    target.Add(pane);
            }
        }
    }

    private List<PaneId> GetPaneOrder(Grid host) =>
        host.Children
            .OfType<GroupBox>()
            .Select(pane => TryParsePaneId(pane.Tag as string, out var id) ? id : (PaneId?)null)
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .ToList();

    private int ResolvePaneDropIndex(Grid host, Point dropPoint)
    {
        var panes = host.Children.OfType<GroupBox>().ToList();
        for (var i = 0; i < panes.Count; i++)
        {
            var paneTop = panes[i].TranslatePoint(new Point(0, 0), host).Y;
            var paneMiddle = paneTop + panes[i].ActualHeight / 2;
            if (dropPoint.Y < paneMiddle)
                return i;
        }

        return panes.Count;
    }

    private GroupBox GetPane(PaneId paneId) => paneId switch
    {
        PaneId.NamedJobs => NamedJobsPane,
        PaneId.SelectedJob => SelectedJobPane,
        PaneId.Runs => RunsPane,
        PaneId.RunDetails => RunDetailsPane,
        _ => throw new ArgumentOutOfRangeException(nameof(paneId), paneId, null)
    };

    private static GridLength GetDefaultPaneHeight(PaneId paneId, bool isLast) => paneId switch
    {
        PaneId.SelectedJob => GridLength.Auto,
        PaneId.Runs => new GridLength(170),
        PaneId.NamedJobs => isLast ? new GridLength(1, GridUnitType.Star) : new GridLength(240),
        PaneId.RunDetails => isLast ? new GridLength(1, GridUnitType.Star) : new GridLength(280),
        _ => new GridLength(1, GridUnitType.Star)
    };

    private static double GetPaneMinimumHeight(PaneId paneId) => paneId switch
    {
        PaneId.SelectedJob => 110,
        PaneId.Runs => 100,
        PaneId.NamedJobs => 140,
        PaneId.RunDetails => 170,
        _ => 100
    };

    private static void RemoveFromCurrentParent(FrameworkElement element)
    {
        if (element.Parent is Panel panel)
            panel.Children.Remove(element);
    }

    private static bool TryParsePaneId(string? value, out PaneId paneId) =>
        Enum.TryParse(value, ignoreCase: true, out paneId);

    private static bool TryGetDraggedPane(DragEventArgs e, out PaneId paneId)
    {
        paneId = default;
        return e.Data.GetDataPresent(PaneDragFormat) &&
               TryParsePaneId(e.Data.GetData(PaneDragFormat) as string, out paneId);
    }

    private static bool IsPaneTitleDragSurface(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element)
            return false;

        if (element is not GroupBox)
            return true;

        return e.GetPosition(element).Y <= PaneTitleDragHeight;
    }

    private static bool IsPaneHeaderInteractiveElement(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase or TextBoxBase or ComboBox)
                return true;

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private void OnLayoutReset(object? sender, EventArgs e) => ApplySavedLayout();

    private void ApplySavedLayout()
    {
        var layout = _layoutStore.Load().Jobs;
        if (ReferenceEquals(layout, _appliedLayout))
            return;

        if (_appliedLayout is not null)
        {
            // A reset can arrive while Jobs is visible or before it is opened again.
            RestoreDefaultColumns();
            FolderPairsExpander.IsExpanded = true;
            ResetFolderPairsPaneHeight();
        }

        var hasSavedWidths = IsPositive(layout.JobsListWeight) && IsPositive(layout.DetailsWeight);
        JobsListColumn.Width = hasSavedWidths
            ? new GridLength(layout.JobsListWeight!.Value, GridUnitType.Star)
            : _defaultJobsListWidth;
        JobDetailsColumn.Width = hasSavedWidths
            ? new GridLength(layout.DetailsWeight!.Value, GridUnitType.Star)
            : _defaultJobDetailsWidth;

        var leftOrder = ParsePaneOrder(layout.LeftPanes, DefaultLeftPaneOrder);
        var rightOrder = ParsePaneOrder(layout.RightPanes, DefaultRightPaneOrder);
        ApplyPaneLayout(leftOrder, rightOrder);
        ApplyJobDefinitionColumnOrder(layout.JobDefinitionColumns);

        _appliedLayout = layout;
    }

    private void RestoreDefaultColumns()
    {
        _isApplyingJobDefinitionColumnOrder = true;
        try
        {
            foreach (var (column, width, index) in _defaultColumns)
            {
                column.Width = width;
                column.DisplayIndex = index;
            }
        }
        finally
        {
            _isApplyingJobDefinitionColumnOrder = false;
        }
    }

    private void SaveLayout()
    {
        if (_appliedLayout is null ||
            JobsListColumn.ActualWidth <= 0 ||
            JobDetailsColumn.ActualWidth <= 0)
        {
            return;
        }

        _layoutStore.Update(state =>
        {
            if (!ReferenceEquals(state.Jobs, _appliedLayout))
                return;

            var useStarWidths = JobsListColumn.Width.IsStar && JobDetailsColumn.Width.IsStar;
            state.Jobs.JobsListWeight = useStarWidths ? JobsListColumn.Width.Value : JobsListColumn.ActualWidth;
            state.Jobs.DetailsWeight = useStarWidths ? JobDetailsColumn.Width.Value : JobDetailsColumn.ActualWidth;
            state.Jobs.LeftPanes = GetPaneOrder(LeftPaneHost).Select(pane => pane.ToString()).ToList();
            state.Jobs.RightPanes = GetPaneOrder(RightPaneHost).Select(pane => pane.ToString()).ToList();
            state.Jobs.JobDefinitionColumns = GetJobDefinitionColumnOrder();
        });
    }

    private void ApplyJobDefinitionColumnOrder(IReadOnlyList<string>? savedOrder)
    {
        var order = NormalizeJobDefinitionColumnOrder(savedOrder);
        var columnsById = JobDefinitionsGrid.Columns
            .Select(column => new { Column = column, Id = GetJobDefinitionColumnId(column) })
            .Where(item => item.Id is not null)
            .ToDictionary(item => item.Id!, item => item.Column, StringComparer.OrdinalIgnoreCase);

        _isApplyingJobDefinitionColumnOrder = true;
        try
        {
            for (var i = 0; i < order.Count; i++)
            {
                if (columnsById.TryGetValue(order[i], out var column))
                    column.DisplayIndex = i;
            }
        }
        finally
        {
            _isApplyingJobDefinitionColumnOrder = false;
        }
    }

    private List<string> GetJobDefinitionColumnOrder() =>
        JobDefinitionsGrid.Columns
            .OrderBy(column => column.DisplayIndex)
            .Select(GetJobDefinitionColumnId)
            .Where(id => id is not null)
            .Select(id => id!)
            .ToList();

    private static IReadOnlyList<string> NormalizeJobDefinitionColumnOrder(IReadOnlyList<string>? savedOrder)
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        if (savedOrder is not null)
        {
            foreach (var id in savedOrder)
            {
                if (DefaultJobDefinitionColumnOrder.Contains(id, StringComparer.OrdinalIgnoreCase) &&
                    known.Add(id))
                {
                    result.Add(id);
                }
            }
        }

        foreach (var id in DefaultJobDefinitionColumnOrder)
        {
            if (known.Add(id))
                result.Add(id);
        }

        return result;
    }

    private string? GetJobDefinitionColumnId(DataGridColumn column)
    {
        if (ReferenceEquals(column, JobDefinitionNameColumn)) return "Name";
        if (ReferenceEquals(column, JobDefinitionKindColumn)) return "Kind";
        if (ReferenceEquals(column, JobDefinitionPairsColumn)) return "Pairs";
        if (ReferenceEquals(column, JobDefinitionStatusColumn)) return "Status";
        if (ReferenceEquals(column, JobDefinitionLastRunColumn)) return "LastRun";
        if (ReferenceEquals(column, JobDefinitionTotalRunsColumn)) return "TotalRuns";
        return null;
    }

    private static IReadOnlyList<PaneId> ParsePaneOrder(IReadOnlyList<string>? values, IReadOnlyList<PaneId> fallback)
    {
        if (values is null || values.Count == 0)
            return fallback;

        var result = values
            .Select(value => TryParsePaneId(value, out var pane) ? pane : (PaneId?)null)
            .Where(pane => pane is not null)
            .Select(pane => pane!.Value)
            .ToArray();

        return result.Length == 0 ? fallback : result;
    }

    private static bool IsPositive(double? value) => value is > 0;

    private static async Task<bool> SaveInlineDefinitionEditsForCurrentJobActionAsync(JobsListViewModel vm) =>
        await vm.SaveInlineDefinitionEditsIfNeededAsync();

    private static T? FindVisualParent<T>(DependencyObject? source)
        where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T match)
                return match;

            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }

    // Defines the unsaved inline edit action choices understood by the workflow.
    private enum UnsavedInlineEditAction
    {
        SwitchJob,
        CloseApplication
    }

    // Defines the pane ID choices understood by the workflow.
    private enum PaneId
    {
        NamedJobs,
        SelectedJob,
        Runs,
        RunDetails
    }
}
