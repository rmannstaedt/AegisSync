using System.Media;
using System.Threading;
using System.Windows;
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
    private readonly ProgressPollCadence _progressCadence = new();
    private JobDetailsViewModel? _subscribedRunDetails;
    private NewJobWizardViewModel? _subscribedWizard;
    private CancellationTokenSource? _activePoll;

    public NewJobView()
    {
        InitializeComponent();
        _runProgressTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _runProgressTimer.Tick += OnRunProgressTimerTick;
        AddHandler(
            Mouse.PreviewMouseDownEvent,
            new MouseButtonEventHandler(OnPlanReviewRootPreviewMouseDown),
            true);

        DataContextChanged += (_, _) =>
        {
            CancelPoll();
            SubscribeToWizard();
            UpdatePolling();
        };
        IsVisibleChanged += (_, _) => UpdatePolling();
        Loaded += async (_, _) =>
        {
            SubscribeToWizard();
            UpdatePolling();
            if (DataContext is NewJobWizardViewModel vm)
                await vm.RefreshProfilesAsync();
        };
        Unloaded += (_, _) =>
        {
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
            _subscribedWizard.PreparationCompleted -= OnPreparationCompleted;

        _subscribedWizard = wizard;

        if (_subscribedWizard is not null)
            _subscribedWizard.PreparationCompleted += OnPreparationCompleted;

        SubscribeToRunDetails(_subscribedWizard?.RunDetails);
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
        Dispatcher.BeginInvoke(
            () =>
            {
                PlanReviewViewportContext.UpdateFromVisibleRows(PlanReviewGrid);
                UpdatePlanReviewScrollCornerMask();
            },
            DispatcherPriority.Loaded);
    }

    private void OnPlanReviewGridSizeChanged(object sender, SizeChangedEventArgs e) =>
        Dispatcher.BeginInvoke(UpdatePlanReviewScrollCornerMask, DispatcherPriority.Loaded);

    private void OnPlanReviewGridScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        PlanReviewViewportContext.UpdateFromVisibleRows(PlanReviewGrid);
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

        if (FindVisualAncestor<ToggleButton>(source) is not ToggleButton
            {
                DataContext: SyncPlanRowViewModel clickedRow,
                Tag: string approval
            })
        {
            if (FindVisualAncestor<DataGridRow>(source) is { DataContext: SyncPlanRowViewModel row } &&
                ReferenceEquals(vm.PlanReviewStep.SelectedReviewRow, row) &&
                !vm.PlanReviewStep.IsDetailsPaneVisible)
            {
                vm.PlanReviewStep.ShowDetailsPane();
            }

            return;
        }

        var selectedRows = GetSelectedPlanReviewActionRows();
        var targetRows = selectedRows.Contains(clickedRow)
            ? selectedRows
            : [clickedRow];

        vm.PlanReviewStep.ApplyApprovalToRows(targetRows, approval);
        e.Handled = true;
    }

    private void OnPlanReviewDecisionClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not NewJobWizardViewModel vm ||
            sender is not FrameworkElement { DataContext: SyncPlanRowViewModel clickedRow, Tag: string approval })
        {
            return;
        }

        var selectedRows = GetSelectedPlanReviewActionRows();
        var targetRows = selectedRows.Contains(clickedRow)
            ? selectedRows
            : [clickedRow];

        vm.PlanReviewStep.ApplyApprovalToRows(targetRows, approval);
        e.Handled = true;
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
