using System.Diagnostics;
using AegisSync.Domain;
using AegisSync.Infrastructure;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using FlaUIApplication = FlaUI.Core.Application;

namespace AegisSync.Presentation.Wpf.Tests;

[Collection(UiTestCollection.Name)]
public sealed class WpfSmokeTests
{
    [UiFact]
    public async Task MainWindow_ConnectsToOrchestratorService()
    {
        await using var harness = await AegisSyncProcessHarness.StartAsync();
        var app = LaunchWpf(harness);
        try
        {
            using var automation = new UIA3Automation();
            var window = GetMainWindow(app, automation);

            var state = WaitForElement(window, "ServiceStatus.State");
            WaitUntil(() => state.Name.Contains("Ok", StringComparison.OrdinalIgnoreCase),
                "orchestrator service status to become Ok");

            var message = WaitForElement(window, "ServiceStatus.Message");
            Assert.Contains("orchestrator", message.Name, StringComparison.OrdinalIgnoreCase);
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
        await SaveSmokeProfileAsync(harness);

        var app = LaunchWpf(harness);
        try
        {
            using var automation = new UIA3Automation();
            var window = GetMainWindow(app, automation);
            WaitUntil(() => WaitForElement(window, "ServiceStatus.State").Name.Contains("Ok",
                    StringComparison.OrdinalIgnoreCase),
                "orchestrator service status to become Ok");

            WaitUntil(() => WindowContainsText(window, "Smoke test job"), "smoke job to appear");
            Click(window, "Jobs.Run");
            WaitUntil(() => WaitForElement(window, "NewJob.Next").IsEnabled,
                "preparation to finish and review-plan button to enable");
            Click(window, "NewJob.Next");
            WaitUntil(() => WaitForElement(window, "NewJob.Run").IsEnabled,
                "plan review to enable Run");

            Click(window, "NewJob.Run");
            WaitUntil(() => WaitForElement(window, "NewJob.RunProgressStatus").Name.Contains("Status:",
                    StringComparison.OrdinalIgnoreCase),
                "live run progress view to appear");

            var submittedRunId = "";
            WaitUntil(() =>
                {
                    submittedRunId = FirstClaimedRunId(harness.OrchestratorJobs) ?? "";
                    return submittedRunId.Length > 0;
                },
                "orchestrator to claim submitted run");
            await harness.WaitForJobAsync(submittedRunId, AegisSync.Domain.JobStatus.Completed);

            WaitUntil(() => WindowContainsText(window, submittedRunId), "submitted run id to appear in the live run view");
            WaitUntil(() => WindowContainsText(window, "hello.txt"), "live file activity to be visible");
        }
        finally
        {
            CloseWpf(app);
        }
    }

    private static string? FirstClaimedRunId(string jobsRoot)
    {
        if (!Directory.Exists(jobsRoot))
            return null;

        return Directory.EnumerateDirectories(jobsRoot)
            .Where(path => File.Exists(Path.Combine(path, "job.json")))
            .OrderByDescending(Directory.GetCreationTimeUtc)
            .Select(Path.GetFileName)
            .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name) && !name.StartsWith("_", StringComparison.Ordinal));
    }

    private static async Task SaveSmokeProfileAsync(AegisSyncProcessHarness harness)
    {
        Directory.CreateDirectory(harness.Profiles);
        var profile = new SyncProfile
        {
            SchemaVersion = "1",
            Id = "smoke-test-job",
            Name = "Smoke test job",
            FolderPairs =
            [
                new FolderPair
                {
                    Id = "pair-1",
                    DisplayName = "Pair 1",
                    IsEnabled = true,
                    LeftPath = harness.Left,
                    RightPath = harness.Right,
                    SyncMode = SyncMode.OneWayLeftToRight,
                    CompareMode = CompareMode.Checksum,
                    VerificationMode = VerificationMode.ModifiedAndNewFilesOnly,
                    DeletePolicy = DeletePolicy.ReportOnly,
                    ConflictPolicy = ConflictPolicy.LeaveUnresolved
                }
            ],
            Endpoints = []
        };

        await new JsonProfileRepository().WriteAsync(
            profile,
            Path.Combine(harness.Profiles, "smoke-test-job.profile.json"));
    }

    private static FlaUIApplication LaunchWpf(AegisSyncProcessHarness harness)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = harness.WpfExePath,
            Arguments = $"--orchestrator-url \"{harness.OrchestratorUrl}\"",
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

    private static void Check(Window window, string automationId)
    {
        var checkBox = WaitForElement(window, automationId).AsCheckBox();
        if (checkBox.IsChecked != true)
            checkBox.Toggle();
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
