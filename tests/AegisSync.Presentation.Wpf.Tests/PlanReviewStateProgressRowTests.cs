using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AegisSync.Application;
using AegisSync.Domain;
using AegisSync.Infrastructure;
using AegisSync.Presentation;
using AegisSync.Presentation.Wpf.Views;

namespace AegisSync.Presentation.Wpf.Tests;

// Verifies how Review lays out file rows and overall progress as execution updates arrive.
[Collection(UiTestCollection.Name)]
public sealed class PlanReviewStateProgressRowTests
{
    [Fact]
    public void TwoWayRowActionMenuIsKeyboardTargetableAndOffersDirectionChoices()
    {
        RunOnStaThread(() =>
        {
            using var client = new HttpOrchestratorControlClient(new HttpClient());
            var wizard = new NewJobWizardViewModel(client) { CurrentStep = WizardStep.PlanReview };
            wizard.PlanReviewStep.Load(new PlanResultDto(@"C:\Jobs\plan.json", @"C:\Left", @"D:\Right",
                "TwoWay", "Checksum", 1, 0, 0, 0, 1, 0,
                [new("act", "file.txt", "Report", "SyncConflict", 10, NeedsResolution: true)]));
            wizard.PlanReviewStep.SelectedReviewRow = null;
            var view = new NewJobView { DataContext = wizard };
            var grid = Assert.IsType<DataGrid>(view.FindName("PlanReviewGrid"));
            var window = new Window { Content = view, Width = 1000, Height = 750, ShowInTaskbar = false };
            try
            {
                window.Show();
                PumpDispatcher();
                var source = PresentationSource.FromVisual(grid);
                Assert.NotNull(source);
                PlanReviewViewportContext.HandleReviewGridKeyDown(grid,
                    new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Home));
                var folder = Assert.IsType<FolderTreeHeaderRowViewModel>(wizard.PlanReviewStep.SelectedReviewRow);
                Assert.True(PlanReviewViewportContext.HandleReviewGridKeyDown(grid,
                    new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Down)));
                var row = Assert.IsType<FileSyncRowViewModel>(wizard.PlanReviewStep.SelectedReviewRow);
                Assert.Equal("file.txt", row.RelativePath);
                grid.SelectedItems.Add(folder);
                var button = FindActionMenuButton(GetGeneratedRow(grid, row));
                Assert.True(button.IsEnabled);
                Assert.True(button.Focusable);
                Assert.True(button.IsTabStop);
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var popup = Assert.IsType<ContextMenu>(button.ContextMenu);
                Assert.True(popup.IsOpen);
                var items = popup.Items.Cast<MenuItem>().ToArray();
                Assert.Equal(["Left to right", "Right to left", "Two-way sync"],
                    items.Select(item => Assert.IsType<string>(item.ToolTip)).ToArray());
                Assert.All(items, item =>
                {
                    Assert.IsType<System.Windows.Shapes.Path>(item.Header);
                    Assert.Equal(item.ToolTip, AutomationProperties.GetName(item));
                    Assert.True(item.IsEnabled);
                });
                popup.IsOpen = false;
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void PlanReviewGrid_KeepsItsPositionDuringProgressGaps()
    {
        RunOnStaThread(() =>
        {
            using var http = new HttpClient();
            using var client = new HttpOrchestratorControlClient(http);
            var wizard = new NewJobWizardViewModel(client) { CurrentStep = WizardStep.PlanReview };
            wizard.PlanReviewStep.Load(new PlanResultDto(
                PlanPath: @"C:\Jobs\example\plan.json",
                LeftRoot: @"C:\Left",
                RightRoot: @"C:\Right",
                SyncMode: "OneWayLeftToRight",
                CompareMode: "Checksum",
                TotalActions: 1,
                CopyNew: 1,
                CopyOverwrite: 0,
                Verify: 0,
                Report: 0,
                TotalCopyBytes: 200,
                Actions: [new PlanActionDto("act-0001", "example.bin", "CopyNew", "MissingRight", 200)]));
            var view = new NewJobView { DataContext = wizard };
            var grid = Assert.IsType<DataGrid>(view.FindName("PlanReviewGrid"));
            var topBeforeFirstSnapshot = ArrangeReviewAndReadGridTop(view, grid);
            var progress = new JobExecutionProgressDto(200, 100, 100, null, null, null, null,
                TotalVerifyBytes: 200, RemainingVerifyBytes: 200);

            wizard.PlanReviewStep.SetRunExecutionProgress(progress);
            var topWhileProgressIsVisible = ArrangeReviewAndReadGridTop(view, grid);
            Assert.True(topWhileProgressIsVisible > topBeforeFirstSnapshot);

            wizard.PlanReviewStep.SetRunExecutionProgress(null);
            Assert.Equal(topWhileProgressIsVisible, ArrangeReviewAndReadGridTop(view, grid), precision: 3);

            wizard.PlanReviewStep.SetRunExecutionProgress(progress with { CopiedBytes = 150, RemainingCopyBytes = 50 });
            Assert.Equal(topWhileProgressIsVisible, ArrangeReviewAndReadGridTop(view, grid), precision: 3);
        });
    }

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

    private static double ArrangeReviewAndReadGridTop(NewJobView view, DataGrid grid)
    {
        PumpDispatcher();
        var viewport = new Size(1440, 1000);
        view.Measure(viewport);
        view.Arrange(new Rect(viewport));
        view.UpdateLayout();
        Assert.True(grid.ActualHeight > 0);
        return grid.TranslatePoint(new Point(), view).Y;
    }

    private static DataGridRow GetGeneratedRow(DataGrid grid, object item)
    {
        var row = (DataGridRow?)grid.ItemContainerGenerator.ContainerFromItem(item);
        return row ?? throw new InvalidOperationException("The plan review row was not generated.");
    }

    private static Button FindActionMenuButton(DependencyObject root) =>
        Find(root) ?? throw new InvalidOperationException("The Review action menu button was not generated.");

    private static Button? Find(DependencyObject element)
    {
        if (element is Button { Name: "ReviewActionMenuButton" } button)
            return button;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
        {
            if (Find(VisualTreeHelper.GetChild(element, index)) is { } child)
                return child;
        }
        return null;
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
