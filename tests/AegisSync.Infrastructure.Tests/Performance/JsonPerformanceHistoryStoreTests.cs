using System.Text.Json;

namespace AegisSync.Infrastructure.Tests;

// Verifies JSON performance history store behavior against its callers' expectations.
public sealed class JsonPerformanceHistoryStoreTests : IDisposable
{
    private static readonly DateTimeOffset StartedAt = new(2026, 6, 14, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset CompletedAt = new(2026, 6, 14, 8, 5, 0, TimeSpan.Zero);

    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task TryLoadAsync_MissingPerJobSidecar_ReturnsNull()
    {
        var store = new JsonPerformanceHistoryStore(_dir.Root, new SystemClock());

        var record = await store.TryLoadAsync(Key(profileId: "job-a"), CancellationToken.None);

        Assert.Null(record);
    }

    [Fact]
    public async Task SaveObservationAsync_CreatesSidecarWithSchemaVersionAndOneRecord()
    {
        var store = new JsonPerformanceHistoryStore(_dir.Root, new SystemClock());

        await store.SaveObservationAsync(Observation(Key(profileId: "job-a")), CancellationToken.None);

        var path = SidecarPath("job-a");
        Assert.True(File.Exists(path));
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        Assert.Equal(PerformanceHistoryPolicy.SchemaVersion, document.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("job-a", document.RootElement.GetProperty("jobDefinitionName").GetString());
        Assert.Equal("job-a", document.RootElement.GetProperty("profileId").GetString());
        var records = document.RootElement.GetProperty("records");
        Assert.Equal(1, records.GetArrayLength());
        Assert.Equal("job-a", records[0].GetProperty("key").GetProperty("profileId").GetString());
    }

    [Fact]
    public async Task SaveObservationAsync_SecondSaveUpdatesOnlyMatchingKey()
    {
        var store = new JsonPerformanceHistoryStore(_dir.Root, new SystemClock());
        var firstKey = Key(profileId: "job-a", folderPairId: "pair-1");
        var secondKey = Key(profileId: "job-a", folderPairId: "pair-2");

        await store.SaveObservationAsync(Observation(firstKey, runId: "run-1"), CancellationToken.None);
        await store.SaveObservationAsync(Observation(secondKey, runId: "run-2"), CancellationToken.None);
        await store.SaveObservationAsync(Observation(firstKey, runId: "run-3", copyBytes: 2_000), CancellationToken.None);

        var first = await store.TryLoadAsync(firstKey, CancellationToken.None);
        var second = await store.TryLoadAsync(secondKey, CancellationToken.None);

        Assert.NotNull(first);
        Assert.Equal(2, first.SampleCount);
        Assert.Equal("run-3", first.LastRunId);
        Assert.NotNull(second);
        Assert.Equal(1, second.SampleCount);
        Assert.Equal("run-2", second.LastRunId);
    }

    [Fact]
    public async Task SaveObservationAsync_DifferentFolderPairsOrRootIdentitiesCreateSeparateRecords()
    {
        var store = new JsonPerformanceHistoryStore(_dir.Root, new SystemClock());
        var firstKey = Key(profileId: "job-a", folderPairId: "pair-1", sourceRootIdentity: "ssd-src");
        var secondKey = Key(profileId: "job-a", folderPairId: "pair-1", sourceRootIdentity: "nas-src");

        await store.SaveObservationAsync(Observation(firstKey, runId: "run-1"), CancellationToken.None);
        await store.SaveObservationAsync(Observation(secondKey, runId: "run-2"), CancellationToken.None);

        var first = await store.TryLoadAsync(firstKey, CancellationToken.None);
        var second = await store.TryLoadAsync(secondKey, CancellationToken.None);

        Assert.NotNull(first);
        Assert.Equal("run-1", first.LastRunId);
        Assert.NotNull(second);
        Assert.Equal("run-2", second.LastRunId);
    }

    [Fact]
    public async Task SaveObservationAsync_DifferentJobsWriteDifferentSidecars()
    {
        var store = new JsonPerformanceHistoryStore(_dir.Root, new SystemClock());

        await store.SaveObservationAsync(Observation(Key(profileId: "job-a")), CancellationToken.None);
        await store.SaveObservationAsync(Observation(Key(profileId: "job-b")), CancellationToken.None);

        Assert.True(File.Exists(SidecarPath("job-a")));
        Assert.True(File.Exists(SidecarPath("job-b")));
        Assert.DoesNotContain(
            "job-b",
            await File.ReadAllTextAsync(SidecarPath("job-a")),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveObservationAsync_ConcurrentSavesForSameJobPreserveUpdates()
    {
        var store = new JsonPerformanceHistoryStore(_dir.Root, new SystemClock());
        var key = Key(profileId: "job-a");

        await Task.WhenAll(Enumerable.Range(1, 10)
            .Select(i => store.SaveObservationAsync(
                Observation(key, runId: $"run-{i}", copyBytes: 1_000 + i),
                CancellationToken.None)));

        var record = await store.TryLoadAsync(key, CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal(10, record.SampleCount);
    }

    [Fact]
    public async Task TryLoadAsync_InvalidJsonReturnsNull()
    {
        Directory.CreateDirectory(Path.Combine(_dir.Root, "performance"));
        await File.WriteAllTextAsync(SidecarPath("job-a"), "{ not-json");
        var store = new JsonPerformanceHistoryStore(_dir.Root, new SystemClock());

        var record = await store.TryLoadAsync(Key(profileId: "job-a"), CancellationToken.None);

        Assert.Null(record);
    }

    [Fact]
    public async Task SaveObservationAsync_InvalidJsonDoesNotThrowAndReplacesDocument()
    {
        Directory.CreateDirectory(Path.Combine(_dir.Root, "performance"));
        await File.WriteAllTextAsync(SidecarPath("job-a"), "{ not-json");
        var store = new JsonPerformanceHistoryStore(_dir.Root, new SystemClock());

        await store.SaveObservationAsync(Observation(Key(profileId: "job-a")), CancellationToken.None);

        var record = await store.TryLoadAsync(Key(profileId: "job-a"), CancellationToken.None);
        Assert.NotNull(record);
        Assert.Equal(1, record.SampleCount);
    }

    [Fact]
    public async Task SaveObservationAsync_WhenPerformancePathIsBlocked_DoesNotCreatePartialMainDocument()
    {
        await File.WriteAllTextAsync(Path.Combine(_dir.Root, "performance"), "not a directory");
        var store = new JsonPerformanceHistoryStore(_dir.Root, new SystemClock());

        await Assert.ThrowsAsync<IOException>(() =>
            store.SaveObservationAsync(Observation(Key(profileId: "job-a")), CancellationToken.None));

        Assert.False(File.Exists(SidecarPath("job-a")));
    }

    private string SidecarPath(string profileId) =>
        Path.Combine(_dir.Root, "performance", profileId + ".performance.json");

    private static PerformanceHistoryKey Key(
        string profileId,
        string folderPairId = "pair-1",
        string sourceRootIdentity = "source-root-1",
        string destinationRootIdentity = "destination-root-1") =>
        new(
            ProfileId: profileId,
            FolderPairId: folderPairId,
            SyncDirection: "OneWayLeftToRight",
            SourceEndpointId: "firebird",
            DestinationEndpointId: "aegis",
            SourceRootIdentity: sourceRootIdentity,
            DestinationRootIdentity: destinationRootIdentity,
            HashAlgorithm: "SHA256",
            TransferMode: "EndpointStaged");

    private static PerformanceObservation Observation(
        PerformanceHistoryKey key,
        string runId = "run-1",
        long copyBytes = 1_000,
        long verifyBytes = 1_000) =>
        new(
            Key: key,
            RunId: runId,
            StartedAtUtc: StartedAt,
            CompletedAtUtc: CompletedAt,
            CompletedFileActions: 5,
            FailedFileActions: 0,
            WasCancelled: false,
            CopyBytes: copyBytes,
            CopySeconds: 10,
            VerifyBytes: verifyBytes,
            VerifySeconds: 20,
            ActionOverheadSeconds: 1,
            FinalizationOverheadSeconds: 2,
            Description: new PerformanceHistoryDescription(
                SourcePath: @"C:\Source",
                DestinationPath: @"D:\Destination"));
}
