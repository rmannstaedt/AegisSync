using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using AegisSync.Presentation;
using AegisSync.Presentation.Wpf.Services;

namespace AegisSync.Presentation.Wpf.Views;

public partial class JobsView : UserControl
{
    private readonly DispatcherTimer _timer;
    private bool _layoutApplied;
    private bool _isRefreshing;
    private Window? _ownerWindow;
    private JobDetailsViewModel? _subscribedRunDetails;

    public JobsView()
    {
        InitializeComponent();
        // Auto-refresh the named job list + selected run details while the view is loaded.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _timer.Tick += OnTimerTick;
        DataContextChanged += (_, _) => SubscribeToRunDetails();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplySavedLayout();
        AttachOwnerWindow();
        SubscribeToRunDetails();
        _timer.Start();
        await RefreshJobsViewAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        SaveLayout();
        if (_ownerWindow is not null)
        {
            _ownerWindow.Closing -= OnOwnerWindowClosing;
            _ownerWindow = null;
        }
        SubscribeToRunDetails(null);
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

    private void OnOwnerWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e) => SaveLayout();

    private void OnSplitterDragCompleted(object sender, DragCompletedEventArgs e) => SaveLayout();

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
            _subscribedRunDetails.LiveFileEventsChanged -= OnLiveFileEventsChanged;

        _subscribedRunDetails = details;

        if (_subscribedRunDetails is not null)
            _subscribedRunDetails.LiveFileEventsChanged += OnLiveFileEventsChanged;
    }

    private void OnLiveFileEventsChanged(object? sender, EventArgs e)
    {
        if (sender is not JobDetailsViewModel { IsRunning: true, LiveFileEvents.Count: > 0 } details)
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
            $"Delete job '{selected.Name}'?\n\nThis removes the saved job definition. Existing run history is not deleted.",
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

    private async void OnFolderPairsGridMouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is DataGrid { SelectedItem: JobFolderPairRowViewModel })
            await OpenSelectedDefinitionEditorAsync();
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

        OpenDefinitionEditorWindow(vm, editor, "Add job", selectSavedDefinition: true);
    }

    private void OpenDefinitionEditorWindow(
        JobsListViewModel vm,
        ProfileEditorViewModel editor,
        string title,
        bool selectSavedDefinition = false)
    {
        var owner = Window.GetWindow(this);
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
            Content = new JobDefinitionEditorView { DataContext = editor }
        };
        window.Closed += async (_, _) =>
        {
            var savedName = selectSavedDefinition ? editor.ProfileName : null;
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

    private async void OnDetachRunDetailsClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not JobsListViewModel vm)
            return;

        JobDetailsViewModel? details;
        try
        {
            details = await vm.CreateDetachedDetailsAsync();
        }
        catch (Exception ex)
        {
            vm.ErrorMessage = ex.Message;
            return;
        }

        if (details is null)
            return;

        var owner = Window.GetWindow(this);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        var window = new Window
        {
            Title = BuildDetachedRunDetailsTitle(details),
            Owner = owner,
            FontSize = 14,
            Width = 1050,
            Height = 620,
            MinWidth = 760,
            MinHeight = 420,
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
            WindowStartupLocation = owner is null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner,
            Content = new RunDetailsView { DataContext = details }
        };

        timer.Tick += async (_, _) =>
        {
            if (!details.IsRunning)
                return;

            try { await details.RefreshAsync(); }
            catch
            {
                // Auto-refresh errors are surfaced inside the detached details view model.
            }
        };
        window.Closed += (_, _) => timer.Stop();
        window.Show();
        timer.Start();
    }

    private static string BuildDetachedRunDetailsTitle(JobDetailsViewModel details) =>
        string.IsNullOrWhiteSpace(details.DisplayNameText)
            ? "Run details"
            : $"Run details - {details.DisplayNameText}";

    private async void OnOpenWizardTasksClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not JobsListViewModel { WizardTasks: { } tasks })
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
            Title = "Wizard tasks",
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
        await RefreshJobsViewAsync();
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
            if (vm.Details is { } details && details.IsRunning)
                await details.RefreshAsync();
        }
        catch
        {
            // Auto-refresh errors are surfaced via vm.ErrorMessage / details.ErrorMessage.
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private void ApplySavedLayout()
    {
        if (_layoutApplied)
            return;

        var layout = UiLayoutStore.Shared.Load().Jobs;
        if (IsPositive(layout.JobsListWeight) && IsPositive(layout.DetailsWeight))
        {
            JobsListColumn.Width = new GridLength(layout.JobsListWeight!.Value, GridUnitType.Star);
            JobDetailsColumn.Width = new GridLength(layout.DetailsWeight!.Value, GridUnitType.Star);
        }

        _layoutApplied = true;
    }

    private void SaveLayout()
    {
        if (JobsListColumn.ActualWidth <= 0 ||
            JobDetailsColumn.ActualWidth <= 0)
        {
            return;
        }

        UiLayoutStore.Shared.Update(state =>
        {
            state.Jobs.JobsListWeight = JobsListColumn.ActualWidth;
            state.Jobs.DetailsWeight = JobDetailsColumn.ActualWidth;
        });
    }

    private static bool IsPositive(double? value) => value is > 0;
}
