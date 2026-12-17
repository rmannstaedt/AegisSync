using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using AegisSync.Application;
using AegisSync.Domain;
using AegisSync.Infrastructure;

namespace AegisSync.Presentation.Wpf.Tests;

// Owns the isolated aegis sync process resources for the scenario.
public sealed class AegisSyncProcessHarness : IAsyncDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly List<CapturedProcess> _processes = [];

    private AegisSyncProcessHarness()
    {
        Left = _temp.PathFor("Left");
        Right = _temp.PathFor("Right");
        Submit = _temp.PathFor("Submit");
        FirebirdEndpointJobs = _temp.PathFor("FirebirdEndpointJobs");
        AegisEndpointJobs = _temp.PathFor("AegisEndpointJobs");
        OrchestratorJobs = _temp.PathFor("OrchestratorJobs");
        DestinationStagingRoot = _temp.PathFor("DestinationStaging");
        Profiles = _temp.PathFor("Profiles");
        Port = GetFreeTcpPort();
        OrchestratorUrl = $"aegissync://localhost:{Port}";
    }

    public string Left { get; }
    public string Right { get; }
    public string Submit { get; }
    public string FirebirdEndpointJobs { get; }
    public string AegisEndpointJobs { get; }
    public string OrchestratorJobs { get; }
    public string DestinationStagingRoot { get; }
    public string Profiles { get; }
    public int Port { get; }
    public string OrchestratorUrl { get; }

    public static async Task<AegisSyncProcessHarness> StartAsync(CancellationToken cancellationToken = default)
    {
        var harness = new AegisSyncProcessHarness();
        try
        {
            harness.StartEndpoint("firebird", harness.FirebirdEndpointJobs);
            harness.StartEndpoint("aegis", harness.AegisEndpointJobs);
            harness.StartOrchestrator();
            await harness.WaitForOrchestratorAsync(cancellationToken);
            return harness;
        }
        catch
        {
            await harness.DisposeAsync();
            throw;
        }
    }

    public async Task<string> CreateEmptyPlanAsync(string runId, CancellationToken cancellationToken = default)
    {
        var planPath = Path.Combine(_temp.Root, $"{runId}.plan.json");
        await new JsonSyncPlanWriter().WriteAsync(new SyncPlan
        {
            RunIdCandidate = runId,
            LeftRoot = Left,
            RightRoot = Right,
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = []
        }, planPath, cancellationToken);

        return planPath;
    }

    public async Task WaitForJobAsync(string runId, JobStatus status, CancellationToken cancellationToken = default)
    {
        var jobJson = GroupedRunId.TryParse(runId, out var groupId, out var slot)
            ? Path.Combine(OrchestratorJobs, "_groups", groupId, slot, "job.json")
            : Path.Combine(OrchestratorJobs, runId, "job.json");
        try
        {
            await WaitUntilAsync(async () =>
            {
                if (!File.Exists(jobJson))
                    return false;

                try
                {
                    var json = await File.ReadAllTextAsync(jobJson, cancellationToken);
                    using var metadata = JsonDocument.Parse(json);
                    return string.Equals(metadata.RootElement.GetProperty("status").GetString(),
                        status.ToString(), StringComparison.OrdinalIgnoreCase);
                }
                catch (IOException)
                {
                    return false;
                }
            }, TimeSpan.FromSeconds(30), cancellationToken);
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException(
                $"Job '{runId}' did not reach status '{status}' within 30 seconds." +
                Environment.NewLine +
                BuildDiagnosticSnapshot(jobJson),
                ex);
        }
    }

    public string WpfExePath => ProjectExePath("src", "AegisSync.Presentation.Wpf", "net11.0-windows",
        "AegisSync.Presentation.Wpf.exe");

    private void StartEndpoint(string endpointId, string jobsRoot)
    {
        var args = string.Join(' ',
        [
            "--role endpoint",
            "--console",
            "--jobs", Quote(jobsRoot),
            "--pairing-key", "ui-test-pairing-key",
            "--orchestrator-id", "ui-test-orchestrator",
            "--endpoint-id", endpointId,
            "--key-id", "ui-test",
            "--destination-staging-root", Quote(DestinationStagingRoot)
        ]);
        _processes.Add(StartProcess(ServiceExePath, args, endpointId));
    }

    private void StartOrchestrator()
    {
        var args = string.Join(' ',
        [
            "--role orchestrator",
            "--console",
            "--submit-folder", Quote(Submit),
            "--endpoint-job-root", "firebird=" + Quote(FirebirdEndpointJobs),
            "--endpoint-job-root", "aegis=" + Quote(AegisEndpointJobs),
            "--jobs-root", Quote(OrchestratorJobs),
            "--profiles-folder", Quote(Profiles),
            "--http-port", Port.ToString(),
            "--pairing-key", "ui-test-pairing-key",
            "--orchestrator-id", "ui-test-orchestrator",
            "--endpoint-id", "aegis",
            "--key-id", "ui-test",
            "--destination-staging-root", Quote(DestinationStagingRoot)
        ]);
        _processes.Add(StartProcess(ServiceExePath, args, "orchestrator"));
    }

    private string ServiceExePath => ProjectExePath("src", "AegisSync.Service", "net11.0",
        "AegisSync.Service.exe");

    private static CapturedProcess StartProcess(string exePath, string arguments, string label)
    {
        var info = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        var process = Process.Start(info)
            ?? throw new InvalidOperationException($"Could not start process: {exePath}");
        var captured = new CapturedProcess(label, process);
        process.OutputDataReceived += (_, e) => captured.Append("out", e.Data);
        process.ErrorDataReceived += (_, e) => captured.Append("err", e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return captured;
    }

    private async Task WaitForOrchestratorAsync(CancellationToken cancellationToken)
    {
        using var http = WindowsLocalControlChannel.CreateClient(Port);
        try
        {
            await WaitUntilAsync(async () =>
            {
                try
                {
                    var response = await http.GetAsync("health", cancellationToken);
                    return response.StatusCode == HttpStatusCode.OK &&
                           (await response.Content.ReadFromJsonAsync<HealthDto>(cancellationToken: cancellationToken))
                           ?.Status == "ok";
                }
                catch
                {
                    return false;
                }
            }, TimeSpan.FromSeconds(15), cancellationToken);
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException(
                "Orchestrator service did not become healthy within 15 seconds." +
                Environment.NewLine +
                BuildDiagnosticSnapshot(),
                ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var captured in _processes)
        {
            var process = captured.Process;
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch { }

            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
            catch { }
            process.Dispose();
        }

        _temp.Dispose();
    }

    private static string ProjectExePath(
        string topFolder,
        string projectName,
        string targetFramework,
        string exeName,
        bool preferOutputDirectory = true)
    {
        var outputPath = Path.Combine(AppContext.BaseDirectory, exeName);
        if (preferOutputDirectory && IsRunnableAppHost(outputPath))
            return outputPath;

        var root = RepositoryRoot();
        var configuration = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Debug";
        return Path.Combine(root, topFolder, projectName, "bin", configuration, targetFramework, exeName);
    }

    private static bool IsRunnableAppHost(string exePath)
    {
        if (!File.Exists(exePath))
            return false;

        if (!string.Equals(Path.GetExtension(exePath), ".exe", StringComparison.OrdinalIgnoreCase))
            return true;

        var managedAssemblyPath = Path.ChangeExtension(exePath, ".dll");
        return File.Exists(managedAssemblyPath);
    }

    public string BuildDiagnosticSnapshot(string? jobJsonPath = null)
    {
        var builder = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(jobJsonPath))
        {
            AppendFileSnapshot(builder, "Job metadata", jobJsonPath);

            var jobFolder = Path.GetDirectoryName(jobJsonPath);
            if (!string.IsNullOrWhiteSpace(jobFolder))
            {
                AppendFileSnapshot(builder, "Current state", Path.Combine(jobFolder, "current-state.json"));
                AppendFileSnapshot(builder, "Action events", Path.Combine(jobFolder, "action-events.jsonl"));
            }
        }

        builder.AppendLine("Service output tail:");
        foreach (var captured in _processes)
        {
            builder.AppendLine(captured.FormatTail());
        }

        return builder.ToString();
    }

    private static void AppendFileSnapshot(StringBuilder builder, string title, string path)
    {
        builder.AppendLine($"{title}:");
        try
        {
            builder.AppendLine(File.Exists(path)
                ? File.ReadAllText(path)
                : $"Missing: {path}");
        }
        catch (Exception ex)
        {
            builder.AppendLine($"Could not read {path}: {ex.Message}");
        }
    }

    private static string RepositoryRoot([CallerFilePath] string callerFilePath = "")
    {
        var starts = new[]
        {
            Directory.GetCurrentDirectory(),
            AppContext.BaseDirectory,
            Path.GetDirectoryName(callerFilePath) ?? ""
        };
        foreach (var start in starts.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            for (var current = new DirectoryInfo(start);
                 current is not null;
                 current = current.Parent)
            {
                if (File.Exists(Path.Combine(current.FullName, "AegisSync.slnx")))
                    return current.FullName;
            }
        }

        throw new DirectoryNotFoundException("Could not locate AegisSync.slnx from test output path.");
    }

    private static int GetFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string Quote(string value) => $"\"{value}\"";

    private static async Task WaitUntilAsync(
        Func<Task<bool>> condition,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await condition())
                return;
            await Task.Delay(100, cancellationToken);
        }

        throw new TimeoutException($"Condition was not met within {timeout}.");
    }

    // Supplies health DTO state for aegis sync process harness.
    private sealed record HealthDto(string Status, string Role, string Version);

    // Supplies captured process state for aegis sync process harness.
    private sealed class CapturedProcess
    {
        private const int MaxLines = 200;
        private readonly object _gate = new();
        private readonly Queue<string> _lines = [];

        public CapturedProcess(string label, Process process)
        {
            Label = label;
            Process = process;
        }

        public string Label { get; }
        public Process Process { get; }

        public void Append(string streamName, string? line)
        {
            if (line is null)
                return;

            var entry = $"{DateTimeOffset.Now:HH:mm:ss.fff} [{Label}:{streamName}] {line}";
            lock (_gate)
            {
                while (_lines.Count >= MaxLines)
                    _lines.Dequeue();
                _lines.Enqueue(entry);
            }
        }

        public string FormatTail()
        {
            lock (_gate)
            {
                if (_lines.Count == 0)
                    return $"[{Label}] <no output captured>";

                return string.Join(Environment.NewLine, _lines);
            }
        }
    }
}
