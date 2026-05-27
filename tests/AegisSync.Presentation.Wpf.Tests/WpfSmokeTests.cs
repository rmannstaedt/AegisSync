using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using FlaUIApplication = FlaUI.Core.Application;

namespace AegisSync.Presentation.Wpf.Tests;

[Collection(UiTestCollection.Name)]
public sealed class WpfSmokeTests
{
    [UiFact]
    public async Task MainWindow_ConnectsToMasterService()
    {
        await using var harness = await AegisSyncProcessHarness.StartAsync();
        var app = LaunchWpf(harness);
        try
        {
            using var automation = new UIA3Automation();
            var window = GetMainWindow(app, automation);

            var state = WaitForElement(window, "ServiceStatus.State");
            WaitUntil(() => state.Name.Contains("Ok", StringComparison.OrdinalIgnoreCase),
                "master service status to become Ok");

            var message = WaitForElement(window, "ServiceStatus.Message");
            Assert.Contains("master", message.Name, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CloseWpf(app);
        }
    }

    [UiFact]
    public async Task NewJob_WizardBuildsPlanSubmitsJob_AndJobAppearsInUi()
    {
        await using var harness = await AegisSyncProcessHarness.StartAsync();
        Directory.CreateDirectory(harness.Left);
        Directory.CreateDirectory(harness.Right);
        await File.WriteAllTextAsync(Path.Combine(harness.Left, "hello.txt"), "hello from ui");

        var app = LaunchWpf(harness);
        try
        {
            using var automation = new UIA3Automation();
            var window = GetMainWindow(app, automation);
            WaitUntil(() => WaitForElement(window, "ServiceStatus.State").Name.Contains("Ok",
                    StringComparison.OrdinalIgnoreCase),
                "master service status to become Ok");

            Click(window, "Nav.NewJob");
            SetText(window, "NewJob.JobName", "Smoke test job");
            SetText(window, "NewJob.Pairs.LeftPath", harness.Left);
            SetText(window, "NewJob.Pairs.RightPath", harness.Right);

            Click(window, "NewJob.Next");
            WaitUntil(() => WaitForElement(window, "NewJob.Next").IsEnabled,
                "preflight to finish and Next to become enabled");
            Click(window, "NewJob.Next");
            WaitUntil(() => WaitForElement(window, "NewJob.Next").IsEnabled,
                "compare to finish and Next to become enabled");
            Click(window, "NewJob.Next");
            Click(window, "NewJob.Next");
            SetText(window, "NewJob.EndpointJobsFolder", harness.EndpointJobs);
            WaitUntil(() => WaitForElement(window, "NewJob.Submit").IsEnabled,
                "submit button to become enabled");

            Click(window, "NewJob.Submit");

            var submittedRunId = "";
            WaitUntil(() =>
                {
                    var text = WaitForElement(window, "NewJob.LastSubmittedRunId").Name;
                    const string prefix = "Last submitted: ";
                    if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
                    submittedRunId = text[prefix.Length..].Trim();
                    return submittedRunId.Length > 0;
                },
                "submitted run id to appear");
            await harness.WaitForJobAsync(submittedRunId, AegisSync.Domain.JobStatus.Completed);

            Click(window, "Nav.Jobs");
            WaitUntil(() => WindowContainsText(window, submittedRunId), "submitted job to appear in the jobs page");
        }
        finally
        {
            CloseWpf(app);
        }
    }

    private static FlaUIApplication LaunchWpf(AegisSyncProcessHarness harness)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = harness.WpfExePath,
            Arguments = $"--master-url \"{harness.MasterUrl}\"",
            UseShellExecute = false
        };

        return FlaUIApplication.Launch(startInfo);
    }

    private static void CloseWpf(FlaUIApplication app)
    {
        try
        {
            app.Close(false);
        }
        catch
        {
            try { app.Kill(); } catch { }
        }

        if (!app.HasExited)
        {
            try { app.Kill(); } catch { }
        }

        app.Dispose();
    }

    private static Window GetMainWindow(FlaUIApplication app, UIA3Automation automation)
    {
        var window = app.GetMainWindow(automation, TimeSpan.FromSeconds(10));
        Assert.NotNull(window);
        return window;
    }

    private static AutomationElement WaitForElement(Window window, string automationId)
    {
        AutomationElement? found = null;
        WaitUntil(() =>
        {
            found = window.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
            return found is not null;
        }, $"element '{automationId}' to appear");

        return found!;
    }

    private static void Click(Window window, string automationId)
    {
        var button = WaitForElement(window, automationId).AsButton();
        WaitUntil(() => button.IsEnabled, $"button '{automationId}' to become enabled");
        button.Invoke();
    }

    private static void SetText(Window window, string automationId, string value)
    {
        var textBox = WaitForElement(window, automationId).AsTextBox();
        textBox.Text = value;
    }

    private static bool WindowContainsText(Window window, string text) =>
        window.FindAllDescendants()
            .Any(e => (e.Name ?? string.Empty).Contains(text, StringComparison.OrdinalIgnoreCase));

    private static void WaitUntil(Func<bool> condition, string description)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(15);
        Exception? last = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                if (condition())
                    return;
            }
            catch (Exception ex)
            {
                last = ex;
            }

            Thread.Sleep(100);
        }

        throw new TimeoutException($"Timed out waiting for {description}.", last);
    }
}
