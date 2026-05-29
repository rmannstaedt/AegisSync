using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Reflection;
using AegisSync.Domain;
using AegisSync.Infrastructure;

namespace AegisSync.Presentation.Wpf.Tests;

public sealed class AegisSyncProcessHarness : IAsyncDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly List<Process> _processes = [];

    private AegisSyncProcessHarness()
    {
        Left = _temp.PathFor("Left");
        Right = _temp.PathFor("Right");
        Submit = _temp.PathFor("Submit");
        EndpointJobs = _temp.PathFor("EndpointJobs");
        MasterJobs = _temp.PathFor("MasterJobs");
        Profiles = _temp.PathFor("Profiles");
        Port = GetFreeTcpPort();
        MasterUrl = $"http://127.0.0.1:{Port}";
    }

    public string Left { get; }
    public string Right { get; }
    public string Submit { get; }
    public string EndpointJobs { get; }
    public string MasterJobs { get; }
    public string Profiles { get; }
    public int Port { get; }
    public string MasterUrl { get; }

    public static async Task<AegisSyncProcessHarness> StartAsync(CancellationToken cancellationToken = default)
    {
        var harness = new AegisSyncProcessHarness();
        try
        {
            harness.StartEndpoint();
            harness.StartMaster();
            await harness.WaitForMasterAsync(cancellationToken);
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
        var jobJson = Path.Combine(MasterJobs, runId, "job.json");
        await WaitUntilAsync(async () =>
        {
            if (!File.Exists(jobJson))
                return false;

            try
            {
                var metadata = await File.ReadAllTextAsync(jobJson, cancellationToken);
                return metadata.Contains($"\"status\": \"{status}\"", StringComparison.OrdinalIgnoreCase);
            }
            catch (IOException)
            {
                return false;
            }
        }, TimeSpan.FromSeconds(15), cancellationToken);
    }

    public string WpfExePath => ProjectExePath("src", "AegisSync.Presentation.Wpf", "net10.0-windows",
        "AegisSync.Presentation.Wpf.exe");

    private void StartEndpoint()
    {
        var args = string.Join(' ',
        [
            "--role endpoint",
            "--console",
            "--jobs", Quote(EndpointJobs),
            "--pairing-key", "ui-test-pairing-key",
            "--master-id", "ui-test-master",
            "--endpoint-id", "ui-test-endpoint",
            "--key-id", "ui-test"
        ]);
        _processes.Add(StartProcess(ServiceExePath, args));
    }

    private void StartMaster()
    {
        var args = string.Join(' ',
        [
            "--role master",
            "--console",
            "--submit-folder", Quote(Submit),
            "--endpoint-jobs", Quote(EndpointJobs),
            "--jobs-root", Quote(MasterJobs),
            "--profiles-folder", Quote(Profiles),
            "--http-port", Port.ToString(),
            "--pairing-key", "ui-test-pairing-key",
            "--master-id", "ui-test-master",
            "--endpoint-id", "ui-test-endpoint",
            "--key-id", "ui-test"
        ]);
        _processes.Add(StartProcess(ServiceExePath, args));
    }

    private string ServiceExePath => ProjectExePath("src", "AegisSync.Service", "net10.0",
        "AegisSync.Service.exe");

    private static Process StartProcess(string exePath, string arguments)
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
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private async Task WaitForMasterAsync(CancellationToken cancellationToken)
    {
        using var http = new HttpClient { BaseAddress = new Uri(MasterUrl) };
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

    public async ValueTask DisposeAsync()
    {
        foreach (var process in _processes)
        {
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
        string exeName)
    {
        var root = RepositoryRoot();
        var configuration = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Debug";
        return Path.Combine(root, topFolder, projectName, "bin", configuration, targetFramework, exeName);
    }

    private static string RepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "AegisSync.slnx")))
                return current.FullName;
            current = current.Parent;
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

    private sealed record HealthDto(string Status, string Role, string Version);
}
