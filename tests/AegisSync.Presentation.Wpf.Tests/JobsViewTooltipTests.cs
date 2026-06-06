using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AegisSync.Presentation.Wpf.Views;

namespace AegisSync.Presentation.Wpf.Tests;

public sealed class JobsViewTooltipTests
{
    private const string RunToolTip =
        "Prepare a review plan for this job, then run the approved actions through the orchestrator. " +
        "No files are changed until the plan is approved.";

    private const string DeepVerifyToolTip =
        "Ask each endpoint to hash every readable file on its local side of each enabled folder pair, then compare the endpoint results. " +
        "Reports mismatches, left-only/right-only files, unstable files, and read/hash errors without copying, deleting, or modifying files.";

    [Fact]
    public void SelectedJobCommandButtons_DescribeTheirActions()
    {
        RunOnStaThread(() =>
        {
            var view = new JobsView();
            var window = new Window
            {
                Content = view,
                Width = 1200,
                Height = 800,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None
            };

            try
            {
                window.Show();
                PumpDispatcher();

                var runButton = FindButtonByAutomationId(view, "Jobs.Run");
                var deepVerifyButton = FindButtonByAutomationId(view, "Jobs.DeepVerify");

                Assert.Equal(RunToolTip, runButton.ToolTip);
                Assert.True(ToolTipService.GetShowOnDisabled(runButton));
                Assert.Equal(DeepVerifyToolTip, deepVerifyButton.ToolTip);
                Assert.True(ToolTipService.GetShowOnDisabled(deepVerifyButton));
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static Button FindButtonByAutomationId(DependencyObject root, string automationId)
    {
        var result = FindDescendant<Button>(
            root,
            button => AutomationProperties.GetAutomationId(button) == automationId);

        return result ?? throw new InvalidOperationException($"Button '{automationId}' was not found.");
    }

    private static T? FindDescendant<T>(DependencyObject parent, Func<T, bool> predicate)
        where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed && predicate(typed))
                return typed;

            var nested = FindDescendant(child, predicate);
            if (nested is not null)
                return nested;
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
