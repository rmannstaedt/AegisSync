using AegisSync.Service.Roles;
using Microsoft.Extensions.Hosting;

namespace AegisSync.Service.Tests;

// Verifies orchestrator hosted service startup behavior against its callers' expectations.
public sealed class OrchestratorHostedServiceStartupTests
{
    [Fact]
    public async Task StartupRecovery_RecordsInterruptionForRunningJobsOnly()
    {
        using var tmp = new TempDirectory();
        var clock = new SystemClock();
        var submit = Path.Combine(tmp.Root, "submit");
        var jobs = Path.Combine(tmp.Root, "jobs");
        var store = new FileSystemJobStore(jobs, clock);
        var plan = new SyncPlan
        {
            RunIdCandidate = "queued-run",
            LeftRoot = Path.Combine(tmp.Root, "left"),
            RightRoot = Path.Combine(tmp.Root, "right"),
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = clock.UtcNow,
            Actions = []
        };
        var queued = await store.CreateJobAsync(plan);
        var running = await store.CreateJobAsync(plan with { RunIdCandidate = "running-run" });
        await store.UpdateStatusAsync(running, JobStatus.Running, CancellationToken.None);
        var startup = new OrchestratorStartupRecovery(new FileSubmitQueue(submit), store,
            new OrchestratorRecoveryStatus(), new FileSetupWorkGate(submit));

        var runIds = await startup.RunAsync(CancellationToken.None);

        Assert.Contains(queued.RunId, runIds);
        Assert.Contains(running.RunId, runIds);
        var reopened = new FileSystemJobStore(jobs, clock);
        Assert.False((await reopened.ReadMetadataAsync(queued.RunId, CancellationToken.None)).OrchestratorExecutionInterrupted);
        Assert.True((await reopened.ReadMetadataAsync(running.RunId, CancellationToken.None)).OrchestratorExecutionInterrupted);
    }

    [Fact]
    public async Task StartAsync_ReturnsBeforeApplicationStartedAndRecoveryWaitsForHostStartup()
    {
        using var tmp = new TempDirectory();
        var recovery = new BlockingStartupRecovery();
        var lifetime = new FakeHostApplicationLifetime();
        var service = new OrchestratorHostedService(
            new OrchestratorServiceOptions
            {
                SubmitFolder = Path.Combine(tmp.Root, "submit"),
                JobsRoot = Path.Combine(tmp.Root, "jobs"),
                EndpointJobRoots = EndpointJobRootMap.FromDictionary(
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["firebird"] = Path.Combine(tmp.Root, "firebird"),
                        ["aegis"] = Path.Combine(tmp.Root, "aegis")
                    })
            },
            new FileSubmitQueue(Path.Combine(tmp.Root, "submit")),
            submissionService: null!,
            startupRecovery: recovery,
            jobRecovery: null!,
            workGate: new FileSetupWorkGate(Path.Combine(tmp.Root, "submit")),
            applicationLifetime: lifetime);

        using var startCancellation = new CancellationTokenSource();
        var startTask = Task.Run(() => service.StartAsync(startCancellation.Token));

        try
        {
            Assert.True(
                await Task.WhenAny(startTask, Task.Delay(TimeSpan.FromMilliseconds(250))) == startTask,
                "Starting the orchestrator hosted service should not block on startup recovery.");
            Assert.False(recovery.Started.IsCompleted);

            lifetime.Start();

            Assert.True(
                await Task.WhenAny(recovery.Started, Task.Delay(TimeSpan.FromMilliseconds(250))) == recovery.Started,
                "Startup recovery should launch after the host reports ApplicationStarted.");
        }
        finally
        {
            await startCancellation.CancelAsync();
            recovery.Release();
            await service.StopAsync(CancellationToken.None);
        }
    }

    // Holds startup recovery work at a controlled boundary so the test can observe the in-flight state.
    private sealed class BlockingStartupRecovery : IOrchestratorStartupRecovery
    {
        private readonly ManualResetEventSlim _release = new();
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public Task<IReadOnlyList<string>> RunAsync(CancellationToken ct)
        {
            _started.TrySetResult();
            while (!_release.IsSet && !ct.IsCancellationRequested)
                Thread.Sleep(10);

            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        public void Release() => _release.Set();
    }

    // Provides a controllable host application lifetime so the test can exercise its caller in isolation.
    private sealed class FakeHostApplicationLifetime : IHostApplicationLifetime
    {
        private readonly CancellationTokenSource _started = new();
        private readonly CancellationTokenSource _stopping = new();
        private readonly CancellationTokenSource _stopped = new();

        public CancellationToken ApplicationStarted => _started.Token;
        public CancellationToken ApplicationStopping => _stopping.Token;
        public CancellationToken ApplicationStopped => _stopped.Token;

        public void Start() => _started.Cancel();
        public void StopApplication() => _stopping.Cancel();
    }
}
