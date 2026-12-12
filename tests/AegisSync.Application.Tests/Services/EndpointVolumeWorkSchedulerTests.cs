namespace AegisSync.Application.Tests;

// Checks serialization within lanes, concurrency across lanes and cancellation cleanup.
public sealed class EndpointVolumeWorkSchedulerTests
{
    [Fact]
    public async Task RunAsync_SameLaneRunsSequentially()
    {
        var resolver = new StubVolumeIdentityResolver(("C:\\A\\one.bin", "volume-c"), ("C:\\B\\two.bin", "volume-c"));
        var scheduler = new EndpointVolumeWorkScheduler(resolver, maxConcurrentLanes: 4);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = scheduler.RunAsync(
            new EndpointVolumeWorkItem(
                EndpointOperationId.Parse("op-a"),
                EndpointOperationKind.EnumerateAndHash,
                "C:\\A\\one.bin"),
            async cancellationToken =>
            {
                firstStarted.SetResult();
                await releaseFirst.Task.WaitAsync(cancellationToken);
                return "first";
            });
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var second = scheduler.RunAsync(
            new EndpointVolumeWorkItem(
                EndpointOperationId.Parse("op-b"),
                EndpointOperationKind.EnumerateAndHash,
                "C:\\B\\two.bin"),
            _ =>
            {
                secondStarted.SetResult();
                return Task.FromResult("second");
            });

        await Task.Delay(100);
        Assert.False(secondStarted.Task.IsCompleted);

        releaseFirst.SetResult();

        Assert.Equal("first", await first.WaitAsync(TimeSpan.FromSeconds(5)));
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("second", await second.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task RunAsync_DifferentLanesRunConcurrently()
    {
        var resolver = new StubVolumeIdentityResolver(("C:\\A\\one.bin", "volume-c"), ("D:\\B\\two.bin", "volume-d"));
        var scheduler = new EndpointVolumeWorkScheduler(resolver, maxConcurrentLanes: 4);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = scheduler.RunAsync(
            new EndpointVolumeWorkItem(
                EndpointOperationId.Parse("op-a"),
                EndpointOperationKind.EnumerateAndHash,
                "C:\\A\\one.bin"),
            async cancellationToken =>
            {
                firstStarted.SetResult();
                await releaseFirst.Task.WaitAsync(cancellationToken);
                return "first";
            });
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var second = scheduler.RunAsync(
            new EndpointVolumeWorkItem(
                EndpointOperationId.Parse("op-b"),
                EndpointOperationKind.EnumerateAndHash,
                "D:\\B\\two.bin"),
            _ =>
            {
                secondStarted.SetResult();
                return Task.FromResult("second");
            });

        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        releaseFirst.SetResult();

        Assert.Equal("first", await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("second", await second.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task RunAsync_SameVolumeMetadataAndContentHashRunConcurrently()
    {
        var resolver = new StubVolumeIdentityResolver(("C:\\A\\large.bin", "volume-c"), ("C:\\B", "volume-c"));
        var scheduler = new EndpointVolumeWorkScheduler(resolver, maxConcurrentLanes: 1);
        var hashStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHash = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var metadataStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var hash = scheduler.RunAsync(
            new EndpointVolumeWorkItem(
                EndpointOperationId.Parse("op-hash"),
                EndpointOperationKind.EnumerateAndHash,
                "C:\\A\\large.bin",
                EndpointVolumeWorkLaneKind.ContentHash),
            async cancellationToken =>
            {
                hashStarted.SetResult();
                await releaseHash.Task.WaitAsync(cancellationToken);
                return "hash";
            });
        await hashStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var metadata = scheduler.RunAsync(
            new EndpointVolumeWorkItem(
                EndpointOperationId.Parse("op-metadata"),
                EndpointOperationKind.EnumerateAndHash,
                "C:\\B",
                EndpointVolumeWorkLaneKind.MetadataEnumeration),
            _ =>
            {
                metadataStarted.SetResult();
                return Task.FromResult("metadata");
            });

        await metadataStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        releaseHash.SetResult();

        Assert.Equal("hash", await hash.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("metadata", await metadata.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task RunAsync_CancellationReleasesLane()
    {
        var resolver = new StubVolumeIdentityResolver(("C:\\A\\one.bin", "volume-c"), ("C:\\B\\two.bin", "volume-c"));
        var scheduler = new EndpointVolumeWorkScheduler(resolver, maxConcurrentLanes: 4);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();

        var first = scheduler.RunAsync(
            new EndpointVolumeWorkItem(
                EndpointOperationId.Parse("op-a"),
                EndpointOperationKind.EnumerateAndHash,
                "C:\\A\\one.bin"),
            async cancellationToken =>
            {
                firstStarted.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return "first";
            },
            cts.Token);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = scheduler.RunAsync(
            new EndpointVolumeWorkItem(
                EndpointOperationId.Parse("op-b"),
                EndpointOperationKind.EnumerateAndHash,
                "C:\\B\\two.bin"),
            _ =>
            {
                secondStarted.SetResult();
                return Task.FromResult("second");
            });

        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("second", await second.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    // Provides a controllable volume identity resolver so the test can exercise its caller in isolation.
    private sealed class StubVolumeIdentityResolver(params (string Path, string LaneKey)[] lanes)
        : IEndpointVolumeIdentityResolver
    {
        private readonly Dictionary<string, string> _lanes = lanes.ToDictionary(
            lane => lane.Path,
            lane => lane.LaneKey,
            StringComparer.OrdinalIgnoreCase);

        public string ResolveLaneKey(string localPath) => _lanes[localPath];
    }
}
