namespace AegisSync.Application.Tests;

public class EndpointMalformedMarkerTests
{
    private const string JobsRoot = @"C:\Jobs";
    private const string DestRoot = @"C:\Dest";
    private static readonly DateTimeOffset Now = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ProcessOne_MalformedMarker_PreservesBytesAndWritesFailureJson()
    {
        var fs = new FakeFileSystem();
        var incoming = EndpointJobLayout.Incoming(JobsRoot);
        fs.AddDirectory(incoming);
        var markerPath = System.IO.Path.Combine(incoming, "run-abc.act-0001.ready.json");
        fs.AddFile(markerPath, "{ this is not valid json }"u8.ToArray(), Now);

        var reader = new FakeReadyMarkerReader { ThrowFactory = _ => new InvalidDataException("bogus") };
        var resultWriter = new FakeEndpointResultWriter(fs);
        var endpoint = new EndpointService(fs, new FakeHashCalculator(), reader, resultWriter,
            new FakeEndpointClaimEventLog(fs), new InMemoryEndpointOperationRegistry(),
            new FakeClock(Now));

        var outcome = await endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.Equal(EndpointResultStatus.Failed, outcome!.Status);

        // M3: original marker preserved at failed/_malformed/<actionId>/marker.malformed.json.
        var preservedPath = System.IO.Path.Combine(
            EndpointJobLayout.Failed(JobsRoot, "_malformed", "act-0001"),
            "marker.malformed.json");
        Assert.True(fs.HasFile(preservedPath),
            $"Original malformed marker should be preserved at {preservedPath}.");
        // Original location is gone.
        Assert.False(fs.HasFile(markerPath));

        // L7: actionId is the canonical "act-0001", not "run-abc.act-0001.ready".
        var (failure, failurePath) = Assert.Single(resultWriter.Failures);
        Assert.Equal("act-0001", failure.ActionId);
        Assert.Equal("run-abc", failure.RunId);
        Assert.Equal("MalformedMarker", failure.FailureStage);
        Assert.Contains("_malformed", failurePath);
    }

    [Fact]
    public async Task ProcessOne_CancellationDuringMarkerRead_Propagates()
    {
        // M1: a cancellation must NOT be misrecorded as a malformed marker.
        var fs = new FakeFileSystem();
        var incoming = EndpointJobLayout.Incoming(JobsRoot);
        fs.AddDirectory(incoming);
        var markerPath = System.IO.Path.Combine(incoming, "run-1.act-1.ready.json");
        fs.AddFile(markerPath, ""u8.ToArray(), Now);

        var reader = new FakeReadyMarkerReader
        {
            ThrowFactory = _ => new OperationCanceledException()
        };
        var resultWriter = new FakeEndpointResultWriter(fs);
        var endpoint = new EndpointService(fs, new FakeHashCalculator(), reader, resultWriter,
            new FakeEndpointClaimEventLog(fs), new InMemoryEndpointOperationRegistry(),
            new FakeClock(Now));

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot])));

        // Marker is still in incoming/ — no failure record was written.
        Assert.True(fs.HasFile(markerPath));
        Assert.Empty(resultWriter.Failures);
    }
}
