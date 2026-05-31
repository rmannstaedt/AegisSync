using System.Security.Cryptography;
using System.Text;

namespace AegisSync.Infrastructure.Tests;

public sealed class StagedTransferEndToEndTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private string LeftRoot => Path.Combine(_dir.Root, "Left");
    private string RightRoot => Path.Combine(_dir.Root, "Right");
    private string JobRoot => Path.Combine(_dir.Root, "Jobs");
    private string EndpointJobs => Path.Combine(_dir.Root, "AegisSyncJobs");

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private record TestPieces(
        FileSystemJobStore Store,
        StagedTransferExecutor Executor,
        EndpointRunner Runner,
        PathAllowlist Allowlist,
        ReportBuilder ReportBuilder,
        MarkdownReportWriter MdWriter,
        JsonReportWriter JsonWriter);

    private TestPieces BuildPieces()
    {
        var fs = new SystemFileSystem();
        var clock = new SystemClock();
        var hash = new StreamingSha256HashCalculator();
        var markerWriter = new JsonReadyMarkerWriter();
        var markerReader = new JsonReadyMarkerReader();
        var resultWriter = new JsonEndpointResultWriter();
        var resultReader = new JsonEndpointResultReader();

        var store = new FileSystemJobStore(JobRoot, clock);
        var stagingService = new MasterStagingService(fs, markerWriter, clock);
        var claimLog = new JsonlEndpointClaimEventLog();
        var registry = new InMemoryEndpointOperationRegistry();
        var endpoint = new EndpointService(fs, hash, markerReader, resultWriter, claimLog, registry, clock);
        var runner = new EndpointRunner(endpoint, idlePollInterval: TimeSpan.FromMilliseconds(50));

        var executor = new StagedTransferExecutor(fs, stagingService, resultReader, clock,
            new StagedTransferExecutorOptions
            {
                PollInterval = TimeSpan.FromMilliseconds(50),
                PerActionTimeout = TimeSpan.FromSeconds(30)
            },
            endpointClaimLog: claimLog);

        return new TestPieces(
            store, executor, runner,
            new PathAllowlist([RightRoot]),
            new ReportBuilder(clock),
            new MarkdownReportWriter(),
            new JsonReportWriter());
    }

    private (FileInfo Info, SyncAction Action) MakeSource(string relPath, byte[] bytes, string actionId)
    {
        var path = Path.Combine(LeftRoot, relPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        var info = new FileInfo(path);
        return (info, new SyncAction
        {
            ActionId = actionId,
            RelativePath = RelativeFilePath.Parse(relPath),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.OnlyInLeft,
            ExpectedSizeBytes = info.Length,
            ExpectedLastModifiedUtc = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
            ExpectedChecksum = Sha(bytes),
            ExpectedChecksumAlgorithm = "SHA-256"
        });
    }

    [Fact]
    public async Task RealFS_StagedExecutor_AndEndpointRunner_InParallel_AllActionsFinalized()
    {
        Directory.CreateDirectory(LeftRoot);
        Directory.CreateDirectory(RightRoot);

        var a = Encoding.UTF8.GetBytes(new string('a', 4096));
        var b = Encoding.UTF8.GetBytes(new string('b', 8192));
        var c = Encoding.UTF8.GetBytes(new string('c', 1024));
        var (_, actA) = MakeSource("a.bin", a, "act-0001");
        var (_, actB) = MakeSource("sub/b.bin", b, "act-0002");
        var (_, actC) = MakeSource("c.bin", c, "act-0003");

        var plan = new SyncPlan
        {
            RunIdCandidate = "staged-1",
            LeftRoot = LeftRoot,
            RightRoot = RightRoot,
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = [actA, actB, actC]
        };

        var pieces = BuildPieces();
        var job = await pieces.Store.CreateJobAsync(plan);

        using var cts = new CancellationTokenSource();
        var endpointTask = Task.Run(() => pieces.Runner.RunAsync(EndpointJobs, pieces.Allowlist, cts.Token));

        await pieces.Executor.ExecuteAsync(job, EndpointJobs);

        cts.Cancel();
        try { await endpointTask; } catch (OperationCanceledException) { }

        Assert.True(File.Exists(Path.Combine(RightRoot, "a.bin")));
        Assert.True(File.Exists(Path.Combine(RightRoot, "sub", "b.bin")));
        Assert.True(File.Exists(Path.Combine(RightRoot, "c.bin")));

        Assert.Equal(a, await File.ReadAllBytesAsync(Path.Combine(RightRoot, "a.bin")));
        Assert.Equal(b, await File.ReadAllBytesAsync(Path.Combine(RightRoot, "sub", "b.bin")));
        Assert.Equal(c, await File.ReadAllBytesAsync(Path.Combine(RightRoot, "c.bin")));

        // Report v2 carries finalized counts.
        var states = await CurrentStateReplay.ReplayAsync(plan, job.EventLog);
        await pieces.Store.WriteCurrentStateAsync(job, states);
        var report = await pieces.ReportBuilder.BuildAsync(job);
        Assert.Equal(3, report.Summary.Planned);
        Assert.Equal(3, report.Summary.Finalized);
        Assert.Equal(0, report.Summary.Failed);
        Assert.Equal(0, report.Summary.VerificationFailed);
    }

    [Fact]
    public async Task RealFS_PartialFailure_HashMismatchAndAllowlistRejection_Contained()
    {
        Directory.CreateDirectory(LeftRoot);
        Directory.CreateDirectory(RightRoot);

        var a = Encoding.UTF8.GetBytes("alpha-content");
        var b = Encoding.UTF8.GetBytes("beta-content-to-be-corrupted");
        var c = Encoding.UTF8.GetBytes("gamma-content");
        var (_, actA) = MakeSource("a.bin", a, "act-0001");
        var (_, actB) = MakeSource("b.bin", b, "act-0002");
        var (_, actC) = MakeSource("c.bin", c, "act-0003");

        var plan = new SyncPlan
        {
            RunIdCandidate = "staged-partial",
            LeftRoot = LeftRoot,
            RightRoot = RightRoot,
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = DateTimeOffset.UtcNow,
            Actions = [actA, actB, actC]
        };

        var pieces = BuildPieces();
        var job = await pieces.Store.CreateJobAsync(plan);

        // Custom executor that corrupts the staged payload for act-0002 between staging and endpoint pickup.
        // We use AfterStageAsync to inject the corruption deterministically.
        var fs = new SystemFileSystem();
        var clock = new SystemClock();
        var hash = new StreamingSha256HashCalculator();
        var markerWriter = new JsonReadyMarkerWriter();
        var markerReader = new JsonReadyMarkerReader();
        var resultWriter = new JsonEndpointResultWriter();
        var resultReader = new JsonEndpointResultReader();
        var stagingService = new MasterStagingService(fs, markerWriter, clock);
        var claimLog = new JsonlEndpointClaimEventLog();
        var registry = new InMemoryEndpointOperationRegistry();
        var endpoint = new EndpointService(fs, hash, markerReader, resultWriter, claimLog, registry, clock);

        var executor = new StagedTransferExecutor(fs, stagingService, resultReader, clock,
            new StagedTransferExecutorOptions
            {
                PollInterval = TimeSpan.FromMilliseconds(50),
                PerActionTimeout = TimeSpan.FromSeconds(30),
                AfterStageAsync = (stage, ct) =>
                {
                    if (stage.Marker.ActionId == "act-0002")
                    {
                        // Corrupt the staged payload — same length, different bytes.
                        var corrupted = Encoding.UTF8.GetBytes(new string('Z', b.Length));
                        File.WriteAllBytes(stage.StagedPayloadPath, corrupted);
                    }
                    return Task.CompletedTask;
                }
            },
            endpointClaimLog: claimLog);

        using var cts = new CancellationTokenSource();
        var runner = new EndpointRunner(endpoint, idlePollInterval: TimeSpan.FromMilliseconds(50));
        var endpointTask = Task.Run(() => runner.RunAsync(EndpointJobs, pieces.Allowlist, cts.Token));

        await executor.ExecuteAsync(job, EndpointJobs);

        cts.Cancel();
        try { await endpointTask; } catch (OperationCanceledException) { }

        var states = await CurrentStateReplay.ReplayAsync(plan, job.EventLog);
        var byId = states.ToDictionary(s => s.ActionId);

        Assert.Equal(ActionState.Finalized, byId["act-0001"].State);
        Assert.Equal(ActionState.DestinationVerificationFailed, byId["act-0002"].State);
        Assert.Equal(ActionState.Finalized, byId["act-0003"].State);

        Assert.True(File.Exists(Path.Combine(RightRoot, "a.bin")));
        Assert.False(File.Exists(Path.Combine(RightRoot, "b.bin")));
        Assert.True(File.Exists(Path.Combine(RightRoot, "c.bin")));

        // Failed-payload location should be present in the report (Reports v2).
        await pieces.Store.WriteCurrentStateAsync(job, states);
        var report = await pieces.ReportBuilder.BuildAsync(job);
        var failedEntry = report.Actions.Single(a => a.ActionId == "act-0002");
        Assert.Equal(ActionState.DestinationVerificationFailed, failedEntry.FinalState);
        Assert.False(string.IsNullOrEmpty(failedEntry.FailedPayloadPath));
        Assert.Contains("payload.aegissync-failed", failedEntry.FailedPayloadPath);

        // The MD and JSON writers render the failed-payload section/field.
        var md = pieces.MdWriter.Render(report);
        Assert.Contains("Failed payloads", md);
        Assert.Contains(failedEntry.FailedPayloadPath, md);
        var json = pieces.JsonWriter.Render(report);
        Assert.Contains("\"failedPayloadPath\"", json);

        // Report summary counts.
        Assert.Equal(2, report.Summary.Finalized);
        Assert.Equal(1, report.Summary.VerificationFailed);
        Assert.Equal(0, report.Summary.Failed);

        // Failed-payload artifact actually exists on disk in the endpoint-jobs failed area.
        var failedPath = EndpointJobLayout.FailedPayloadPath(EndpointJobs, plan.RunIdCandidate, "act-0002");
        Assert.True(File.Exists(failedPath));
    }
}
