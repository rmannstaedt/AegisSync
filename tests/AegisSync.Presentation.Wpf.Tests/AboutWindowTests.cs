using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;

namespace AegisSync.Presentation.Wpf.Tests;

// Verifies about window behavior against its callers' expectations.
[Collection(UiTestCollection.Name)]
public sealed class AboutWindowTests
{
    [Fact]
    public async Task LicenseLink_RevealsTheSameTermsDeliveredWithTheBuild()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var window = new AboutWindow();
                var link = Assert.IsType<Hyperlink>(window.FindName("LicenseLink"));
                var text = Assert.IsType<TextBox>(window.FindName("LicenseText"));
                Assert.Equal(Visibility.Collapsed, text.Visibility);

                var peer = new HyperlinkAutomationPeer(link);
                Assert.IsAssignableFrom<IInvokeProvider>(peer.GetPattern(PatternInterface.Invoke)).Invoke();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

                Assert.Equal(Visibility.Visible, text.Visibility);
                Assert.True(text.IsReadOnly);
                Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "LICENSE")), text.Text);
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        await completion.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }
}
