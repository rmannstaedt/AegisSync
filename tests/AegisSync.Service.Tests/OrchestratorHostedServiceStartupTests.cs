using AegisSync.Service.Roles;

namespace AegisSync.Service.Tests;

public sealed class OrchestratorHostedServiceStartupTests
{
    [Fact]
    public async Task StartAsync_ReturnsBeforeStartupRecoveryCompletes()
    {
        using var tmp = new TempDirectory();
        var recovery = new BlockingStartupRecovery();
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
            startupRecovery: recovery);

        using var startCancellation = new CancellationTokenSource();
        var startTask = Task.Run(() => service.StartAsync(startCancellation.Token));

        try
        {
            Assert.True(
                await Task.WhenAny(startTask, Task.Delay(TimeSpan.FromMilliseconds(250))) == startTask,
                "Starting the orchestrator hosted service should not block on startup recovery.");
            Assert.True(
                await Task.WhenAny(recovery.Started, Task.Delay(TimeSpan.FromMilliseconds(250))) == recovery.Started,
                "Startup recovery should still be launched by the hosted service.");
        }
        finally
        {
            await startCancellation.CancelAsync();
            recovery.Release();
            await service.StopAsync(CancellationToken.None);
        }
    }

    private sealed class BlockingStartupRecovery : IOrchestratorStartupRecovery
    {
        private readonly ManualResetEventSlim _release = new();
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public Task RunAsync(CancellationToken ct)
        {
            _started.TrySetResult();
            while (!_release.IsSet && !ct.IsCancellationRequested)
                Thread.Sleep(10);

            return Task.CompletedTask;
        }

        public void Release() => _release.Set();
    }
}
