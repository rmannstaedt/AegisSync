namespace AegisSync.Application.Tests;

public class StagedTransferExecutorTests
{
    private const string LeftRoot = @"C:\Left";
    private const string RightRoot = @"C:\Dest";
    private const string EndpointJobs = @"C:\Dest\AegisSyncJobs";
    private static readonly DateTimeOffset Now = new(2025, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private sealed class TestHarness
    {
        public required FakeFileSystem Fs { get; init; }
        public required EndpointService Endpoint { get; init; }
        public required StagedTransferExecutor Executor { get; init; }
        public required FakeActionEventLog EventLog { get; init; }
        public required JobHandle Job { get; init; }
        public required FakeEndpointClaimEventLog ClaimLog { get; init; }
        public required FakeHashCalculator Hasher { get; init; }
    }

    // Builds a harness whose AfterStageAsync hook synchronously pumps the endpoint after each
    // marker is published. The optional onBeforeEndpointPump callback runs first so a test can
    // simulate corruption between staging and endpoint processing.
    private static TestHarness Build(
        SyncPlan plan,
        IPathAllowlist allowlist,
        Action<FakeFileSystem>? seed = null,
        Func<StageOutcome, FakeFileSystem, Task>? onBeforeEndpointPump = null,
        IJobPauseController? pauseController = null)
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(LeftRoot);
        fs.AddDirectory(RightRoot);
        fs.AddDirectory(EndpointJobLayout.Incoming(EndpointJobs));
        seed?.Invoke(fs);

        var markerReader = new FakeReadyMarkerReader();
        var markerWriter = new FakeReadyMarkerWriter(fs, markerReader);
        var resultWriter = new FakeEndpointResultWriter(fs);
        var resultReader = new FakeEndpointResultReader(resultWriter);
        var hasher = new FakeHashCalculator(path => HashFromContent(fs, path));
        var clock = new FakeClock(Now);

        var claimLog = new FakeEndpointClaimEventLog(fs);
        var registry = new InMemoryEndpointOperationRegistry();
        var endpoint = new EndpointService(fs, hasher, markerReader, resultWriter, claimLog, registry, clock);
        var stagingService = new MasterStagingService(fs, markerWriter, clock);

        var options = new StagedTransferExecutorOptions
        {
            PollInterval = TimeSpan.FromMilliseconds(1),
            PerActionTimeout = TimeSpan.FromSeconds(30),
            AfterStageAsync = async (stage, ct) =>
            {
                if (onBeforeEndpointPump is not null)
                    await onBeforeEndpointPump(stage, fs);
                await endpoint.ProcessOneAsync(EndpointJobs, allowlist, ct);
            }
        };

        var executor = new StagedTransferExecutor(
            fs,
            stagingService,
            resultReader,
            clock,
            options,
            pauseController: pauseController,
            endpointClaimLog: claimLog);
        var eventLog = new FakeActionEventLog();
        var job = new JobHandle
        {
            RunId = plan.RunIdCandidate,
            JobFolder = @"C:\Jobs\test",
            Metadata = new JobMetadata { RunId = plan.RunIdCandidate, CreatedAt = Now },
            Plan = plan,
            EventLog = eventLog
        };

        return new TestHarness
        {
            Fs = fs,
            Endpoint = endpoint,
            Executor = executor,
            EventLog = eventLog,
            Job = job,
            ClaimLog = claimLog,
            Hasher = hasher
        };
    }

    private static HashOutcome HashFromContent(FakeFileSystem fs, string path)
    {
        if (!fs.HasFile(path))
            return new HashOutcome("SHA-256", null, FileStatus.Error);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs.GetContent(path)))
            .ToLowerInvariant();
        return new HashOutcome("SHA-256", hash, FileStatus.Ok);
    }

    private static SyncAction CopyAction(string actionId, string relPath, byte[] bytes,
        SyncActionType type = SyncActionType.CopyNew) =>
        new()
        {
            ActionId = actionId,
            RelativePath = RelativeFilePath.Parse(relPath),
            Type = type,
            Reason = type == SyncActionType.CopyOverwrite ? ActionReason.Different : ActionReason.OnlyInLeft,
            ExpectedSizeBytes = bytes.Length,
            ExpectedLastModifiedUtc = T1,
            ExpectedChecksum = Sha256Hex(bytes),
            ExpectedChecksumAlgorithm = "SHA-256"
        };

    private static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();

    private static SyncPlan PlanWith(params SyncAction[] actions) => new()
    {
        RunIdCandidate = "run-staged",
        LeftRoot = LeftRoot,
        RightRoot = RightRoot,
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        GeneratedAt = Now,
        Actions = actions
    };

    [Fact]
    public async Task ExecuteAsync_SingleAction_TraversesFullStateMachineToFinalized()
    {
        var bytes = "hello-staged"u8.ToArray();
        var plan = PlanWith(CopyAction("act-0001", "file.bin", bytes));
        var harness = Build(plan, new PathAllowlist([RightRoot]), seed =>
        {
            seed.AddFile(System.IO.Path.Combine(LeftRoot, "file.bin"), bytes, T1);
        });

        await harness.Executor.ExecuteAsync(harness.Job, EndpointJobs);

        var transitions = harness.EventLog.Events.Select(e => (e.FromState, e.ToState)).ToList();
        Assert.Equal((ActionState.Approved, ActionState.CopyingToStaging), transitions[0]);
        Assert.Equal((ActionState.CopyingToStaging, ActionState.CopiedToStaging), transitions[1]);
        Assert.Equal((ActionState.CopiedToStaging, ActionState.DestinationVerifying), transitions[2]);
        Assert.Equal((ActionState.DestinationVerifying, ActionState.Finalized), transitions[3]);

        Assert.True(harness.Fs.HasFile(System.IO.Path.Combine(RightRoot, "file.bin")));
    }

    [Fact]
    public async Task ExecuteAsync_PlanChecksumMismatch_FailsBeforePublishingReadyMarker()
    {
        var approvedBytes = "approved"u8.ToArray();
        var actualBytes = "tamper!!"u8.ToArray();
        var plan = PlanWith(CopyAction("act-0001", "file.bin", approvedBytes));
        var harness = Build(plan, new PathAllowlist([RightRoot]), seed =>
        {
            seed.AddFile(System.IO.Path.Combine(LeftRoot, "file.bin"), actualBytes, T1);
        });

        await harness.Executor.ExecuteAsync(harness.Job, EndpointJobs);

        var states = await CurrentStateReplay.ReplayAsync(plan, harness.EventLog);
        Assert.Equal(ActionState.Failed, Assert.Single(states).State);

        var failure = Assert.Single(harness.EventLog.Events, e => e.ToState == ActionState.Failed);
        Assert.Contains("approved plan", failure.Message);
        Assert.Equal(plan.Actions[0].ExpectedChecksum, failure.Details?["expectedHash"]);
        Assert.Equal(Sha256Hex(actualBytes), failure.Details?["actualHash"]);
        Assert.DoesNotContain(harness.Fs.AllPaths,
            p => p.EndsWith(".ready.json", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(harness.Fs.AllPaths,
            p => p.Contains(@"\.AegisSyncStaging\incoming\", StringComparison.OrdinalIgnoreCase));
        Assert.False(harness.Fs.HasFile(System.IO.Path.Combine(RightRoot, "file.bin")));
    }

    [Fact]
    public async Task ExecuteAsync_MirrorsEndpointHashProgressIntoMasterVerificationProgress()
    {
        var bytes = "hello-staged-progress"u8.ToArray();
        var plan = PlanWith(CopyAction("act-0001", "file.bin", bytes));
        var harness = Build(plan, new PathAllowlist([RightRoot]), seed =>
        {
            seed.AddFile(System.IO.Path.Combine(LeftRoot, "file.bin"), bytes, T1);
        });
        var reportedBytes = bytes.Length / 2;
        harness.Hasher.OnCompute = (_, progress) =>
            progress?.Report(new HashProgress(reportedBytes, bytes.Length));

        await harness.Executor.ExecuteAsync(harness.Job, EndpointJobs);

        var ev = Assert.Single(harness.EventLog.Events, e =>
            e.FromState == ActionState.DestinationVerifying &&
            e.ToState == ActionState.DestinationVerifying);
        Assert.Equal("act-0001", ev.ActionId);
        Assert.Equal(reportedBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ev.Details?["verifyBytes"]);
        Assert.Equal(bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ev.Details?["verifyTotalBytes"]);
    }

    [Fact]
    public async Task ExecuteAsync_AllActions_LandInFinalizedAndDestinationsExist()
    {
        var a = "alpha"u8.ToArray();
        var b = "beta"u8.ToArray();
        var c = "gamma"u8.ToArray();
        var plan = PlanWith(
            CopyAction("act-0001", "a.bin", a),
            CopyAction("act-0002", "b.bin", b),
            CopyAction("act-0003", "c.bin", c));

        var harness = Build(plan, new PathAllowlist([RightRoot]), seed =>
        {
            seed.AddFile(System.IO.Path.Combine(LeftRoot, "a.bin"), a, T1);
            seed.AddFile(System.IO.Path.Combine(LeftRoot, "b.bin"), b, T1);
            seed.AddFile(System.IO.Path.Combine(LeftRoot, "c.bin"), c, T1);
        });

        await harness.Executor.ExecuteAsync(harness.Job, EndpointJobs);

        var states = await CurrentStateReplay.ReplayAsync(plan, harness.EventLog);
        Assert.All(states, s => Assert.Equal(ActionState.Finalized, s.State));

        Assert.True(harness.Fs.HasFile(System.IO.Path.Combine(RightRoot, "a.bin")));
        Assert.True(harness.Fs.HasFile(System.IO.Path.Combine(RightRoot, "b.bin")));
        Assert.True(harness.Fs.HasFile(System.IO.Path.Combine(RightRoot, "c.bin")));
    }

    [Fact]
    public async Task ExecuteAsync_MultipleActions_StartsNextActionOnlyAfterPreviousFinalizes()
    {
        var a = "alpha"u8.ToArray();
        var b = "beta"u8.ToArray();
        var c = "gamma"u8.ToArray();
        var plan = PlanWith(
            CopyAction("act-0001", "a.bin", a),
            CopyAction("act-0002", "b.bin", b),
            CopyAction("act-0003", "c.bin", c));

        var harness = Build(plan, new PathAllowlist([RightRoot]), seed =>
        {
            seed.AddFile(System.IO.Path.Combine(LeftRoot, "a.bin"), a, T1);
            seed.AddFile(System.IO.Path.Combine(LeftRoot, "b.bin"), b, T1);
            seed.AddFile(System.IO.Path.Combine(LeftRoot, "c.bin"), c, T1);
        });

        await harness.Executor.ExecuteAsync(harness.Job, EndpointJobs);

        var events = harness.EventLog.Events;
        var firstFinalized = events.FindIndex(e =>
            e.ActionId == "act-0001" && e.ToState == ActionState.Finalized);
        var secondStarted = events.FindIndex(e => e.ActionId == "act-0002");
        var secondFinalized = events.FindIndex(e =>
            e.ActionId == "act-0002" && e.ToState == ActionState.Finalized);
        var thirdStarted = events.FindIndex(e => e.ActionId == "act-0003");

        Assert.True(firstFinalized >= 0);
        Assert.True(secondStarted > firstFinalized);
        Assert.True(secondFinalized >= 0);
        Assert.True(thirdStarted > secondFinalized);
    }

    [Fact]
    public async Task ExecuteAsync_PauseControllerBlocksBetweenActionsBeforeNextActionStarts()
    {
        var a = "alpha"u8.ToArray();
        var b = "beta"u8.ToArray();
        var pause = new BlockingSecondWaitPauseController();
        var plan = PlanWith(
            CopyAction("act-0001", "a.bin", a),
            CopyAction("act-0002", "b.bin", b));

        var harness = Build(
            plan,
            new PathAllowlist([RightRoot]),
            seed =>
            {
                seed.AddFile(System.IO.Path.Combine(LeftRoot, "a.bin"), a, T1);
                seed.AddFile(System.IO.Path.Combine(LeftRoot, "b.bin"), b, T1);
            },
            pauseController: pause);

        var executeTask = harness.Executor.ExecuteAsync(harness.Job, EndpointJobs);
        await pause.SecondWaitEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains(harness.EventLog.Events, e =>
            e.ActionId == "act-0001" && e.ToState == ActionState.Finalized);
        Assert.DoesNotContain(harness.EventLog.Events, e => e.ActionId == "act-0002");

        pause.ReleaseSecondWait();
        await executeTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains(harness.EventLog.Events, e =>
            e.ActionId == "act-0002" && e.ToState == ActionState.Finalized);
    }

    [Fact]
    public async Task ExecuteAsync_CancelRequestedBetweenActionsStopsBeforeNextActionStarts()
    {
        var a = "alpha"u8.ToArray();
        var b = "beta"u8.ToArray();
        var cancel = new CancelOnSecondActionGateController();
        var plan = PlanWith(
            CopyAction("act-0001", "a.bin", a),
            CopyAction("act-0002", "b.bin", b));

        var harness = Build(
            plan,
            new PathAllowlist([RightRoot]),
            seed =>
            {
                seed.AddFile(System.IO.Path.Combine(LeftRoot, "a.bin"), a, T1);
                seed.AddFile(System.IO.Path.Combine(LeftRoot, "b.bin"), b, T1);
            },
            pauseController: cancel);

        var ex = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            harness.Executor.ExecuteAsync(harness.Job, EndpointJobs));

        Assert.Contains("Cancelled via control channel", ex.Message);
        Assert.Contains(harness.EventLog.Events, e =>
            e.ActionId == "act-0001" && e.ToState == ActionState.Finalized);
        Assert.DoesNotContain(harness.EventLog.Events, e => e.ActionId == "act-0002");
    }

    [Fact]
    public async Task ExecuteAsync_HashMismatchOnOneAction_DoesNotAffectOthers()
    {
        // SR-FILE-005 + SR-VERIFY-002: partial failure is contained.
        var a = "alpha"u8.ToArray();
        var b = "beta-original"u8.ToArray();
        var c = "gamma"u8.ToArray();
        var plan = PlanWith(
            CopyAction("act-0001", "a.bin", a),
            CopyAction("act-0002", "b.bin", b),
            CopyAction("act-0003", "c.bin", c));

        var harness = Build(plan, new PathAllowlist([RightRoot]),
            seed =>
            {
                seed.AddFile(System.IO.Path.Combine(LeftRoot, "a.bin"), a, T1);
                seed.AddFile(System.IO.Path.Combine(LeftRoot, "b.bin"), b, T1);
                seed.AddFile(System.IO.Path.Combine(LeftRoot, "c.bin"), c, T1);
            },
            onBeforeEndpointPump: (stage, fs) =>
            {
                if (stage.Marker.ActionId == "act-0002")
                {
                    // Corrupt the staged payload: different bytes, same length.
                    fs.MutateFile(stage.StagedPayloadPath,
                        System.Text.Encoding.ASCII.GetBytes(new string('Z', b.Length)));
                }
                return Task.CompletedTask;
            });

        await harness.Executor.ExecuteAsync(harness.Job, EndpointJobs);

        var states = await CurrentStateReplay.ReplayAsync(plan, harness.EventLog);
        var byId = states.ToDictionary(s => s.ActionId);

        Assert.Equal(ActionState.Finalized, byId["act-0001"].State);
        Assert.Equal(ActionState.DestinationVerificationFailed, byId["act-0002"].State);
        Assert.Equal(ActionState.Finalized, byId["act-0003"].State);

        Assert.True(harness.Fs.HasFile(System.IO.Path.Combine(RightRoot, "a.bin")));
        Assert.False(harness.Fs.HasFile(System.IO.Path.Combine(RightRoot, "b.bin")));
        Assert.True(harness.Fs.HasFile(System.IO.Path.Combine(RightRoot, "c.bin")));
    }

    [Fact]
    public async Task ExecuteAsync_RestrictedPathPolicyRejection_LogsFailed()
    {
        // Single-action plan where the destination is outside the restricted roots.
        var b = "beta"u8.ToArray();
        var actB = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("b.bin"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.OnlyInLeft,
            ExpectedSizeBytes = b.Length,
            ExpectedLastModifiedUtc = T1
        };
        var plan = new SyncPlan
        {
            RunIdCandidate = "run-staged",
            LeftRoot = LeftRoot,
            RightRoot = @"C:\Forbidden",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = Now,
            Actions = [actB]
        };

        var harness = Build(plan, new PathAllowlist([RightRoot]), seed =>
        {
            seed.AddFile(System.IO.Path.Combine(LeftRoot, "b.bin"), b, T1);
        });

        await harness.Executor.ExecuteAsync(harness.Job, EndpointJobs);

        var states = await CurrentStateReplay.ReplayAsync(plan, harness.EventLog);
        Assert.Equal(ActionState.Failed, Assert.Single(states).State);
        Assert.Contains(harness.EventLog.Events,
            e => (e.Message ?? "").Contains("Endpoint rejected by policy.", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ExecuteAsync_SourceDrift_SkipsAction()
    {
        var bytes = "abc"u8.ToArray();
        var action = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("file.bin"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.OnlyInLeft,
            ExpectedSizeBytes = 999, // plan expects 999 bytes; actual file is 3 bytes → drift
            ExpectedLastModifiedUtc = T1
        };
        var plan = PlanWith(action);
        var harness = Build(plan, new PathAllowlist([RightRoot]), seed =>
        {
            seed.AddFile(System.IO.Path.Combine(LeftRoot, "file.bin"), bytes, T1);
        });

        await harness.Executor.ExecuteAsync(harness.Job, EndpointJobs);

        var states = await CurrentStateReplay.ReplayAsync(plan, harness.EventLog);
        Assert.Equal(ActionState.Skipped, Assert.Single(states).State);
        Assert.False(harness.Fs.HasFile(System.IO.Path.Combine(RightRoot, "file.bin")));
    }

    [Fact]
    public async Task CurrentStateReplay_FromExecutorEventLog_MatchesTerminalState()
    {
        var a = "alpha"u8.ToArray();
        var b = "beta"u8.ToArray();
        var plan = PlanWith(
            CopyAction("act-0001", "a.bin", a),
            CopyAction("act-0002", "b.bin", b));
        var harness = Build(plan, new PathAllowlist([RightRoot]), seed =>
        {
            seed.AddFile(System.IO.Path.Combine(LeftRoot, "a.bin"), a, T1);
            seed.AddFile(System.IO.Path.Combine(LeftRoot, "b.bin"), b, T1);
        });

        await harness.Executor.ExecuteAsync(harness.Job, EndpointJobs);

        var snapshot = await CurrentStateReplay.ReplayAsync(plan, harness.EventLog);
        Assert.All(snapshot, s => Assert.Equal(ActionState.Finalized, s.State));

        // Replay is idempotent.
        var snapshot2 = await CurrentStateReplay.ReplayAsync(plan, harness.EventLog);
        Assert.Equal(
            snapshot.Select(s => (s.ActionId, s.State)).ToHashSet(),
            snapshot2.Select(s => (s.ActionId, s.State)).ToHashSet());
    }

    [Fact]
    public async Task ExecuteAsync_ReportAction_LogsFinalizedWithoutDestinationCopy()
    {
        var plan = PlanWith(new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("only-right.bin"),
            Type = SyncActionType.Report,
            Reason = ActionReason.OnlyInRight
        });
        var harness = Build(plan, new PathAllowlist([RightRoot]));

        await harness.Executor.ExecuteAsync(harness.Job, EndpointJobs);

        var last = harness.EventLog.Events[^1];
        Assert.Equal(ActionState.Finalized, last.ToState);
        Assert.False(harness.Fs.HasFile(System.IO.Path.Combine(RightRoot, "only-right.bin")));
    }

    [Fact]
    public async Task ExecuteAsync_IgnoredReportAction_LogsSkipped()
    {
        var plan = PlanWith(new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("conflict.bin"),
            Type = SyncActionType.Report,
            Reason = ActionReason.NameConflict,
            Approval = PlanActionApproval.Ignore
        });
        var harness = Build(plan, new PathAllowlist([RightRoot]));

        await harness.Executor.ExecuteAsync(harness.Job, EndpointJobs);

        var ev = Assert.Single(harness.EventLog.Events);
        Assert.Equal(ActionState.Skipped, ev.ToState);
        Assert.Contains("Skipped by user", ev.Message);
    }

    [Fact]
    public async Task ExecuteAsync_VerifyAction_FailsExplicitly()
    {
        var plan = PlanWith(new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("same.bin"),
            Type = SyncActionType.Verify,
            Reason = ActionReason.Same
        });
        var harness = Build(plan, new PathAllowlist([RightRoot]));

        await harness.Executor.ExecuteAsync(harness.Job, EndpointJobs);

        var last = harness.EventLog.Events[^1];
        Assert.Equal(ActionState.Failed, last.ToState);
        Assert.Contains("not supported", last.Message);
    }

    private sealed class BlockingSecondWaitPauseController : IJobPauseController
    {
        private readonly TaskCompletionSource _secondWaitEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseSecondWait =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _waitCalls;

        public TaskCompletionSource SecondWaitEntered => _secondWaitEntered;

        public bool IsPaused(string runId) => !_releaseSecondWait.Task.IsCompleted &&
            _secondWaitEntered.Task.IsCompleted;

        public bool IsCancelRequested(string runId) => false;
        public void Pause(string runId) { }
        public void Resume(string runId) => ReleaseSecondWait();
        public void RequestCancel(string runId) => ReleaseSecondWait();

        public async Task WaitWhilePausedAsync(string runId, CancellationToken ct)
        {
            var call = Interlocked.Increment(ref _waitCalls);
            if (call != 2)
                return;

            _secondWaitEntered.TrySetResult();
            await _releaseSecondWait.Task.WaitAsync(ct);
        }

        public void ReleaseSecondWait() => _releaseSecondWait.TrySetResult();
    }

    private sealed class CancelOnSecondActionGateController : IJobPauseController
    {
        private int _cancelChecks;
        private bool _explicitCancelRequested;

        public bool IsPaused(string runId) => false;

        public bool IsCancelRequested(string runId) =>
            _explicitCancelRequested || Interlocked.Increment(ref _cancelChecks) >= 3;

        public void Pause(string runId) { }
        public void Resume(string runId) { }
        public void RequestCancel(string runId) => _explicitCancelRequested = true;
        public Task WaitWhilePausedAsync(string runId, CancellationToken ct) => Task.CompletedTask;
    }
}
