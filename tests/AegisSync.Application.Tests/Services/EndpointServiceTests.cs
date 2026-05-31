namespace AegisSync.Application.Tests;

public class EndpointServiceTests
{
    private const string JobsRoot = @"C:\Jobs";
    private const string DestRoot = @"C:\Dest";
    private const string StagingRoot = @"C:\.AegisSyncStaging\incoming";
    private static readonly DateTimeOffset Now = new(2025, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static (EndpointService Endpoint, FakeFileSystem Fs, FakeReadyMarkerReader Reader,
        FakeEndpointResultWriter Writer, FakeHashCalculator Hasher) Build(
        Func<string, HashOutcome>? hashFactory = null,
        IReadyMarkerTrustService? trustService = null)
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(EndpointJobLayout.Incoming(JobsRoot));
        var reader = new FakeReadyMarkerReader();
        var writer = new FakeEndpointResultWriter();
        var hasher = hashFactory is null
            ? new FakeHashCalculator()
            : new FakeHashCalculator(hashFactory);
        var claimLog = new FakeEndpointClaimEventLog(fs);
        var registry = new InMemoryEndpointOperationRegistry();
        var endpoint = new EndpointService(fs, hasher, reader, writer, claimLog, registry, new FakeClock(Now), trustService);
        return (endpoint, fs, reader, writer, hasher);
    }

    private static Func<string, HashOutcome> HashFromContent(FakeFileSystem fs) =>
        path =>
        {
            if (fs.HasFile(path))
            {
                var hash = Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(fs.GetContent(path)))
                    .ToLowerInvariant();
                return new HashOutcome("SHA-256", hash, FileStatus.Ok);
            }
            return new HashOutcome("SHA-256", null, FileStatus.Error);
        };

    private static ReadyMarker MarkerFor(string actionId, string staged, string finalDest,
        string expectedHash, long expectedSize = 100,
        FinalizationMode mode = FinalizationMode.CreateNew) =>
        new()
        {
            RunId = "run-1",
            ActionId = actionId,
            Operation = mode == FinalizationMode.Overwrite
                ? ReadyMarkerOperation.CopyOverwrite : ReadyMarkerOperation.CopyNew,
            RelativePath = RelativeFilePath.Parse(Path.GetFileName(finalDest)),
            StagedPayloadPath = staged,
            FinalDestinationPath = finalDest,
            ExpectedSizeBytes = expectedSize,
            ExpectedChecksum = expectedHash,
            FinalizationMode = mode,
            WrittenAt = Now
        };

    private static void PlaceMarker(FakeFileSystem fs, FakeReadyMarkerReader reader, ReadyMarker m)
    {
        var path = Path.Combine(EndpointJobLayout.Incoming(JobsRoot),
            EndpointJobLayout.MarkerFileName(m.RunId, m.ActionId));
        fs.AddFile(path, ""u8.ToArray(), Now);
        reader.Configure(path, m);
    }

    [Fact]
    public async Task ProcessOne_NoIncomingDirectory_ReturnsNull()
    {
        var fs = new FakeFileSystem();
        var endpoint = new EndpointService(fs, new FakeHashCalculator(),
            new FakeReadyMarkerReader(), new FakeEndpointResultWriter(),
            new FakeEndpointClaimEventLog(fs), new InMemoryEndpointOperationRegistry(),
            new FakeClock(Now));

        var outcome = await endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot]));
        Assert.Null(outcome);
    }

    [Fact]
    public async Task ProcessOne_NoMarker_ReturnsNullEvenIfStagedPayloadPresent()
    {
        // SR-STAGE-004: staged payloads without a ready marker are ignored.
        var (endpoint, fs, _, _, _) = Build();
        fs.AddFile(Path.Combine(StagingRoot, "orphan.aegissync-part"), new byte[10], Now);

        var outcome = await endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot]));
        Assert.Null(outcome);
    }

    [Fact]
    public async Task ProcessOne_ValidMarker_HashMatches_FinalizesAndWritesCompletedResult()
    {
        // Need to compute the matching SHA over the staged bytes; build the fake to return
        // the real SHA of whatever lives at the hashed path.
        var fsTemp = new FakeFileSystem();
        var (endpoint, fs, reader, writer, _) = Build(HashFromContent(fsTemp));
        // Mirror writes into fsTemp so the hasher sees the same bytes the service sees.
        // Simpler: just compute the SHA up front and pre-stamp the fake to return it.
        var bytes = new byte[] { 1, 2, 3, 4, 5 };
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))
            .ToLowerInvariant();
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        var finalDest = Path.Combine(DestRoot, "payload");
        fs.AddFile(stagedPath, bytes, Now);
        fsTemp.AddFile(stagedPath, bytes, Now);

        var marker = MarkerFor("act-0001", stagedPath, finalDest, hash, expectedSize: bytes.Length);
        PlaceMarker(fs, reader, marker);

        var outcome = await endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.NotNull(outcome);
        Assert.Equal(EndpointResultStatus.Succeeded, outcome!.Status);
        Assert.True(fs.HasFile(finalDest));
        Assert.False(fs.HasFile(stagedPath));   // moved into place

        var (result, path) = Assert.Single(writer.Results);
        Assert.Equal(EndpointResultStatus.Succeeded, result.Status);
        Assert.Equal(hash, result.ActualChecksum);
        Assert.Equal(
            EndpointJobLayout.CompletedResultPath(JobsRoot, marker.RunId, marker.ActionId),
            path);
    }

    [Fact]
    public async Task ProcessOne_ValidMarker_RecordsHashProgressSamples()
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(EndpointJobLayout.Incoming(JobsRoot));
        var reader = new FakeReadyMarkerReader();
        var writer = new FakeEndpointResultWriter();
        var claimLog = new FakeEndpointClaimEventLog(fs);
        var registry = new InMemoryEndpointOperationRegistry();
        var bytes = new byte[] { 1, 2, 3, 4, 5 };
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))
            .ToLowerInvariant();
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        var finalDest = Path.Combine(DestRoot, "payload");
        fs.AddFile(stagedPath, bytes, Now);
        var hasher = new FakeHashCalculator(_ => new HashOutcome("SHA-256", hash, FileStatus.Ok))
        {
            OnCompute = (_, progress) => progress?.Report(new HashProgress(3, bytes.Length))
        };
        var endpoint = new EndpointService(
            fs,
            hasher,
            reader,
            writer,
            claimLog,
            registry,
            new FakeClock(Now));

        var marker = MarkerFor("act-0001", stagedPath, finalDest, hash, expectedSize: bytes.Length);
        PlaceMarker(fs, reader, marker);

        var outcome = await endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.Equal(EndpointResultStatus.Succeeded, outcome!.Status);
        var progress = Assert.Single(claimLog.AllEvents, e => e.Kind == EndpointEventKind.HashingProgress);
        Assert.Equal("3", progress.Details?["bytesHashed"]);
        Assert.Equal(bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
            progress.Details?["totalBytes"]);
    }

    [Fact]
    public async Task ProcessOne_HashMismatch_MovesPayloadToFailedAndWritesFailureJson()
    {
        var (endpoint, fs, reader, writer, hasher) = Build();

        var bytes = new byte[] { 1, 2, 3 };
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        var finalDest = Path.Combine(DestRoot, "payload");
        fs.AddFile(stagedPath, bytes, Now);

        // The marker claims a different hash than the FakeHashCalculator will return.
        var marker = MarkerFor("act-0001", stagedPath, finalDest,
            expectedHash: "deadbeef-not-matching",
            expectedSize: bytes.Length);
        PlaceMarker(fs, reader, marker);

        var outcome = await endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.NotNull(outcome);
        Assert.Equal(EndpointResultStatus.Failed, outcome!.Status);
        Assert.False(fs.HasFile(finalDest), "Destination must not exist after hash mismatch.");
        Assert.False(fs.HasFile(stagedPath), "Original staged payload must have been moved.");
        Assert.True(fs.HasFile(EndpointJobLayout.FailedPayloadPath(JobsRoot, "run-1", "act-0001")));

        var (failure, _) = Assert.Single(writer.Failures);
        Assert.Equal("EndpointHashMismatch", failure.FailureStage);
        Assert.Equal("deadbeef-not-matching", failure.ExpectedChecksum);
        Assert.NotNull(failure.ActualChecksum);
    }

    [Fact]
    public async Task ProcessOne_RestrictedPathPolicy_RejectedBeforeAnyDestinationIO()
    {
        // SR-ENDPOINT-002.
        var (endpoint, fs, reader, writer, _) = Build();
        var bytes = new byte[] { 1, 2, 3, 4, 5 };
        var stagedPath = @"D:\.AegisSyncStaging\incoming\run-1.act-0001.payload.aegissync-part";
        var finalDest = @"C:\Forbidden\payload";   // not under the restricted root
        fs.AddFile(stagedPath, bytes, Now);
        // Hash value is irrelevant — the path-policy check runs before hashing.
        var marker = MarkerFor("act-0001", stagedPath, finalDest, "irrelevant", expectedSize: bytes.Length);
        PlaceMarker(fs, reader, marker);

        var outcome = await endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.Equal(EndpointResultStatus.Rejected, outcome!.Status);
        Assert.False(fs.HasFile(finalDest), "Destination must never have been written.");
        // Staged payload is left intact (was not opened for write to dest).
        Assert.True(fs.HasFile(stagedPath));
        var (failure, _) = Assert.Single(writer.Failures);
        Assert.Equal("EndpointPolicyRejected", failure.FailureStage);
    }

    [Fact]
    public async Task ProcessOne_UnrestrictedPathPolicy_AllowsDestinationOutsideOldAllowlist()
    {
        var fsTemp = new FakeFileSystem();
        var (endpoint, fs, reader, _, _) = Build(HashFromContent(fsTemp));
        var bytes = new byte[] { 1, 2, 3, 4, 5 };
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        var stagedPath = @"D:\.AegisSyncStaging\incoming\run-1.act-0001.payload.aegissync-part";
        var finalDest = @"D:\AnotherDisk\payload";
        fs.AddFile(stagedPath, bytes, Now);
        fsTemp.AddFile(stagedPath, bytes, Now);
        var marker = MarkerFor("act-0001", stagedPath, finalDest, hash, expectedSize: bytes.Length);
        PlaceMarker(fs, reader, marker);

        var outcome = await endpoint.ProcessOneAsync(JobsRoot, UnrestrictedEndpointPathPolicy.Instance);

        Assert.Equal(EndpointResultStatus.Succeeded, outcome!.Status);
        Assert.True(fs.HasFile(finalDest));
    }

    [Fact]
    public async Task ProcessOne_TrustedEndpointRejectsUnsignedMarkerBeforeClaim()
    {
        var trust = new RejectingTrustService("Ready marker is not signed.");
        var (endpoint, fs, reader, writer, _) = Build(trustService: trust);
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        var finalDest = Path.Combine(DestRoot, "payload");
        fs.AddFile(stagedPath, "payload"u8.ToArray(), Now);
        var marker = MarkerFor("act-0001", stagedPath, finalDest, "irrelevant", expectedSize: 7);
        PlaceMarker(fs, reader, marker);

        var outcome = await endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.Equal(EndpointResultStatus.Rejected, outcome!.Status);
        Assert.False(fs.HasFile(Path.Combine(EndpointJobLayout.Working(JobsRoot),
            EndpointJobLayout.MarkerFileName("run-1", "act-0001"))));
        var (failure, _) = Assert.Single(writer.Failures);
        Assert.Equal("EndpointAuthorizationFailed", failure.FailureStage);
        Assert.True(fs.HasFile(Path.Combine(EndpointJobLayout.Failed(JobsRoot, "run-1", "act-0001"),
            "marker.rejected.json")));
    }

    [Fact]
    public async Task ProcessOne_StagedPathOutsideExpectedStagingRoot_RejectedBeforeHash()
    {
        var (endpoint, fs, reader, writer, hasher) = Build();
        var stagedPath = @"C:\Other\payload.aegissync-part";
        var finalDest = Path.Combine(DestRoot, "payload");
        fs.AddFile(stagedPath, "payload"u8.ToArray(), Now);
        var marker = MarkerFor("act-0001", stagedPath, finalDest, "irrelevant", expectedSize: 7);
        PlaceMarker(fs, reader, marker);

        var outcome = await endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.Equal(EndpointResultStatus.Rejected, outcome!.Status);
        Assert.Empty(hasher.RequestedPaths);
        Assert.True(fs.HasFile(stagedPath));
        var (failure, _) = Assert.Single(writer.Failures);
        Assert.Equal("EndpointPolicyRejected", failure.FailureStage);
        Assert.Contains("Staged payload", failure.Message);
    }

    [Fact]
    public async Task ProcessOne_DestinationExistsAndCreateNew_FailsWithPrecondition()
    {
        // SR-ENDPOINT-004.
        var (endpoint, fs, reader, writer, _) = Build();
        var bytes = new byte[] { 1, 2, 3 };
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        var finalDest = Path.Combine(DestRoot, "payload");
        fs.AddFile(stagedPath, bytes, Now);
        fs.AddFile(finalDest, "preexisting"u8.ToArray(), Now);  // dest already exists

        // Hash value is irrelevant — the precondition check runs before hashing.
        var marker = MarkerFor("act-0001", stagedPath, finalDest, "irrelevant",
            expectedSize: bytes.Length, mode: FinalizationMode.CreateNew);
        PlaceMarker(fs, reader, marker);

        var outcome = await endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.Equal(EndpointResultStatus.Failed, outcome!.Status);
        // Pre-existing destination is untouched.
        Assert.Equal("preexisting"u8.ToArray(), fs.GetContent(finalDest));
        var (failure, _) = Assert.Single(writer.Failures);
        Assert.Equal("DestinationPreconditionFailed", failure.FailureStage);
    }

    [Fact]
    public async Task ProcessOne_OverwriteMode_AllowsExistingDestination()
    {
        var fsTemp = new FakeFileSystem();
        var (endpoint, fs, reader, writer, _) = Build(HashFromContent(fsTemp));
        var bytes = new byte[] { 9, 9, 9 };
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        var finalDest = Path.Combine(DestRoot, "payload");
        fs.AddFile(stagedPath, bytes, Now);
        fsTemp.AddFile(stagedPath, bytes, Now);
        fs.AddFile(finalDest, "old"u8.ToArray(), Now);

        var marker = MarkerFor("act-0001", stagedPath, finalDest, hash,
            expectedSize: bytes.Length, mode: FinalizationMode.Overwrite);
        PlaceMarker(fs, reader, marker);

        var outcome = await endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.Equal(EndpointResultStatus.Succeeded, outcome!.Status);
        Assert.Equal(bytes, fs.GetContent(finalDest));
    }

    [Fact]
    public async Task ProcessOne_OverwriteMode_DestinationChangedFromPlan_FailsBeforeHash()
    {
        var (endpoint, fs, reader, writer, hasher) = Build();
        var bytes = new byte[] { 9, 9, 9 };
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        var finalDest = Path.Combine(DestRoot, "payload");
        fs.AddFile(stagedPath, bytes, Now);
        fs.AddFile(finalDest, "changed"u8.ToArray(), Now);

        var marker = MarkerFor("act-0001", stagedPath, finalDest, "irrelevant",
            expectedSize: bytes.Length, mode: FinalizationMode.Overwrite) with
        {
            ExpectedDestinationSizeBytes = "old"u8.ToArray().Length,
            ExpectedDestinationLastModifiedUtc = Now
        };
        PlaceMarker(fs, reader, marker);

        var outcome = await endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.Equal(EndpointResultStatus.Failed, outcome!.Status);
        Assert.Empty(hasher.RequestedPaths);
        Assert.Equal("changed"u8.ToArray(), fs.GetContent(finalDest));
        var (failure, _) = Assert.Single(writer.Failures);
        Assert.Equal("DestinationPreconditionFailed", failure.FailureStage);
    }

    [Fact]
    public async Task ProcessOne_UnsafeMarkerIds_PreservedAsMalformed()
    {
        var (endpoint, fs, reader, writer, _) = Build();
        var markerPath = Path.Combine(EndpointJobLayout.Incoming(JobsRoot), "run-1.act-0001.ready.json");
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        reader.Configure(markerPath, MarkerFor(@"..\evil", Path.Combine(StagingRoot, "payload.aegissync-part"),
            Path.Combine(DestRoot, "payload"), "abc"));

        var outcome = await endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.Equal(EndpointResultStatus.Failed, outcome!.Status);
        var (failure, path) = Assert.Single(writer.Failures);
        Assert.Equal("MalformedMarker", failure.FailureStage);
        Assert.Contains(Path.Combine(JobsRoot, "failed", "_malformed"), path);
    }

    [Fact]
    public async Task ProcessOne_StagedPayloadMissing_RecordsFailure()
    {
        var (endpoint, fs, reader, writer, _) = Build();
        var stagedPath = Path.Combine(StagingRoot, "missing.aegissync-part");
        var finalDest = Path.Combine(DestRoot, "payload");
        var marker = MarkerFor("act-0001", stagedPath, finalDest, "abc", expectedSize: 1);
        PlaceMarker(fs, reader, marker);

        var outcome = await endpoint.ProcessOneAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.Equal(EndpointResultStatus.Failed, outcome!.Status);
        var (failure, _) = Assert.Single(writer.Failures);
        Assert.Equal("StagedPayloadMissing", failure.FailureStage);
    }

    [Fact]
    public void ReadyMarkerOperation_IsClosedSet()
    {
        // SR-ENDPOINT-001 contract test: the endpoint accepts only the documented operation set.
        // The enum type itself enforces this — exotic operations cannot be expressed.
        var names = Enum.GetNames<ReadyMarkerOperation>();
        Assert.Equal(2, names.Length);
        Assert.Contains("CopyNew", names);
        Assert.Contains("CopyOverwrite", names);
        // No "Execute", "Delete", "RunScript" etc.
        Assert.DoesNotContain(names, n =>
            n.Contains("exec", StringComparison.OrdinalIgnoreCase) ||
            n.Contains("script", StringComparison.OrdinalIgnoreCase) ||
            n.Contains("delete", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class RejectingTrustService(string message) : IReadyMarkerTrustService
    {
        public bool RequiresAuthorization => true;
        public ReadyMarker Sign(ReadyMarker marker) => marker;
        public ReadyMarkerTrustValidation Validate(ReadyMarker marker) =>
            ReadyMarkerTrustValidation.Rejected(message);
    }
}
