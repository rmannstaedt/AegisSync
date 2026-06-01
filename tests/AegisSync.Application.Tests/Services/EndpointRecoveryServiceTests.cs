namespace AegisSync.Application.Tests;

// Phase 7: tests the endpoint-host startup recovery decision table from
// docs/AegisSync-ResumeRecoveryDesign.md §5. No time-based heuristics — every decision is
// driven by explicit durable state (folder placement, marker presence, payload presence,
// operation-registry activity).
public sealed class EndpointRecoveryServiceTests
{
    private const string JobsRoot = @"C:\Jobs";
    private const string DestRoot = @"C:\Dest";
    private const string StagingRoot = @"C:\.AegisSyncStaging\incoming";
    private static readonly DateTimeOffset Now = new(2026, 5, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Recover_EmptyFolders_NoAbandonments()
    {
        var (svc, _, abandoned, _, _, _) = Build();
        var report = await svc.RecoverAsync(JobsRoot);
        Assert.Empty(report.Items);
        Assert.Empty(abandoned.Written);
    }

    [Fact]
    public async Task Recover_WorkingMarker_WithPayload_AndNoLiveOperation_Abandoned()
    {
        var (svc, fs, abandoned, reader, _, _) = Build();
        var working = EndpointJobLayout.Working(JobsRoot);
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        fs.AddFile(stagedPath, new byte[] { 1, 2, 3 }, Now);

        var markerPath = Path.Combine(working, EndpointJobLayout.MarkerFileName("run-1", "act-0001"));
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        reader.Configure(markerPath, BuildMarker("run-1", "act-0001", stagedPath));

        var report = await svc.RecoverAsync(JobsRoot);

        var item = Assert.Single(report.Items);
        Assert.Equal(AbandonReason.EndpointRestartedWithClaimedMarker, item.Reason);

        // marker and payload moved to abandoned/.
        Assert.False(fs.HasFile(markerPath));
        Assert.False(fs.HasFile(stagedPath));
        Assert.True(fs.HasFile(Path.Combine(EndpointJobLayout.Abandoned(JobsRoot, "run-1", "act-0001"),
            "marker.ready.json")));
        Assert.True(fs.HasFile(Path.Combine(EndpointJobLayout.Abandoned(JobsRoot, "run-1", "act-0001"),
            "payload.aegissync-abandoned")));

        // abandoned.json written.
        var (record, abandonedPath) = Assert.Single(abandoned.Written);
        Assert.Equal(AbandonReason.EndpointRestartedWithClaimedMarker, record.Reason);
        Assert.Equal("run-1", record.RunId);
        Assert.Equal("act-0001", record.ActionId);
        Assert.EndsWith("abandoned.json", abandonedPath);
    }

    [Fact]
    public async Task Recover_WorkingMarker_WithoutPayload_Abandoned_MarkerReferencesMissingPayload()
    {
        var (svc, fs, abandoned, reader, _, _) = Build();
        var working = EndpointJobLayout.Working(JobsRoot);
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part"); // not on disk

        var markerPath = Path.Combine(working, EndpointJobLayout.MarkerFileName("run-1", "act-0001"));
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        reader.Configure(markerPath, BuildMarker("run-1", "act-0001", stagedPath));

        var report = await svc.RecoverAsync(JobsRoot);

        var item = Assert.Single(report.Items);
        Assert.Equal(AbandonReason.MarkerReferencesMissingPayload, item.Reason);
    }

    [Fact]
    public async Task Recover_WorkingMarker_FinalizedButResultMissing_RecreatesCompletedResult()
    {
        var (svc, fs, abandoned, reader, claimLog, resultWriter) = Build();
        var working = EndpointJobLayout.Working(JobsRoot);
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        var finalPath = Path.Combine(DestRoot, "payload");
        fs.AddFile(finalPath, new byte[] { 1, 2, 3 }, Now);

        var markerPath = Path.Combine(working, EndpointJobLayout.MarkerFileName("run-1", "act-0001"));
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        reader.Configure(markerPath, BuildMarker("run-1", "act-0001", stagedPath));

        var logPath = Path.Combine(working, EndpointJobLayout.ClaimEventLogFileName("run-1", "act-0001"));
        await claimLog.AppendAsync(logPath, new EndpointClaimEvent
        {
            RunId = "run-1",
            ActionId = "act-0001",
            Timestamp = Now,
            Kind = EndpointEventKind.Finalized,
            Message = "Finalized."
        });

        var report = await svc.RecoverAsync(JobsRoot);

        Assert.Empty(report.Items);
        Assert.Empty(abandoned.Written);
        Assert.False(fs.HasFile(markerPath));
        Assert.Single(resultWriter.Results);
        Assert.True(fs.HasFile(EndpointJobLayout.CompletedResultPath(JobsRoot, "run-1", "act-0001")));
    }

    [Fact]
    public async Task Recover_WorkingMarker_FinalizationStartedAndPayloadMoved_RecreatesCompletedResult()
    {
        var (svc, fs, abandoned, reader, claimLog, resultWriter) = Build();
        var working = EndpointJobLayout.Working(JobsRoot);
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        var finalPath = Path.Combine(DestRoot, "payload");
        fs.AddFile(finalPath, new byte[] { 1, 2, 3 }, Now);

        var markerPath = Path.Combine(working, EndpointJobLayout.MarkerFileName("run-1", "act-0001"));
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        reader.Configure(markerPath, BuildMarker("run-1", "act-0001", stagedPath));

        var logPath = Path.Combine(working, EndpointJobLayout.ClaimEventLogFileName("run-1", "act-0001"));
        await claimLog.AppendAsync(logPath, new EndpointClaimEvent
        {
            RunId = "run-1",
            ActionId = "act-0001",
            Timestamp = Now,
            Kind = EndpointEventKind.FinalizationStarted,
            Message = "Finalization started."
        });

        var report = await svc.RecoverAsync(JobsRoot);

        Assert.Empty(report.Items);
        Assert.Empty(abandoned.Written);
        Assert.False(fs.HasFile(markerPath));
        Assert.Single(resultWriter.Results);
        Assert.True(fs.HasFile(EndpointJobLayout.CompletedResultPath(JobsRoot, "run-1", "act-0001")));
    }

    [Fact]
    public async Task Recover_WorkingMarker_Unauthorized_WritesFailureAndLeavesPayload()
    {
        var (svc, fs, abandoned, reader, _, resultWriter) = Build(
            trustService: new RejectingTrustService("Ready marker is not signed."));
        var working = EndpointJobLayout.Working(JobsRoot);
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        fs.AddFile(stagedPath, new byte[] { 1, 2, 3 }, Now);

        var markerPath = Path.Combine(working, EndpointJobLayout.MarkerFileName("run-1", "act-0001"));
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        reader.Configure(markerPath, BuildMarker("run-1", "act-0001", stagedPath));

        var report = await svc.RecoverAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.Empty(report.Items);
        Assert.Empty(abandoned.Written);
        Assert.True(fs.HasFile(stagedPath));
        Assert.False(fs.HasFile(markerPath));
        Assert.True(fs.HasFile(Path.Combine(EndpointJobLayout.Failed(JobsRoot, "run-1", "act-0001"),
            "marker.rejected.json")));
        var (failure, failurePath) = Assert.Single(resultWriter.Failures);
        Assert.Equal("EndpointAuthorizationFailed", failure.FailureStage);
        Assert.EndsWith("failure.json", failurePath);
    }

    [Fact]
    public async Task Recover_WorkingMarker_FinalizedButDestinationOutsidePolicy_WritesFailureWithoutHashingDestination()
    {
        var hash = new FakeHashCalculator("abc");
        var (svc, fs, abandoned, reader, claimLog, resultWriter) = Build(hashCalculator: hash);
        var working = EndpointJobLayout.Working(JobsRoot);
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        var finalPath = Path.Combine(DestRoot, "payload");
        fs.AddFile(finalPath, new byte[] { 1, 2, 3 }, Now);

        var markerPath = Path.Combine(working, EndpointJobLayout.MarkerFileName("run-1", "act-0001"));
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        reader.Configure(markerPath, BuildMarker("run-1", "act-0001", stagedPath) with
        {
            FinalDestinationPath = finalPath
        });

        var logPath = Path.Combine(working, EndpointJobLayout.ClaimEventLogFileName("run-1", "act-0001"));
        await claimLog.AppendAsync(logPath, new EndpointClaimEvent
        {
            RunId = "run-1",
            ActionId = "act-0001",
            Timestamp = Now,
            Kind = EndpointEventKind.Finalized,
            Message = "Finalized."
        });

        var report = await svc.RecoverAsync(JobsRoot, new PathAllowlist([@"D:\Allowed"]));

        Assert.Empty(report.Items);
        Assert.Empty(abandoned.Written);
        Assert.Empty(resultWriter.Results);
        Assert.Empty(hash.RequestedPaths);
        var (failure, _) = Assert.Single(resultWriter.Failures);
        Assert.Equal("EndpointPolicyRejected", failure.FailureStage);
        Assert.Contains("restricted path policy", failure.Message);
    }

    [Fact]
    public async Task Recover_WorkingMarker_StagedPayloadOutsideExpectedRoot_WritesFailureAndLeavesPayload()
    {
        var (svc, fs, abandoned, reader, _, resultWriter) = Build();
        var working = EndpointJobLayout.Working(JobsRoot);
        var stagedPath = @"C:\Unexpected\run-1.act-0001.payload.aegissync-part";
        fs.AddFile(stagedPath, new byte[] { 1, 2, 3 }, Now);

        var markerPath = Path.Combine(working, EndpointJobLayout.MarkerFileName("run-1", "act-0001"));
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        reader.Configure(markerPath, BuildMarker("run-1", "act-0001", stagedPath));

        var report = await svc.RecoverAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.Empty(report.Items);
        Assert.Empty(abandoned.Written);
        Assert.True(fs.HasFile(stagedPath));
        var (failure, _) = Assert.Single(resultWriter.Failures);
        Assert.Equal("EndpointPolicyRejected", failure.FailureStage);
        Assert.Contains("outside expected staging root", failure.Message);
    }

    [Fact]
    public async Task Recover_LiveOperationOwnsMarker_LeftAlone()
    {
        var (svc, fs, abandoned, reader, _, _) = Build(out var registry);
        var working = EndpointJobLayout.Working(JobsRoot);
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        fs.AddFile(stagedPath, new byte[] { 1, 2, 3 }, Now);

        var markerPath = Path.Combine(working, EndpointJobLayout.MarkerFileName("run-1", "act-0001"));
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        reader.Configure(markerPath, BuildMarker("run-1", "act-0001", stagedPath));

        using var _ = registry.Register(new EndpointOperationInfo("run-1", "act-0001", markerPath, Now));

        var report = await svc.RecoverAsync(JobsRoot);

        Assert.Empty(report.Items);
        Assert.True(fs.HasFile(markerPath));
        Assert.True(fs.HasFile(stagedPath));
    }

    [Fact]
    public async Task Recover_MalformedMarker_Abandoned_MalformedMarker()
    {
        var (svc, fs, abandoned, reader, _, _) = Build();
        var working = EndpointJobLayout.Working(JobsRoot);
        var markerPath = Path.Combine(working, "run-1.act-bad.ready.json");
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        reader.ThrowFactory = _ => new InvalidDataException("boom");

        var report = await svc.RecoverAsync(JobsRoot);

        var item = Assert.Single(report.Items);
        Assert.Equal(AbandonReason.MalformedMarker, item.Reason);

        // Marker preserved as marker.malformed.json under abandoned/.
        Assert.True(fs.HasFile(Path.Combine(EndpointJobLayout.Abandoned(JobsRoot, "run-1", "act-bad"),
            "marker.malformed.json")));
    }

    [Fact]
    public async Task Recover_IncomingOrphanPart_Abandoned_PayloadWithoutReadyMarker()
    {
        var (svc, fs, abandoned, _, _, _) = Build();
        var incoming = EndpointJobLayout.Incoming(JobsRoot);
        fs.AddDirectory(incoming);
        var orphan = Path.Combine(incoming, "orphan.aegissync-part");
        fs.AddFile(orphan, new byte[] { 9, 9, 9 }, Now);

        var report = await svc.RecoverAsync(JobsRoot);

        var item = Assert.Single(report.Items);
        Assert.Equal(AbandonReason.PayloadWithoutReadyMarker, item.Reason);
        Assert.False(fs.HasFile(orphan));
    }

    [Fact]
    public async Task Recover_IncomingValidMarker_LeftAlone()
    {
        var (svc, fs, abandoned, reader, _, _) = Build();
        var incoming = EndpointJobLayout.Incoming(JobsRoot);
        fs.AddDirectory(incoming);
        var markerPath = Path.Combine(incoming, EndpointJobLayout.MarkerFileName("run-1", "act-0001"));
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        reader.Configure(markerPath, BuildMarker("run-1", "act-0001",
            Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part")));

        var report = await svc.RecoverAsync(JobsRoot);

        Assert.Empty(report.Items);
        Assert.True(fs.HasFile(markerPath));
    }

    [Fact]
    public async Task Recover_IncomingValidMarker_WithPayload_LeftQueued()
    {
        var (svc, fs, abandoned, reader, _, _) = Build();
        var incoming = EndpointJobLayout.Incoming(JobsRoot);
        fs.AddDirectory(incoming);
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        fs.AddFile(stagedPath, new byte[] { 1, 2, 3 }, Now);
        var markerPath = Path.Combine(incoming, EndpointJobLayout.MarkerFileName("run-1", "act-0001"));
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        reader.Configure(markerPath, BuildMarker("run-1", "act-0001", stagedPath));

        var report = await svc.RecoverAsync(JobsRoot);

        Assert.Empty(report.Items);
        Assert.Empty(abandoned.Written);
        Assert.True(fs.HasFile(markerPath));
        Assert.True(fs.HasFile(stagedPath));
    }

    [Fact]
    public async Task Recover_IncomingMarker_Unauthorized_WritesFailureAndDoesNotAbandonPayload()
    {
        var (svc, fs, abandoned, reader, _, resultWriter) = Build(
            trustService: new RejectingTrustService("Ready marker is not signed."));
        var incoming = EndpointJobLayout.Incoming(JobsRoot);
        fs.AddDirectory(incoming);
        var stagedPath = Path.Combine(incoming, "run-1.act-0001.payload.aegissync-part");
        fs.AddFile(stagedPath, new byte[] { 1, 2, 3 }, Now);
        var markerPath = Path.Combine(incoming, EndpointJobLayout.MarkerFileName("run-1", "act-0001"));
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        reader.Configure(markerPath, BuildMarker("run-1", "act-0001", stagedPath));

        var report = await svc.RecoverAsync(JobsRoot, new PathAllowlist([DestRoot]));

        Assert.Empty(report.Items);
        Assert.Empty(abandoned.Written);
        Assert.True(fs.HasFile(stagedPath));
        Assert.False(fs.HasFile(markerPath));
        var (failure, _) = Assert.Single(resultWriter.Failures);
        Assert.Equal("EndpointAuthorizationFailed", failure.FailureStage);
    }

    [Fact]
    public async Task Recover_IncomingMalformedMarker_Abandoned_MalformedMarker()
    {
        var (svc, fs, abandoned, reader, _, _) = Build();
        var incoming = EndpointJobLayout.Incoming(JobsRoot);
        fs.AddDirectory(incoming);
        var markerPath = Path.Combine(incoming, "run-1.act-bad.ready.json");
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        reader.ThrowFactory = _ => new InvalidDataException("boom");

        var report = await svc.RecoverAsync(JobsRoot);

        var item = Assert.Single(report.Items);
        Assert.Equal(AbandonReason.MalformedMarker, item.Reason);
        Assert.False(fs.HasFile(markerPath));
        Assert.True(fs.HasFile(Path.Combine(EndpointJobLayout.Abandoned(JobsRoot, "run-1", "act-bad"),
            "marker.malformed.json")));
    }

    [Fact]
    public async Task Recover_IsIdempotent_SecondPassMakesNoNewAbandonments()
    {
        var (svc, fs, abandoned, reader, _, _) = Build();
        var working = EndpointJobLayout.Working(JobsRoot);
        var stagedPath = Path.Combine(StagingRoot, "run-1.act-0001.payload.aegissync-part");
        fs.AddFile(stagedPath, new byte[] { 1 }, Now);
        var markerPath = Path.Combine(working, EndpointJobLayout.MarkerFileName("run-1", "act-0001"));
        fs.AddFile(markerPath, ""u8.ToArray(), Now);
        reader.Configure(markerPath, BuildMarker("run-1", "act-0001", stagedPath));

        await svc.RecoverAsync(JobsRoot);
        var firstCount = abandoned.Written.Count;
        await svc.RecoverAsync(JobsRoot);

        Assert.Equal(firstCount, abandoned.Written.Count);
    }

    private static (EndpointRecoveryService Svc, FakeFileSystem Fs,
        FakeAbandonedRecordWriter Abandoned, FakeReadyMarkerReader Reader,
        FakeEndpointClaimEventLog ClaimLog, FakeEndpointResultWriter ResultWriter) Build(
            IReadyMarkerTrustService? trustService = null,
            IHashCalculator? hashCalculator = null)
        => Build(out _, trustService, hashCalculator);

    private static (EndpointRecoveryService Svc, FakeFileSystem Fs,
        FakeAbandonedRecordWriter Abandoned, FakeReadyMarkerReader Reader,
        FakeEndpointClaimEventLog ClaimLog, FakeEndpointResultWriter ResultWriter) Build(
            out InMemoryEndpointOperationRegistry registry,
            IReadyMarkerTrustService? trustService = null,
            IHashCalculator? hashCalculator = null)
    {
        var fs = new FakeFileSystem();
        var reader = new FakeReadyMarkerReader();
        var claimLog = new FakeEndpointClaimEventLog(fs);
        var resultWriter = new FakeEndpointResultWriter(fs);
        var hash = hashCalculator ?? new FakeHashCalculator("abc");
        var abandoned = new FakeAbandonedRecordWriter(fs);
        registry = new InMemoryEndpointOperationRegistry();
        var svc = new EndpointRecoveryService(
            fs, reader, claimLog, resultWriter, hash, abandoned, registry, new FakeClock(Now), trustService);
        return (svc, fs, abandoned, reader, claimLog, resultWriter);
    }

    private static ReadyMarker BuildMarker(string runId, string actionId, string stagedPath) => new()
    {
        RunId = runId,
        ActionId = actionId,
        Operation = ReadyMarkerOperation.CopyNew,
        RelativePath = RelativeFilePath.Parse(Path.GetFileName(stagedPath)),
        StagedPayloadPath = stagedPath,
        FinalDestinationPath = Path.Combine(DestRoot, "payload"),
        ExpectedSizeBytes = 3,
        ExpectedChecksum = "abc",
        FinalizationMode = FinalizationMode.CreateNew,
        WrittenAt = Now
    };

    private sealed class RejectingTrustService(string message) : IReadyMarkerTrustService
    {
        public bool RequiresAuthorization => true;
        public ReadyMarker Sign(ReadyMarker marker) => marker;
        public ReadyMarkerTrustValidation Validate(ReadyMarker marker) =>
            ReadyMarkerTrustValidation.Rejected(message);
    }
}
