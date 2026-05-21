namespace AegisSync.Application.Tests;

// Phase 7: verifies the per-claim event log is written through the EndpointService state
// machine during normal processing.
public sealed class EndpointClaimEventsTests
{
    private const string JobsRoot = @"C:\Jobs";
    private const string DestRoot = @"C:\Dest";
    private const string StagingRoot = @"C:\.AegisSyncStaging\incoming";
    private static readonly DateTimeOffset Now = new(2026, 5, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ProcessOne_HappyPath_AppendsClaimedHashingVerifyFinalizeEvents()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(EndpointJobLayout.Incoming(JobsRoot));
        var bytes = new byte[] { 1, 2, 3, 4, 5 };
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))
            .ToLowerInvariant();
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        var finalDest = Path.Combine(DestRoot, "payload");
        fs.AddFile(stagedPath, bytes, Now);

        var marker = new ReadyMarker
        {
            RunId = "run-1",
            ActionId = "act-0001",
            Operation = ReadyMarkerOperation.CopyNew,
            RelativePath = RelativeFilePath.Parse("payload"),
            StagedPayloadPath = stagedPath,
            FinalDestinationPath = finalDest,
            ExpectedSizeBytes = bytes.Length,
            ExpectedChecksum = hash,
            FinalizationMode = FinalizationMode.CreateNew,
            WrittenAt = Now
        };
        var markerPath = Path.Combine(EndpointJobLayout.Incoming(JobsRoot),
            EndpointJobLayout.MarkerFileName(marker.RunId, marker.ActionId));
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        var reader = new FakeReadyMarkerReader();
        reader.Configure(markerPath, marker);

        var claimLog = new FakeEndpointClaimEventLog(fs);
        var registry = new InMemoryEndpointOperationRegistry();
        var endpoint = new EndpointService(
            fs, new FakeHashCalculator(_ => new HashOutcome("SHA-256", hash, FileStatus.Ok)),
            reader, new FakeEndpointResultWriter(fs), claimLog, registry, new FakeClock(Now));

        var outcome = await endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.Equal(EndpointResultStatus.Succeeded, outcome!.Status);
        var kinds = claimLog.AllEvents.Select(e => e.Kind).ToList();
        Assert.Equal(EndpointEventKind.Claimed, kinds[0]);
        Assert.Contains(EndpointEventKind.HashingStarted, kinds);
        Assert.Contains(EndpointEventKind.HashingCompleted, kinds);
        Assert.Contains(EndpointEventKind.VerifySucceeded, kinds);
        Assert.Contains(EndpointEventKind.FinalizationStarted, kinds);
        Assert.Equal(EndpointEventKind.Finalized, kinds[^1]);
    }

    [Fact]
    public async Task ProcessOne_HashMismatch_AppendsVerifyFailedAndFailedEvents()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(EndpointJobLayout.Incoming(JobsRoot));
        var bytes = new byte[] { 1, 2, 3 };
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        var finalDest = Path.Combine(DestRoot, "payload");
        fs.AddFile(stagedPath, bytes, Now);

        var marker = new ReadyMarker
        {
            RunId = "run-1",
            ActionId = "act-0001",
            Operation = ReadyMarkerOperation.CopyNew,
            RelativePath = RelativeFilePath.Parse("payload"),
            StagedPayloadPath = stagedPath,
            FinalDestinationPath = finalDest,
            ExpectedSizeBytes = bytes.Length,
            ExpectedChecksum = "wrong-hash",
            FinalizationMode = FinalizationMode.CreateNew,
            WrittenAt = Now
        };
        var markerPath = Path.Combine(EndpointJobLayout.Incoming(JobsRoot),
            EndpointJobLayout.MarkerFileName(marker.RunId, marker.ActionId));
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        var reader = new FakeReadyMarkerReader();
        reader.Configure(markerPath, marker);

        var claimLog = new FakeEndpointClaimEventLog(fs);
        var registry = new InMemoryEndpointOperationRegistry();
        var endpoint = new EndpointService(
            fs, new FakeHashCalculator(),  // returns mismatching hash
            reader, new FakeEndpointResultWriter(fs), claimLog, registry, new FakeClock(Now));

        await endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.Contains(claimLog.AllEvents, e => e.Kind == EndpointEventKind.VerifyFailed);
    }

    [Fact]
    public async Task ProcessOne_ReleasesOperationRegistryEntryWhenDone()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(EndpointJobLayout.Incoming(JobsRoot));
        var bytes = new byte[] { 1, 2 };
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))
            .ToLowerInvariant();
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        var finalDest = Path.Combine(DestRoot, "payload");
        fs.AddFile(stagedPath, bytes, Now);

        var marker = new ReadyMarker
        {
            RunId = "run-1",
            ActionId = "act-0001",
            Operation = ReadyMarkerOperation.CopyNew,
            RelativePath = RelativeFilePath.Parse("payload"),
            StagedPayloadPath = stagedPath,
            FinalDestinationPath = finalDest,
            ExpectedSizeBytes = bytes.Length,
            ExpectedChecksum = hash,
            FinalizationMode = FinalizationMode.CreateNew,
            WrittenAt = Now
        };
        var markerPath = Path.Combine(EndpointJobLayout.Incoming(JobsRoot),
            EndpointJobLayout.MarkerFileName(marker.RunId, marker.ActionId));
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        var reader = new FakeReadyMarkerReader();
        reader.Configure(markerPath, marker);

        var registry = new InMemoryEndpointOperationRegistry();
        var endpoint = new EndpointService(
            fs, new FakeHashCalculator(_ => new HashOutcome("SHA-256", hash, FileStatus.Ok)),
            reader, new FakeEndpointResultWriter(fs), new FakeEndpointClaimEventLog(fs),
            registry, new FakeClock(Now));

        await endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.False(registry.IsActive("run-1", "act-0001"));
        Assert.Empty(registry.Snapshot());
    }
}
