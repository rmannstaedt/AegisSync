using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AegisSync.Presentation.Wpf.Behaviors;

namespace AegisSync.Presentation.Wpf.Tests;

// Verifies animated progress bar behavior against its callers' expectations.
public sealed class AnimatedProgressBarTests
{
    [Fact]
    public void TargetValue_WhenHiddenAndResetEnabled_KeepsProgressAtMinimum()
    {
        RunOnStaThread(() =>
        {
            var progressBar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = 0
            };
            AnimatedProgressBar.SetResetToMinimumWhenHidden(progressBar, true);

            var window = new Window
            {
                Content = progressBar,
                Width = 200,
                Height = 40,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None
            };

            try
            {
                window.Show();
                PumpDispatcher();

                progressBar.Visibility = Visibility.Collapsed;
                PumpDispatcher();

                AnimatedProgressBar.SetTargetValue(progressBar, 80);
                PumpDispatcher();

                Assert.Equal(progressBar.Minimum, progressBar.Value, precision: 3);
            }
            finally
            {
                window.Close();
            }
        });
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
