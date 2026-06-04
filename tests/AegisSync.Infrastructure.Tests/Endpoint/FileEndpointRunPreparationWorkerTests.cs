namespace AegisSync.Infrastructure.Tests;

public sealed class FileEndpointRunPreparationWorkerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 6, 4, 23, 0, 0, TimeSpan.Zero);
    private readonly TempDirectory _dir = new();
    private readonly JsonEndpointWorkArtifactStore _store = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task PrepareAsync_PublishesSignedPreparationWorkAndReadsEndpointResult()
    {
        var endpointRoot = Path.Combine(_dir.Root, "aegis-endpoint");
        var trust = new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret");
        var worker = BuildWorker(endpointRoot, trust);
        var observed = new TaskCompletionSource<EndpointWorkRequest>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var endpoint = Task.Run(async () =>
        {
            var requestPath = await WaitForIncomingRequestAsync(endpointRoot, "prep-run-aegis-right-0001");
            var request = await _store.ReadRequestAsync(requestPath);
            observed.SetResult(request);

            var manifestPath = EndpointJobLayout.CompletedEndpointWorkManifestPath(
                endpointRoot,
                request.OperationId.Value);
            Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
            await File.WriteAllTextAsync(manifestPath, "{}");
            await _store.WriteResultAsync(new EndpointWorkResult
            {
                OperationId = request.OperationId,
                EndpointId = request.EndpointId,
                Status = EndpointOperationStatus.Succeeded,
                CompletedAt = Now.AddSeconds(1),
                ManifestPath = manifestPath,
                FileCount = 1,
                ErrorCount = 0,
                TotalBytes = 12
            }, EndpointJobLayout.CompletedEndpointWorkResultPath(endpointRoot, request.OperationId.Value));
        });

        var result = await worker.PrepareAsync(Request());
        await endpoint;
        var request = await observed.Task;

        Assert.Equal(EndpointOperationStatus.Succeeded, result.Status);
        var manifest = Assert.Single(result.Manifests);
        Assert.Equal("pair-1", manifest.FolderPairId);
        Assert.Equal(1, manifest.FileCount);
        Assert.Equal(12, manifest.TotalBytes);
        Assert.True(trust.Validate(request).IsAuthorized);
        Assert.True(request.AllowMissingAsEmpty);
        Assert.Equal(EndpointOperationKind.EnumerateAndHash, request.OperationKind);
    }

    [Fact]
    public async Task PrepareAsync_ReturnsEndpointUnavailableWhenRequestIsNotPickedUp()
    {
        var endpointRoot = Path.Combine(_dir.Root, "aegis-endpoint");
        var worker = BuildWorker(
            endpointRoot,
            new HmacEndpointWorkTrustService("orchestrator", "aegis", "k1", "shared-secret"),
            pickupTimeout: TimeSpan.FromMilliseconds(20),
            pollInterval: TimeSpan.FromMilliseconds(5));

        var result = await worker.PrepareAsync(Request());

        Assert.Equal(EndpointOperationStatus.Failed, result.Status);
        Assert.Equal(EndpointFailureKind.EndpointUnavailable, result.Failure?.Kind);
        Assert.Empty(result.Manifests);
    }

    private FileEndpointRunPreparationWorker BuildWorker(
        string endpointRoot,
        IEndpointWorkTrustService trust,
        TimeSpan? pickupTimeout = null,
        TimeSpan? pollInterval = null) =>
        new(
            EndpointJobRootMap.FromDictionary(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["aegis"] = endpointRoot
            }),
            _store,
            trust,
            new FakeClock(Now),
            OrchestratorIdentity.Parse("orchestrator"),
            pickupTimeout,
            pollInterval);

    private static EndpointRunPreparationRequest Request() =>
        new(
            EndpointOperationId.Parse("prep-run-aegis-right"),
            EndpointIdentity.Parse("aegis"),
            EndpointSide.Right,
            [
                new EndpointPreparationRoot(
                    "pair-1",
                    @"H:\Right",
                    "ignored-by-file-worker.manifest.jsonl",
                    AllowMissingAsEmpty: true)
            ],
            Hash: true);

    private static async Task<string> WaitForIncomingRequestAsync(string endpointRoot, string operationId)
    {
        var path = Path.Combine(
            EndpointJobLayout.Incoming(endpointRoot),
            EndpointJobLayout.EndpointWorkRequestFileName(operationId));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!File.Exists(path))
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Task.Delay(10, timeout.Token);
        }

        return path;
    }

    private sealed class FakeClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }
}
