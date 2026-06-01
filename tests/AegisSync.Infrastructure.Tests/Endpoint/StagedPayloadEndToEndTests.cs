using System.Security.Cryptography;
using System.Text;

namespace AegisSync.Infrastructure.Tests;

public sealed class StagedPayloadEndToEndTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private string SourcePath => Path.Combine(_dir.Root, "source.bin");
    private string DestRoot => Path.Combine(_dir.Root, "Dest");
    private string EndpointJobs => Path.Combine(_dir.Root, "AegisSyncJobs");

    private static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private (MasterStagingService Master, EndpointService Endpoint) BuildPair()
    {
        var fs = new SystemFileSystem();
        var clock = new SystemClock();
        var hash = new StreamingSha256HashCalculator();
        var markerWriter = new JsonReadyMarkerWriter();
        var markerReader = new JsonReadyMarkerReader();
        var resultWriter = new JsonEndpointResultWriter();
        var claimLog = new JsonlEndpointClaimEventLog();
        var registry = new InMemoryEndpointOperationRegistry();
        return (
            new MasterStagingService(fs, markerWriter, clock),
            new EndpointService(fs, hash, markerReader, resultWriter, claimLog, registry, clock));
    }

    [Fact]
    public async Task EndToEnd_Success_DestinationMatchesSourceByteForByte()
    {
        var bytes = Encoding.UTF8.GetBytes(new string('x', 1024 * 50));
        await File.WriteAllBytesAsync(SourcePath, bytes);
        Directory.CreateDirectory(DestRoot);
        var destFile = Path.Combine(DestRoot, "out.bin");

        var (master, endpoint) = BuildPair();
        var stage = await master.StageFileAsync(SourcePath, destFile, EndpointJobs);

        Assert.True(File.Exists(stage.StagedPayloadPath), "Staged payload should exist.");
        Assert.True(File.Exists(stage.MarkerPath), "Marker should exist.");
        Assert.False(File.Exists(stage.MarkerPath + ".tmp"), "No leftover *.tmp marker.");
        Assert.EndsWith(".aegissync-part", stage.StagedPayloadPath);

        var outcome = await endpoint.ProcessOneAsync(EndpointJobs, new PathAllowlist([DestRoot]));
        Assert.NotNull(outcome);
        Assert.Equal(EndpointResultStatus.Succeeded, outcome!.Status);

        Assert.True(File.Exists(destFile), "Destination file should exist after finalization.");
        var dst = await File.ReadAllBytesAsync(destFile);
        Assert.Equal(bytes, dst);

        // Result artifact exists.
        var resultPath = EndpointJobLayout.CompletedResultPath(
            EndpointJobs, stage.Marker.RunId, stage.Marker.ActionId);
        Assert.True(File.Exists(resultPath));
    }

    [Fact]
    public async Task EndToEnd_MissingDestinationPath_CreatesAllParentDirectories()
    {
        var bytes = Encoding.UTF8.GetBytes("create the whole destination path");
        await File.WriteAllBytesAsync(SourcePath, bytes);
        var missingDestinationRoot = Path.Combine(_dir.Root, "MissingDestinationRoot");
        var destFile = Path.Combine(missingDestinationRoot, "partly", "deep", "out.bin");
        Assert.False(Directory.Exists(missingDestinationRoot));

        var (master, endpoint) = BuildPair();
        await master.StageFileAsync(
            SourcePath,
            destFile,
            EndpointJobs,
            relativePath: RelativeFilePath.Parse("partly/deep/out.bin"));

        var outcome = await endpoint.ProcessOneAsync(EndpointJobs, new PathAllowlist([missingDestinationRoot]));

        Assert.NotNull(outcome);
        Assert.Equal(EndpointResultStatus.Succeeded, outcome!.Status);
        Assert.True(Directory.Exists(missingDestinationRoot));
        Assert.True(Directory.Exists(Path.GetDirectoryName(destFile)!));
        Assert.True(File.Exists(destFile));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(destFile));
    }

    [Fact]
    public async Task EndToEnd_HashMismatch_LeavesNoFinalFileAndMovesPayloadToFailed()
    {
        var bytes = Encoding.UTF8.GetBytes("original content for hash test");
        await File.WriteAllBytesAsync(SourcePath, bytes);
        Directory.CreateDirectory(DestRoot);
        var destFile = Path.Combine(DestRoot, "out.bin");

        var (master, endpoint) = BuildPair();
        var stage = await master.StageFileAsync(SourcePath, destFile, EndpointJobs);

        // Corrupt the staged payload between master and endpoint.
        await File.WriteAllBytesAsync(stage.StagedPayloadPath,
            Encoding.UTF8.GetBytes(new string('z', bytes.Length)));

        var outcome = await endpoint.ProcessOneAsync(EndpointJobs, new PathAllowlist([DestRoot]));
        Assert.Equal(EndpointResultStatus.Failed, outcome!.Status);

        Assert.False(File.Exists(destFile), "Destination must not exist after hash mismatch.");
        var failedPayload = EndpointJobLayout.FailedPayloadPath(
            EndpointJobs, stage.Marker.RunId, stage.Marker.ActionId);
        Assert.True(File.Exists(failedPayload),
            "Corrupted staged payload should have been moved to failed area.");
        var failure = EndpointJobLayout.FailedFailurePath(
            EndpointJobs, stage.Marker.RunId, stage.Marker.ActionId);
        Assert.True(File.Exists(failure), "failure.json should exist.");
        var failureJson = await File.ReadAllTextAsync(failure);
        Assert.Contains("EndpointHashMismatch", failureJson);
    }

    [Fact]
    public async Task EndToEnd_RestrictedPathPolicyRejection_NoDestinationFile_NoStagingMoved()
    {
        var bytes = Encoding.UTF8.GetBytes("path-policy-test");
        await File.WriteAllBytesAsync(SourcePath, bytes);
        Directory.CreateDirectory(DestRoot);
        var destFile = Path.Combine(DestRoot, "out.bin");

        var (master, endpoint) = BuildPair();
        var stage = await master.StageFileAsync(SourcePath, destFile, EndpointJobs);

        // Provide restricted roots that do NOT include the destination root.
        var elsewhere = Path.Combine(_dir.Root, "Elsewhere");
        Directory.CreateDirectory(elsewhere);
        var outcome = await endpoint.ProcessOneAsync(EndpointJobs, new PathAllowlist([elsewhere]));

        Assert.Equal(EndpointResultStatus.Rejected, outcome!.Status);
        Assert.False(File.Exists(destFile));
        Assert.True(File.Exists(stage.StagedPayloadPath),
            "Staged payload should remain intact when destination is rejected.");
        var failure = EndpointJobLayout.FailedFailurePath(
            EndpointJobs, stage.Marker.RunId, stage.Marker.ActionId);
        Assert.True(File.Exists(failure));
        Assert.Contains("EndpointPolicyRejected", await File.ReadAllTextAsync(failure));
    }

    [Fact]
    public async Task EndToEnd_NoMarker_ProcessOneReturnsNull()
    {
        // SR-STAGE-004: payload without a marker is ignored.
        Directory.CreateDirectory(EndpointJobLayout.Incoming(EndpointJobs));
        var (_, endpoint) = BuildPair();
        var outcome = await endpoint.ProcessOneAsync(EndpointJobs, new PathAllowlist([DestRoot]));
        Assert.Null(outcome);
    }

    [Fact]
    public async Task EndpointClaimLog_ReadAll_AllowsConcurrentWriterAndIgnoresPartialTrailingLine()
    {
        var log = new JsonlEndpointClaimEventLog();
        var logPath = Path.Combine(_dir.Root, "claim-events.jsonl");

        await log.AppendAsync(logPath, new EndpointClaimEvent
        {
            RunId = "run-1",
            ActionId = "act-0001",
            Timestamp = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
            Kind = EndpointEventKind.Claimed,
            Message = "claimed"
        });

        await using var stream = new FileStream(
            logPath,
            FileMode.Append,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            useAsync: true);
        var partial = Encoding.UTF8.GetBytes("{\"runId\"");
        await stream.WriteAsync(partial);
        await stream.FlushAsync();

        var events = new List<EndpointClaimEvent>();
        await foreach (var ev in log.ReadAllAsync(logPath)) events.Add(ev);

        var single = Assert.Single(events);
        Assert.Equal("run-1", single.RunId);
        Assert.Equal(EndpointEventKind.Claimed, single.Kind);
    }
}
