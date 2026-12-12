using System;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Threading;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf.Views;

// Connects WPF view lifetime to task-list loading and polling.
public partial class WizardTasksView : UserControl
{
    private readonly DispatcherTimer _timer;

    public WizardTasksView()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _timer.Tick += OnTimerTick;
        Loaded += OnLoaded;
        Unloaded += (_, _) => _timer.Stop();
    }

    private async void OnLoaded(object sender, System.Windows.RoutedEventArgs e)
    {
        _timer.Start();
        if (DataContext is not WizardTasksViewModel vm)
            return;

        try
        {
            await vm.RefreshAsync();
        }
        catch
        {
            // Refresh errors are exposed through the ViewModel.
        }
    }

    private async void OnTimerTick(object? sender, EventArgs e)
    {
        if (DataContext is not WizardTasksViewModel vm)
            return;

        try
        {
            if (vm.Tasks.Any(t => t.CanCancel))
                await vm.RefreshAsync();
        }
        catch
        {
            // Refresh errors are exposed through the ViewModel.
        }
    }
}
