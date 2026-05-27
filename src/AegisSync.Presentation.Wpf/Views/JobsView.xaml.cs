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
    private Window? _ownerWindow;

    public JobsView()
    {
        InitializeComponent();
        // Auto-refresh the named job list + selected run details while the view is loaded.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _timer.Tick += OnTimerTick;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplySavedLayout();
        AttachOwnerWindow();
        _timer.Start();
        if (DataContext is JobsListViewModel vm)
            await vm.RefreshAsync();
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

    private async void OnEditDefinitionClick(object sender, RoutedEventArgs e) =>
        await OpenSelectedDefinitionEditorAsync();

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

        var owner = Window.GetWindow(this);
        var window = new Window
        {
            Title = "Edit job definition",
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
            try { await vm.RefreshAsync(); }
            catch
            {
                // Refresh errors are surfaced through the view model on the next explicit refresh.
            }
        };

        window.Show();
    }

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
        if (DataContext is not JobsListViewModel vm) return;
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
