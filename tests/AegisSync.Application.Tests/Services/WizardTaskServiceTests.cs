using System.Runtime.CompilerServices;

namespace AegisSync.Application.Tests;

public sealed class WizardTaskServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 26, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task StopAsync_CancelsAndDrainsRunningWizardTasks()
    {
        var reader = new BlockingFileSystemReader();
        var store = new InMemoryWizardTaskStore();
        var service = CreateService(reader, store);

        var task = service.StartScan(new ScanRequestDto(@"C:\Data", Hash: false));
        await reader.EnumerationStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await service.StopAsync(timeout.Token);

        var stored = store.Read(task.TaskId);
        Assert.NotNull(stored);
        Assert.Equal("Cancelled", stored!.Status);
        Assert.NotNull(stored.CompletedAt);
        Assert.True(reader.CancellationObserved.Task.IsCompleted);
    }

    private static WizardTaskService CreateService(
        IFileSystemReader reader,
        IWizardTaskStore store)
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(@"C:\Data");
        var clock = new FakeClock(Now);
        var manifestWriter = new FakeManifestWriter();
        var engine = new WizardEngineService(
            new ScanService(reader, new FakeHashCalculator(), manifestWriter, clock),
            new EmptyManifestReader(),
            manifestWriter,
            new NoOpPlanWriter(),
            new StubProfileRepository(),
            new StubPlanReader(),
            new PreflightService(fs),
            fs,
            clock);

        return new WizardTaskService(
            engine,
            store,
            new WizardWorkspaceOptions(@"C:\Jobs", @"C:\Scratch", @"C:\EndpointJobs"),
            fs,
            clock,
            new StubProfileRepository(),
            new DeepVerificationService(reader, new FakeHashCalculator(), clock),
            new StubDeepMarkdownReportWriter(),
            new StubDeepJsonReportWriter(),
            new StubDeepVerificationReportStore());
    }

    private sealed class BlockingFileSystemReader : IFileSystemReader
    {
        public TaskCompletionSource EnumerationStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CancellationObserved { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async IAsyncEnumerable<FileSystemEntry> EnumerateAsync(
            string rootPath,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            EnumerationStarted.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                CancellationObserved.TrySetResult();
                throw;
            }

            yield break;
        }
    }

    private sealed class InMemoryWizardTaskStore : IWizardTaskStore
    {
        private readonly Dictionary<string, WizardTaskDto> _tasks = new(StringComparer.OrdinalIgnoreCase);

        public WizardTaskDto? Read(string taskId) =>
            _tasks.TryGetValue(taskId, out var task) ? task : null;

        public IReadOnlyList<WizardTaskDto> List() => _tasks.Values.ToArray();

        public void Save(WizardTaskDto task) => _tasks[task.TaskId] = task;

        public bool Delete(string taskId) => _tasks.Remove(taskId);

        public int DeleteAll()
        {
            var count = _tasks.Count;
            _tasks.Clear();
            return count;
        }
    }

    private sealed class EmptyManifestReader : IManifestReader
    {
        public Task<ManifestDocument> ReadAsync(
            string sourcePath,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class NoOpPlanWriter : ISyncPlanWriter
    {
        public Task WriteAsync(
            SyncPlan plan,
            string outputPath,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class StubPlanReader : ISyncPlanReader
    {
        public Task<SyncPlan> ReadAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class StubProfileRepository : IProfileRepository
    {
        public Task<SyncProfile> ReadAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task WriteAsync(
            SyncProfile profile,
            string outputPath,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class StubDeepMarkdownReportWriter : IDeepVerificationMarkdownReportWriter
    {
        public string Render(DeepVerificationReport report) => "";
    }

    private sealed class StubDeepJsonReportWriter : IDeepVerificationJsonReportWriter
    {
        public string Render(DeepVerificationReport report) => "{}";
    }

    private sealed class StubDeepVerificationReportStore : IDeepVerificationReportStore
    {
        public Task<DeepVerificationReportArtifacts> WriteAsync(
            string outputFolder,
            string markdown,
            string json,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new DeepVerificationReportArtifacts(
                outputFolder,
                Path.Combine(outputFolder, "deep-verification.md"),
                Path.Combine(outputFolder, "deep-verification.json")));
    }
}
