using System.Media;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf.Views;

// Handles WPF review viewport, progress polling and completion sounds.
public partial class NewJobView : UserControl
{
    private readonly DispatcherTimer _runProgressTimer;
    private readonly HoverChoicePopup<Button> _reviewActionHover;
    private ContextMenu? _reviewClickMenu;
    private readonly ProgressPollCadence _progressCadence = new();
    private JobDetailsViewModel? _subscribedRunDetails;
    private NewJobWizardViewModel? _subscribedWizard;
    private CancellationTokenSource? _activePoll;
    private SyncPlanRowViewModel[] _reviewSelectionBeforeAction = [];

    public NewJobView()
    {
        InitializeComponent();
        _reviewActionHover = new(ReviewActionHoverPopup, ReviewActionHoverChoices, BuildReviewHoverChoices);
        PlanReviewGrid.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, PlanReviewGrid))
                _reviewActionHover.Close();
        };
        _runProgressTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _runProgressTimer.Tick += OnRunProgressTimerTick;
        AddHandler(
            Mouse.PreviewMouseDownEvent,
            new MouseButtonEventHandler(OnPlanReviewRootPreviewMouseDown),
            true);

        DataContextChanged += (_, _) =>
        {
            _reviewActionHover.Close();
            CancelPoll();
            SubscribeToWizard();
            UpdatePolling();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
                _reviewActionHover.Close();
            UpdatePolling();
        };
        Loaded += async (_, _) =>
        {
            SubscribeToWizard();
            UpdatePolling();
            if (DataContext is NewJobWizardViewModel vm)
                await vm.RefreshProfilesAsync();
        };
        Unloaded += (_, _) =>
        {
            _reviewActionHover.Close();
            _runProgressTimer.Stop();
            CancelPoll();
            SubscribeToWizard(null);
            SubscribeToRunDetails(null);
        };
    }

    private async void OnRunProgressTimerTick(object? sender, EventArgs e)
    {
        if (!IsLoaded || !IsVisible || _activePoll is not null ||
            DataContext is not NewJobWizardViewModel vm ||
            (vm.CurrentStep != WizardStep.Submit && !vm.CanRefreshReviewedRunExecution))
        {
            return;
        }

        using var request = new CancellationTokenSource();
        _activePoll = request;
        var oldReview = vm.PlanReviewStep.RunExecutionProgress;
        var oldRows = vm.ReviewRowRevision;
        var oldDetails = vm.RunDetails.Status;
        try
        {
            if (vm.CanRefreshReviewedRunExecution)
                await vm.RefreshReviewedRunExecutionAsync(request.Token);
            else if (vm.RunDetails is { HasRunId: true, IsLoading: false })
                await vm.RunDetails.RefreshAsync(request.Token);
        }
        catch
        {
            // Refresh errors are exposed through the relevant view model on the next explicit refresh.
        }
        finally
        {
            if (ReferenceEquals(_activePoll, request))
            {
                _activePoll = null;
                _runProgressTimer.Interval = _progressCadence.Observe(
                    oldReview != vm.PlanReviewStep.RunExecutionProgress || oldRows != vm.ReviewRowRevision ||
                    oldDetails != vm.RunDetails.Status);
            }
        }
    }

    private void UpdatePolling()
    {
        if (!IsLoaded || !IsVisible)
        {
            _runProgressTimer.Stop();
            CancelPoll();
            return;
        }

        _runProgressTimer.Interval = _progressCadence.Observe(changed: true);
        _runProgressTimer.Start();
    }

    private void CancelPoll()
    {
        _activePoll?.Cancel();
        _activePoll = null;
    }

    private void SubscribeToRunDetails()
    {
        var runDetails = DataContext is NewJobWizardViewModel vm ? vm.RunDetails : null;
        SubscribeToRunDetails(runDetails);
    }

    private void SubscribeToWizard() =>
        SubscribeToWizard(DataContext as NewJobWizardViewModel);

    private void SubscribeToWizard(NewJobWizardViewModel? wizard)
    {
        if (ReferenceEquals(_subscribedWizard, wizard))
        {
            SubscribeToRunDetails(wizard?.RunDetails);
            return;
        }

        if (_subscribedWizard is not null)
        {
            _subscribedWizard.PreparationCompleted -= OnPreparationCompleted;
            _subscribedWizard.PlanReviewStep.ReviewActionRowsChanging -= OnReviewActionRowsChanging;
            _subscribedWizard.PlanReviewStep.ReviewActionRowsChanged -= OnReviewActionRowsChanged;
        }

        _reviewSelectionBeforeAction = [];
        _subscribedWizard = wizard;

        if (_subscribedWizard is not null)
        {
            _subscribedWizard.PreparationCompleted += OnPreparationCompleted;
            _subscribedWizard.PlanReviewStep.ReviewActionRowsChanging += OnReviewActionRowsChanging;
            _subscribedWizard.PlanReviewStep.ReviewActionRowsChanged += OnReviewActionRowsChanged;
        }

        SubscribeToRunDetails(_subscribedWizard?.RunDetails);
    }

    private void OnReviewActionRowsChanging(object? sender, EventArgs e) =>
        _reviewSelectionBeforeAction = PlanReviewGrid.SelectedItems.OfType<SyncPlanRowViewModel>().ToArray();

    private void OnReviewActionRowsChanged(object? sender, EventArgs e)
    {
        var previousRows = _reviewSelectionBeforeAction;
        _reviewSelectionBeforeAction = [];
        if (previousRows.Length == 0 || sender is not PlanReviewStepViewModel review)
            return;

        var selectedRows = review.MatchVisibleReviewRows(previousRows);
        var primary = review.SelectedReviewRow;
        PlanReviewGrid.UnselectAll();
        if (primary is not null && selectedRows.Contains(primary))
            PlanReviewGrid.SelectedItems.Add(primary);
        foreach (var row in selectedRows)
        {
            if (!ReferenceEquals(row, primary))
                PlanReviewGrid.SelectedItems.Add(row);
        }
    }

    private void SubscribeToRunDetails(JobDetailsViewModel? runDetails)
    {
        if (ReferenceEquals(_subscribedRunDetails, runDetails))
            return;

        if (_subscribedRunDetails is not null)
        {
            _subscribedRunDetails.LiveFileEventsChanged -= OnLiveFileEventsChanged;
            _subscribedRunDetails.LiveRunTerminalStatusReached -= OnLiveRunTerminalStatusReached;
        }

        _subscribedRunDetails = runDetails;

        if (_subscribedRunDetails is not null)
        {
            _subscribedRunDetails.LiveFileEventsChanged += OnLiveFileEventsChanged;
            _subscribedRunDetails.LiveRunTerminalStatusReached += OnLiveRunTerminalStatusReached;
        }
    }

    private void OnPreparationCompleted(object? sender, EventArgs e)
    {
        if (sender is NewJobWizardViewModel { PlayCompletionSounds: true })
            PlayCompletionSound();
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

    private void OnLiveFileEventsChanged(object? sender, EventArgs e)
    {
        if (DataContext is not NewJobWizardViewModel { CurrentStep: WizardStep.Submit } ||
            sender is not JobDetailsViewModel { IsDeepVerification: false, LiveFileEvents.Count: > 0 } details)
        {
            return;
        }

        var last = details.LiveFileEvents[details.LiveFileEvents.Count - 1];
        Dispatcher.BeginInvoke(
            () => RunProgressEventsGrid.ScrollIntoView(last),
            DispatcherPriority.Background);
    }

    private void OnPlanReviewGridLoaded(object sender, RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(UpdatePlanReviewScrollCornerMask, DispatcherPriority.Loaded);
    }

    private void OnPlanReviewGridSizeChanged(object sender, SizeChangedEventArgs e) =>
        Dispatcher.BeginInvoke(UpdatePlanReviewScrollCornerMask, DispatcherPriority.Loaded);

    private void OnPlanReviewGridScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.HorizontalChange != 0 || e.VerticalChange != 0)
            _reviewActionHover.Close();
        UpdatePlanReviewScrollCornerMask();
    }

    private void OnPlanReviewGridPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (PlanReviewViewportContext.HandleReviewGridKeyDown(PlanReviewGrid, e))
            e.Handled = true;
    }

    private void OnPlanReviewRootPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left ||
            DataContext is not NewJobWizardViewModel vm)
        {
            return;
        }

        if (e.OriginalSource is not DependencyObject source ||
            !IsVisualDescendantOf(source, PlanReviewGrid))
        {
            return;
        }

        _reviewActionHover.Close();
        if (FindVisualAncestor<ButtonBase>(source) is not
            {
                DataContext: SyncPlanRowViewModel clickedRow,
                Tag: "ReviewActionMenu" or "Ignore"
            } button)
        {
            if (FindVisualAncestor<DataGridRow>(source) is { DataContext: SyncPlanRowViewModel row } &&
                ReferenceEquals(vm.PlanReviewStep.SelectedReviewRow, row) &&
                !vm.PlanReviewStep.IsDetailsPaneVisible)
            {
                vm.PlanReviewStep.ShowDetailsPane();
            }

            return;
        }

        if (button.Tag is "ReviewActionMenu")
            OpenReviewActionMenu(vm, button, clickedRow);
        else
            _ = vm.ApplyReviewActionAsync(GetTargetReviewRows(clickedRow), ReviewActionChoice.Skip);
        e.Handled = true;
    }

    private async void OnPlanReviewDecisionClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not NewJobWizardViewModel vm ||
            sender is not FrameworkElement { DataContext: SyncPlanRowViewModel clickedRow, Tag: "Ignore" })
        {
            return;
        }

        e.Handled = true;
        await vm.ApplyReviewActionAsync(GetTargetReviewRows(clickedRow), ReviewActionChoice.Skip);
    }

    private void OnReviewActionMenuClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not NewJobWizardViewModel vm ||
            sender is not Button { DataContext: SyncPlanRowViewModel clickedRow } button)
            return;

        e.Handled = true;
        OpenReviewActionMenu(vm, button, clickedRow);
    }

    private void OnReviewActionMenuMouseEnter(object sender, MouseEventArgs e)
    {
        if (_reviewClickMenu?.IsOpen != true && sender is Button button)
            _reviewActionHover.EnterAnchor(button);
    }

    private void OnReviewActionMenuMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is Button button)
            _reviewActionHover.LeaveAnchor(button);
    }

    private IReadOnlyList<Button> BuildReviewHoverChoices(Button button)
    {
        if (DataContext is not NewJobWizardViewModel vm || button.DataContext is not SyncPlanRowViewModel row)
            return [];

        var targetRows = GetTargetReviewRows(row);
        var itemStyle = (Style)FindResource("ReviewDirectionHoverItemStyle");
        return vm.GetReviewActionOptions(targetRows).Select(option =>
        {
            var item = new Button { Style = itemStyle, Content = option, IsEnabled = option.IsEnabled };
            AutomationProperties.SetName(item, option.Label);
            item.Click += async (_, _) =>
            {
                _reviewActionHover.Close();
                if (ReferenceEquals(DataContext, vm))
                    await vm.ApplyReviewActionAsync(targetRows, option.Choice);
            };
            return item;
        }).ToArray();
    }

    private void OpenReviewActionMenu(NewJobWizardViewModel vm, ButtonBase button, SyncPlanRowViewModel clickedRow)
    {
        _reviewActionHover.Close();
        if (!vm.CanChangeReviewActions)
            return;

        var targetRows = GetTargetReviewRows(clickedRow);
        var options = vm.GetReviewActionOptions(targetRows);
        if (options.Count == 0)
            return;

        var menu = new ContextMenu
        {
            Style = (Style)FindResource("ReviewDirectionMenuStyle"),
            PlacementTarget = button,
            Placement = PlacementMode.Bottom
        };
        var itemTemplate = (DataTemplate)FindResource("ReviewDirectionChoiceTemplate");
        foreach (var option in options)
        {
            var item = new MenuItem
            {
                Style = (Style)FindResource("ReviewDirectionMenuItemStyle"),
                IsEnabled = option.IsEnabled,
                Header = option,
                HeaderTemplate = itemTemplate
            };
            AutomationProperties.SetName(item, option.Label);
            item.Click += async (_, _) =>
            {
                if (ReferenceEquals(DataContext, vm))
                    await vm.ApplyReviewActionAsync(targetRows, option.Choice);
            };
            menu.Items.Add(item);
        }

        button.ContextMenu = menu;
        _reviewClickMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_reviewClickMenu, menu))
                _reviewClickMenu = null;
            if (ReferenceEquals(button.ContextMenu, menu))
                button.ContextMenu = null;
        };
        menu.IsOpen = true;
    }

    private SyncPlanRowViewModel[] GetTargetReviewRows(SyncPlanRowViewModel clickedRow)
    {
        var selectedRows = GetSelectedPlanReviewActionRows();
        return selectedRows.Contains(clickedRow)
            ? selectedRows
            : [clickedRow];
    }

    private SyncPlanRowViewModel[] GetSelectedPlanReviewActionRows() =>
        PlanReviewGrid.SelectedItems
            .OfType<SyncPlanRowViewModel>()
            .Concat(PlanReviewGrid.SelectedCells
                .Select(cell => cell.Item)
                .OfType<SyncPlanRowViewModel>())
            .Concat(FindVisualChildren<DataGridRow>(PlanReviewGrid)
                .Where(row => row.IsSelected)
                .Select(row => row.DataContext)
                .OfType<SyncPlanRowViewModel>())
            .Concat(FindVisualChildren<DataGridCell>(PlanReviewGrid)
                .Where(cell => cell.IsSelected)
                .Select(cell => cell.DataContext)
                .OfType<SyncPlanRowViewModel>())
            .Distinct()
            .ToArray();

    private void UpdatePlanReviewScrollCornerMask()
    {
        var verticalScrollBar = FindVerticalScrollBar(PlanReviewGrid);
        var columnHeaders = FindVisualChild<DataGridColumnHeadersPresenter>(PlanReviewGrid);

        if (verticalScrollBar is null ||
            columnHeaders is null ||
            verticalScrollBar.Visibility != Visibility.Visible ||
            verticalScrollBar.ActualWidth <= 0 ||
            columnHeaders.ActualHeight <= 0)
        {
            PlanReviewScrollCornerMask.Visibility = Visibility.Collapsed;
            return;
        }

        PlanReviewScrollCornerMask.Width = verticalScrollBar.ActualWidth;
        PlanReviewScrollCornerMask.Height = columnHeaders.ActualHeight;
        PlanReviewScrollCornerMask.Visibility = Visibility.Visible;
    }

    private static ScrollBar? FindVerticalScrollBar(DependencyObject root)
    {
        var childCount = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < childCount; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is ScrollBar { Orientation: Orientation.Vertical } scrollBar)
                return scrollBar;

            var nested = FindVerticalScrollBar(child);
            if (nested is not null)
                return nested;
        }

        return null;
    }

    private static T? FindVisualChild<T>(DependencyObject root)
        where T : DependencyObject
    {
        var childCount = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < childCount; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
                return match;

            var nested = FindVisualChild<T>(child);
            if (nested is not null)
                return nested;
        }

        return null;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        var childCount = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < childCount; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
                yield return match;

            foreach (var nested in FindVisualChildren<T>(child))
                yield return nested;
        }
    }

    private static T? FindVisualAncestor<T>(DependencyObject child)
        where T : DependencyObject
    {
        var current = child;
        while (current is not null)
        {
            if (current is T match)
                return match;

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private static bool IsVisualDescendantOf(DependencyObject child, DependencyObject ancestor)
    {
        var current = child;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
                return true;

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }
}
