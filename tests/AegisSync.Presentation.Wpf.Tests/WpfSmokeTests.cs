using System.Diagnostics;
using AegisSync.Domain;
using AegisSync.Infrastructure;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using FlaUIApplication = FlaUI.Core.Application;

namespace AegisSync.Presentation.Wpf.Tests;

// Exercises local control connection and reviewed submission through the real desktop application.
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
            WaitUntil(() => WindowContainsText(window, "Preparation complete."),
                "preparation summary to appear in the merged review screen",
                () => BuildWpfDiagnosticSnapshot(app, window) +
                    Environment.NewLine +
                    harness.BuildDiagnosticSnapshot());
            WaitUntil(() => WaitForElement(window, "NewJob.Run").IsEnabled,
                "plan review to enable Run");

            Click(window, "NewJob.Run");

            var submittedRunId = "";
            WaitUntil(() =>
                {
                    submittedRunId = FirstClaimedRunId(harness.OrchestratorJobs) ?? "";
                    return submittedRunId.Length > 0;
                },
                "orchestrator to claim submitted run");
            WaitUntil(() => WindowContainsText(window, "Run started"), "run-started notification to appear in the retained review plan");
            await harness.WaitForJobAsync(submittedRunId, AegisSync.Domain.JobStatus.Completed);

            WaitUntil(() => WindowContainsText(window, "Done"), "retained review plan to show completed action state");
            WaitUntil(() => WindowContainsText(window, "hello.txt"), "retained review plan to keep the file action visible");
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
            UseShellExecute = false
        };
        foreach (var arg in BuildWpfArguments(harness.OrchestratorUrl))
            startInfo.ArgumentList.Add(arg);

        PropagateEnvironmentVariable(startInfo, "AEGISSYNC_WPF_CRASH_LOG");
        PropagateEnvironmentVariable(startInfo, "AEGISSYNC_RUN_UI_TESTS");

        var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Could not start WPF process: {harness.WpfExePath}");

        return FlaUIApplication.Attach(process);
    }

    private static IReadOnlyList<string> BuildWpfArguments(string orchestratorUrl)
    {
        var args = new List<string>
        {
            "--orchestrator-url",
            orchestratorUrl
        };

        return args;
    }

    private static void PropagateEnvironmentVariable(ProcessStartInfo startInfo, string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (!string.IsNullOrWhiteSpace(value))
        {
            startInfo.Environment[name] = value;
            startInfo.EnvironmentVariables[name] = value;
        }
    }

    private static void CloseWpf(FlaUIApplication app)
    {
        try
        {
            app.Close(false);
            if (!app.HasExited)
            {
                Thread.Sleep(250);
                app.Close(false);
            }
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

    private static string BuildWpfDiagnosticSnapshot(FlaUIApplication app, Window window)
    {
        var processId = TryGetWpfProcessId(app);
        var hasExited = TryGetWpfHasExited(app);
        var lines = new List<string>
        {
            $"WPF process id: {processId?.ToString() ?? "<unavailable>"}",
            $"WPF has exited: {hasExited?.ToString() ?? "<unavailable>"}"
        };
        try
        {
            if (processId is null)
                throw new InvalidOperationException("WPF process id unavailable.");

            using var process = Process.GetProcessById(processId.Value);
            lines.Add($"WPF responding: {process.Responding}");
            lines.Add($"WPF main window title: {process.MainWindowTitle}");
        }
        catch (Exception ex)
        {
            lines.Add("WPF process details unavailable: " + ex.Message);
        }

        if (hasExited == true)
            lines.Add($"WPF exit code: {TryGetWpfExitCode(app)?.ToString() ?? "<unavailable>"}");

        try
        {
            var visibleText = window.FindAllDescendants()
                .Select(e => e.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(40)
                .ToArray();
            lines.Add("Visible UI text:");
            lines.AddRange(visibleText.Select(text => "- " + text));
        }
        catch (Exception ex)
        {
            lines.Add("Visible UI text unavailable: " + ex.Message);
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static int? TryGetWpfProcessId(FlaUIApplication app)
    {
        try { return app.ProcessId; }
        catch { return null; }
    }

    private static bool? TryGetWpfHasExited(FlaUIApplication app)
    {
        try { return app.HasExited; }
        catch { return null; }
    }

    private static int? TryGetWpfExitCode(FlaUIApplication app)
    {
        try { return app.ExitCode; }
        catch { return null; }
    }

    private static void WaitUntil(
        Func<bool> condition,
        string description,
        Func<string>? diagnostics = null)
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

        var message = $"Timed out waiting for {description}.";
        if (diagnostics is not null)
        {
            try { message += Environment.NewLine + diagnostics(); }
            catch (Exception ex) { message += Environment.NewLine + "Diagnostics unavailable: " + ex.Message; }
        }

        throw new TimeoutException(message, last);
    }
}
