using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using AegisSync.Application;
using AegisSync.Domain;
using AegisSync.Presentation;
using AegisSync.Presentation.Wpf.Views;

namespace AegisSync.Presentation.Wpf.Tests;

// Verifies plan review state progress row behavior against its callers' expectations.
public sealed class PlanReviewStateProgressRowTests
{
    [Fact]
    public void PlanReviewRow_WithStateProgressBar_ExpandsOnlyWhileProgressIsVisible()
    {
        RunOnStaThread(() =>
        {
            const long gib = 1024L * 1024 * 1024;
            var started = DateTimeOffset.UtcNow;
            var action = new PlanActionReviewViewModel(new PlanActionDto(
                "act-0001",
                "large.bin",
                "CopyNew",
                "MissingRight",
                30 * gib));
            var rowViewModel = new FileSyncRowViewModel(action, useCompactPathRow: true);
            var view = new NewJobView();
            var rowStyle = (Style)view.FindResource("PlanReviewRowStyle");
            var grid = new DataGrid
            {
                AutoGenerateColumns = false,
                RowStyle = rowStyle,
                ItemsSource = new[] { rowViewModel }
            };
            grid.Columns.Add(new DataGridTextColumn
            {
                Binding = new Binding(nameof(SyncPlanRowViewModel.StateLabel))
            });
            var window = new Window
            {
                Content = grid,
                Width = 400,
                Height = 120,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None
            };

            try
            {
                window.Show();
                PumpDispatcher();
                grid.UpdateLayout();

                var row = GetGeneratedRow(grid, rowViewModel);
                Assert.Equal(28, row.Height);

                action.ApplyExecutionEvent(new ActionEventDto(
                    0,
                    "act-0001",
                    started,
                    ActionState.Approved,
                    ActionState.CopyingToStaging,
                    "copying",
                    "large.bin",
                    BytesProcessed: 0,
                    TotalBytes: 30 * gib));
                action.ApplyExecutionEvent(new ActionEventDto(
                    1,
                    "act-0001",
                    started.AddSeconds(1),
                    ActionState.CopyingToStaging,
                    ActionState.CopyingToStaging,
                    "copying",
                    "large.bin",
                    BytesProcessed: 1 * gib,
                    TotalBytes: 30 * gib));
                PumpDispatcher();
                grid.UpdateLayout();

                Assert.Equal(42, row.Height);

                action.ApplyExecutionEvent(new ActionEventDto(
                    2,
                    "act-0001",
                    started.AddSeconds(2),
                    ActionState.CopyingToStaging,
                    ActionState.Finalized,
                    "done",
                    "large.bin",
                    BytesProcessed: 30 * gib,
                    TotalBytes: 30 * gib));
                PumpDispatcher();
                grid.UpdateLayout();

                Assert.Equal(28, row.Height);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static DataGridRow GetGeneratedRow(DataGrid grid, object item)
    {
        var row = (DataGridRow?)grid.ItemContainerGenerator.ContainerFromItem(item);
        return row ?? throw new InvalidOperationException("The plan review row was not generated.");
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (exception is not null)
            throw exception;
    }

    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
