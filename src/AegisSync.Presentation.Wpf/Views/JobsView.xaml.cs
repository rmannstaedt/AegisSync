using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf.Views;

public partial class JobsView : UserControl
{
    private readonly DispatcherTimer _timer;

    public JobsView()
    {
        InitializeComponent();
        // Phase 8.1: auto-refresh the Jobs page + Details pane every 1.5s while the view is
        // loaded. Cheap because the master HTTP endpoints are lightweight.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _timer.Tick += OnTimerTick;
        Loaded += (_, _) => _timer.Start();
        Unloaded += (_, _) => _timer.Stop();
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
}
