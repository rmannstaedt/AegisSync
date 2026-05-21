using System.Text;

namespace AegisSync.Service.Tests;

// Phase 7: real-disk integration test for the endpoint-host recovery flow.
// Crashes the endpoint mid-claim, restarts, and verifies the marker + payload move into
// abandoned/<runId>/<actionId>/ with the right reason and a real abandoned.json on disk.
public sealed class EndpointRecoveryIntegrationTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Recovery_OrphanedWorkingMarker_LandsInAbandonedWithMetadata()
    {
        var endpointJobs = Path.Combine(_dir.Root, "EndpointJobs");
        var stagingRoot = Path.Combine(_dir.Root, ".AegisSyncStaging", "incoming");
        Directory.CreateDirectory(EndpointJobLayout.Working(endpointJobs));
        Directory.CreateDirectory(stagingRoot);

        // Simulate a pre-crash state: a claimed marker plus its staged payload sitting in
        // working/, with no live operation registered (because the process just started).
        var stagedPayloadPath = Path.Combine(stagingRoot, "run-1.act-0001.payload.aegissync-part");
        await File.WriteAllBytesAsync(stagedPayloadPath, Encoding.UTF8.GetBytes("payload"));

        var clock = new SystemClock();
        var markerWriter = new JsonReadyMarkerWriter();
        var markerReader = new JsonReadyMarkerReader();
        var markerPath = await markerWriter.WriteAsync(new ReadyMarker
        {
            RunId = "run-1",
            ActionId = "act-0001",
            Operation = ReadyMarkerOperation.CopyNew,
            RelativePath = RelativeFilePath.Parse("payload"),
            StagedPayloadPath = stagedPayloadPath,
            FinalDestinationPath = Path.Combine(_dir.Root, "Dest", "payload"),
            ExpectedSizeBytes = "payload"u8.Length,
            ExpectedChecksum = "abc",
            FinalizationMode = FinalizationMode.CreateNew,
            WrittenAt = clock.UtcNow
        }, EndpointJobLayout.Working(endpointJobs));

        // Sanity: marker really lives in working/.
        Assert.True(File.Exists(markerPath));

        var fs = new SystemFileSystem();
        var hashCalculator = new StreamingSha256HashCalculator();
        var resultWriter = new JsonEndpointResultWriter();
        var claimLog = new JsonlEndpointClaimEventLog();
        var abandonedWriter = new JsonAbandonedRecordWriter();
        var registry = new InMemoryEndpointOperationRegistry();
        var recovery = new EndpointRecoveryService(
            fs, markerReader, claimLog, resultWriter, hashCalculator, abandonedWriter, registry, clock);

        var report = await recovery.RecoverAsync(endpointJobs);

        var item = Assert.Single(report.Items);
        Assert.Equal(AbandonReason.EndpointRestartedWithClaimedMarker, item.Reason);

        // Marker and payload moved into abandoned/.
        var abandonedDir = EndpointJobLayout.Abandoned(endpointJobs, "run-1", "act-0001");
        Assert.True(File.Exists(Path.Combine(abandonedDir, "marker.ready.json")));
        Assert.True(File.Exists(Path.Combine(abandonedDir, "payload.aegissync-abandoned")));
        Assert.True(File.Exists(Path.Combine(abandonedDir, "abandoned.json")));

        // Originals are gone.
        Assert.False(File.Exists(markerPath));
        Assert.False(File.Exists(stagedPayloadPath));

        // abandoned.json round-trips through the reader.
        var reread = await new JsonAbandonedRecordReader().TryReadAsync(
            Path.Combine(abandonedDir, "abandoned.json"));
        Assert.NotNull(reread);
        Assert.Equal("run-1", reread!.RunId);
        Assert.Equal("act-0001", reread.ActionId);
        Assert.Equal(AbandonReason.EndpointRestartedWithClaimedMarker, reread.Reason);
    }
}
