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

    [Fact]
    public async Task FailedTaskError_IncludesTaskProgressAndExceptionDetails()
    {
        var reader = new ThrowingAfterEntryFileSystemReader();
        var store = new InMemoryWizardTaskStore();
        var service = CreateService(reader, store);

        var task = service.StartScan(new ScanRequestDto(@"C:\Data", Hash: false));

        await WaitUntilAsync(() => store.Read(task.TaskId)?.Status == "Failed");

        var stored = store.Read(task.TaskId);
        Assert.NotNull(stored);
        Assert.Equal("Failed", stored!.Status);
        Assert.Contains("Scan failed.", stored.ErrorMessage);
        Assert.Contains("Stage: Scanning...", stored.ErrorMessage);
        Assert.Contains("Current item: done.txt", stored.ErrorMessage);
        Assert.Contains("Progress: 1 file", stored.ErrorMessage);
        Assert.Contains("UnauthorizedAccessException", stored.ErrorMessage);
        Assert.Contains("Access to the path is denied.", stored.ErrorMessage);
    }

    [Fact]
    public async Task StartScan_CreatesRootScopedWizardTask()
    {
        var reader = new RecordingFileSystemReader();
        var store = new InMemoryWizardTaskStore();
        var service = CreateService(reader, store);

        var task = service.StartScan(new ScanRequestDto(@"C:\Data", Hash: false));

        await WaitUntilAsync(() => store.Read(task.TaskId)?.Status == "Succeeded");

        var stored = store.Read(task.TaskId);
        Assert.NotNull(stored);
        Assert.Equal("Scan", stored!.Kind);
        Assert.NotNull(stored.ScanResult);
        var root = Assert.Single(reader.Roots);
        Assert.Equal(@"C:\Data", root);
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

    private sealed class RecordingFileSystemReader : IFileSystemReader
    {
        public List<string> Roots { get; } = [];

        public async IAsyncEnumerable<FileSystemEntry> EnumerateAsync(
            string rootPath,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Roots.Add(rootPath);
            await Task.Yield();
            yield return new FileSystemEntry(
                RelativeFilePath.Parse("one.txt"),
                Path.Combine(rootPath, "one.txt"),
                10,
                DateTimeOffset.UtcNow);
        }
    }

    private sealed class ThrowingAfterEntryFileSystemReader : IFileSystemReader
    {
        public async IAsyncEnumerable<FileSystemEntry> EnumerateAsync(
            string rootPath,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new FileSystemEntry(
                RelativeFilePath.Parse("done.txt"),
                Path.Combine(rootPath, "done.txt"),
                10,
                DateTimeOffset.UtcNow);

            await Task.Yield();
            throw new UnauthorizedAccessException("Access to the path is denied.");
        }
    }

    private sealed class InMemoryWizardTaskStore : IWizardTaskStore
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, WizardTaskDto> _tasks = new(StringComparer.OrdinalIgnoreCase);

        public WizardTaskDto? Read(string taskId)
        {
            lock (_gate)
            {
                return _tasks.TryGetValue(taskId, out var task) ? task : null;
            }
        }

        public IReadOnlyList<WizardTaskDto> List()
        {
            lock (_gate)
            {
                return _tasks.Values.ToArray();
            }
        }

        public void Save(WizardTaskDto task)
        {
            lock (_gate)
            {
                _tasks[task.TaskId] = task;
            }
        }

        public bool Delete(string taskId)
        {
            lock (_gate)
            {
                return _tasks.Remove(taskId);
            }
        }

        public int DeleteAll()
        {
            lock (_gate)
            {
                var count = _tasks.Count;
                _tasks.Clear();
                return count;
            }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(2);
        while (!condition() && DateTimeOffset.UtcNow < deadline)
            await Task.Delay(10);

        Assert.True(condition());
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
