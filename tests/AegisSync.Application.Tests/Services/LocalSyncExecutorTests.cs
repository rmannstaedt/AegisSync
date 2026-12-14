namespace AegisSync.Application.Tests;

// Checks staging, verification and overwrite preconditions for diagnostic execution.
public class LocalSyncExecutorTests
{
    private const string LeftRoot = @"C:\Left";
    private const string RightRoot = @"C:\Right";
    private static readonly DateTimeOffset Now = new(2025, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static (LocalSyncExecutor Executor, FakeFileSystem Fs, FakeActionEventLog Log,
        JobHandle Job, FakeHashCalculator Hasher) Build(
        SyncPlan plan,
        Action<FakeFileSystem>? seed = null)
    {
        var fs = new FakeFileSystem();
        fs.AddDirectory(LeftRoot);
        fs.AddDirectory(RightRoot);
        seed?.Invoke(fs);

        var log = new FakeActionEventLog();
        var hasher = new FakeHashCalculator(path => fs.HasFile(path)
            ? new HashOutcome("SHA-256", ExpectedSha(fs.GetContent(path)), FileStatus.Ok)
            : new HashOutcome("SHA-256", null, FileStatus.Error));
        var job = new JobHandle
        {
            RunId = "run-1",
            JobFolder = @"C:\Jobs\run-1",
            Metadata = new JobMetadata { RunId = "run-1", CreatedAt = Now },
            Plan = plan,
            EventLog = log
        };

        var executor = new LocalSyncExecutor(fs, hasher, new FakeClock(Now));
        return (executor, fs, log, job, hasher);
    }

    private static SyncPlan PlanOf(SyncMode mode, params SyncAction[] actions) => new()
    {
        RunIdCandidate = "run-1",
        LeftRoot = LeftRoot,
        RightRoot = RightRoot,
        SyncMode = mode,
        CompareMode = CompareMode.Checksum,
        GeneratedAt = Now,
        Actions = actions
    };

    private static string DiagnosticStagingPath(JobHandle job) =>
        Path.Combine(job.Plan.RightRoot, StagedPayloadName.GenerateDiagnostic(job.RunId, Assert.Single(job.Plan.Actions).ActionId));

    private static string ExpectedSha(byte[] bytes) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();

    [Fact]
    public async Task Execute_CopyNew_FinalizesAtDestination()
    {
        var bytes = "hello"u8.ToArray();
        var hash = ExpectedSha(bytes);
        var action = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("a.txt"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.MissingRight,
            ExpectedSizeBytes = bytes.Length,
            ExpectedLastModifiedUtc = T1,
            ExpectedChecksum = hash,
            ExpectedChecksumAlgorithm = "SHA-256"
        };

        var (executor, fs, log, job, _) = Build(PlanOf(SyncMode.OneWayLeftToRight, action), seed =>
        {
            seed.AddFile(@"C:\Left\a.txt", bytes, T1);
        });

        await executor.ExecuteAsync(job);

        Assert.True(fs.HasFile(@"C:\Right\a.txt"));
        Assert.Equal(T1, fs.TryGetMetadata(@"C:\Right\a.txt")?.LastModifiedUtc);
        Assert.False(fs.HasFile(DiagnosticStagingPath(job)));
        // BR-FILE-001: left is unchanged.
        Assert.Equal(bytes, fs.GetContent(@"C:\Left\a.txt"));
        // Last event reaches Finalized.
        Assert.Equal(ActionState.Finalized, log.Events[^1].ToState);
        Assert.Equal(0, fs.CopyWithHashCallCount);
        Assert.Equal(1, fs.CopyWithoutHashCallCount);
    }

    [Fact]
    public async Task Execute_CopyNewWithoutExpectedChecksum_HashesWhileStaging()
    {
        var bytes = "hello"u8.ToArray();
        var action = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("a.txt"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.MissingRight,
            ExpectedSizeBytes = bytes.Length,
            ExpectedLastModifiedUtc = T1
        };

        var (executor, fs, log, job, _) = Build(PlanOf(SyncMode.OneWayLeftToRight, action), seed =>
        {
            seed.AddFile(@"C:\Left\a.txt", bytes, T1);
        });

        await executor.ExecuteAsync(job);

        Assert.True(fs.HasFile(@"C:\Right\a.txt"));
        Assert.Equal(ActionState.Finalized, log.Events[^1].ToState);
        Assert.Equal(1, fs.CopyWithHashCallCount);
        Assert.Equal(0, fs.CopyWithoutHashCallCount);
    }

    [Fact]
    public async Task Execute_CopyNew_IgnoredByUser_SkipsWithoutCopy()
    {
        var bytes = "hello"u8.ToArray();
        var action = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("a.txt"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.MissingRight,
            Approval = PlanActionApproval.Ignore,
            ExpectedSizeBytes = bytes.Length,
            ExpectedLastModifiedUtc = T1
        };

        var (executor, fs, log, job, _) = Build(PlanOf(SyncMode.OneWayLeftToRight, action), seed =>
        {
            seed.AddFile(@"C:\Left\a.txt", bytes, T1);
        });

        await executor.ExecuteAsync(job);

        Assert.False(fs.HasFile(@"C:\Right\a.txt"));
        var ev = Assert.Single(log.Events);
        Assert.Equal(ActionState.Skipped, ev.ToState);
        Assert.Contains("Skipped", ev.Message);
    }

    [Fact]
    public async Task Execute_CopyOverwrite_OverwritesDestination()
    {
        var newBytes = "new-content"u8.ToArray();
        var oldBytes = "old-content"u8.ToArray();
        var hash = ExpectedSha(newBytes);
        var action = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("a.txt"),
            Type = SyncActionType.CopyOverwrite,
            Reason = ActionReason.NewerLeft,
            ExpectedSizeBytes = newBytes.Length,
            ExpectedLastModifiedUtc = T1,
            ExpectedChecksum = hash,
            ExpectedDestinationSizeBytes = oldBytes.Length,
            ExpectedDestinationLastModifiedUtc = T1
        };

        var (executor, fs, _, job, _) = Build(PlanOf(SyncMode.OneWayLeftToRight, action), seed =>
        {
            seed.AddFile(@"C:\Left\a.txt", newBytes, T1);
            seed.AddFile(@"C:\Right\a.txt", oldBytes, T1);
        });

        await executor.ExecuteAsync(job);

        Assert.Equal(newBytes, fs.GetContent(@"C:\Right\a.txt"));
    }

    [Fact]
    public async Task Execute_CopyOverwrite_DestinationChangedFromPlan_FailsWithoutOverwrite()
    {
        var newBytes = "new-content"u8.ToArray();
        var changedBytes = "changed-target"u8.ToArray();
        var action = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("a.txt"),
            Type = SyncActionType.CopyOverwrite,
            Reason = ActionReason.NewerLeft,
            ExpectedSizeBytes = newBytes.Length,
            ExpectedLastModifiedUtc = T1,
            ExpectedChecksum = ExpectedSha(newBytes),
            ExpectedDestinationSizeBytes = "old-content"u8.ToArray().Length,
            ExpectedDestinationLastModifiedUtc = T1
        };

        var (executor, fs, log, job, _) = Build(PlanOf(SyncMode.OneWayLeftToRight, action), seed =>
        {
            seed.AddFile(@"C:\Left\a.txt", newBytes, T1);
            seed.AddFile(@"C:\Right\a.txt", changedBytes, T1);
        });

        await executor.ExecuteAsync(job);

        Assert.Equal(changedBytes, fs.GetContent(@"C:\Right\a.txt"));
        var last = log.Events[^1];
        Assert.Equal(ActionState.Failed, last.ToState);
        Assert.Contains("Destination changed", last.Message);
    }

    [Fact]
    public async Task Execute_CopyOverwrite_RechecksDestinationAfterStagedVerification()
    {
        const string destination = @"C:\Right\a.txt";
        var original = "old"u8.ToArray();
        var replacement = "new"u8.ToArray();
        var changed = "external edit"u8.ToArray();
        var hash = ExpectedSha(replacement);
        var action = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("a.txt"),
            Type = SyncActionType.CopyOverwrite,
            Reason = ActionReason.NewerLeft,
            ExpectedSizeBytes = replacement.Length,
            ExpectedLastModifiedUtc = T1,
            ExpectedChecksum = hash,
            ExpectedDestinationSizeBytes = original.Length,
            ExpectedDestinationLastModifiedUtc = T1
        };
        var (_, fs, log, job, _) = Build(PlanOf(SyncMode.OneWayLeftToRight, action), seed =>
        {
            seed.AddFile(@"C:\Left\a.txt", replacement, T1);
            seed.AddFile(destination, original, T1);
        });
        var hasher = new FakeHashCalculator(_ =>
        {
            fs.AddFile(destination, changed, T1.AddSeconds(1));
            return new HashOutcome("SHA-256", hash, FileStatus.Ok);
        });

        await new LocalSyncExecutor(fs, hasher, new FakeClock(T1)).ExecuteAsync(job);

        Assert.Equal(changed, fs.GetContent(destination));
        Assert.Equal(ActionState.Failed, log.Events[^1].ToState);
        Assert.DoesNotContain(log.Events, e => e.ToState == ActionState.Finalized);
    }

    [Fact]
    public async Task Execute_SourceDrift_SkipsAndEmitsSkippedEvent()
    {
        // SR-FILE-003: source-drift skips the action.
        var bytes = "hello"u8.ToArray();
        var action = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("a.txt"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.MissingRight,
            ExpectedSizeBytes = 999,            // plan expects 999 bytes
            ExpectedLastModifiedUtc = T1,
            ExpectedChecksum = ExpectedSha(bytes)
        };

        var (executor, fs, log, job, _) = Build(PlanOf(SyncMode.OneWayLeftToRight, action), seed =>
        {
            seed.AddFile(@"C:\Left\a.txt", bytes, T1); // actual is 5 bytes
        });

        await executor.ExecuteAsync(job);

        Assert.False(fs.HasFile(@"C:\Right\a.txt"));
        var lastEvent = log.Events[^1];
        Assert.Equal(ActionState.Skipped, lastEvent.ToState);
        Assert.Contains("drift", lastEvent.Message!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Execute_SourceMissing_SkipsAndEmitsSkippedEvent()
    {
        var action = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("ghost.txt"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.MissingRight
        };

        var (executor, fs, log, job, _) = Build(PlanOf(SyncMode.OneWayLeftToRight, action));

        await executor.ExecuteAsync(job);

        Assert.False(fs.HasFile(@"C:\Right\ghost.txt"));
        var lastEvent = log.Events[^1];
        Assert.Equal(ActionState.Skipped, lastEvent.ToState);
    }

    [Fact]
    public async Task Execute_HashMismatch_DoesNotFinalize_LeavesNoFinalFile()
    {
        // SR-VERIFY-002: copy is not enough; checksum must match before finalization.
        var bytes = "hello"u8.ToArray();
        var action = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("a.txt"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.MissingRight,
            ExpectedSizeBytes = bytes.Length,
            ExpectedLastModifiedUtc = T1,
            ExpectedChecksum = "deadbeef" // wrong on purpose
        };

        var (executor, fs, log, job, _) = Build(PlanOf(SyncMode.OneWayLeftToRight, action), seed =>
        {
            seed.AddFile(@"C:\Left\a.txt", bytes, T1);
        });

        await executor.ExecuteAsync(job);

        Assert.False(fs.HasFile(@"C:\Right\a.txt"));
        Assert.False(fs.HasFile(DiagnosticStagingPath(job)));
        var last = log.Events[^1];
        Assert.Equal(ActionState.DestinationVerificationFailed, last.ToState);
    }

    [Fact]
    public async Task Execute_CopyNew_UsesStagedPayloadHashBeforeFinalizing()
    {
        var bytes = "hello"u8.ToArray();
        var action = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("a.txt"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.MissingRight,
            ExpectedSizeBytes = bytes.Length,
            ExpectedLastModifiedUtc = T1,
            ExpectedChecksum = ExpectedSha(bytes),
            ExpectedChecksumAlgorithm = "SHA-256"
        };

        var (executor, fs, log, job, hasher) = Build(PlanOf(SyncMode.OneWayLeftToRight, action), seed =>
        {
            seed.AddFile(@"C:\Left\a.txt", bytes, T1);
        });
        hasher.FixedOutcome = new HashOutcome("SHA-256", "bad-destination-hash", FileStatus.Ok);

        await executor.ExecuteAsync(job);

        Assert.Contains(DiagnosticStagingPath(job), hasher.RequestedPaths);
        Assert.False(fs.HasFile(@"C:\Right\a.txt"));
        Assert.False(fs.HasFile(DiagnosticStagingPath(job)));
        var last = log.Events[^1];
        Assert.Equal(ActionState.DestinationVerificationFailed, last.ToState);
        Assert.Contains("bad-destination-hash", last.Message);
    }

    [Fact]
    public async Task Execute_PerActionError_ContainedDoesNotStopRun()
    {
        // SR-FILE-005: one failed action does not abort the whole run.
        var goodBytes = "ok"u8.ToArray();
        var failBytes = "fail"u8.ToArray();
        var actionFail = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("bad.txt"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.MissingRight,
            ExpectedSizeBytes = failBytes.Length,
            ExpectedLastModifiedUtc = T1,
            ExpectedChecksum = "bad"
        };
        var actionOk = new SyncAction
        {
            ActionId = "act-0002",
            RelativePath = RelativeFilePath.Parse("good.txt"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.MissingRight,
            ExpectedSizeBytes = goodBytes.Length,
            ExpectedLastModifiedUtc = T1,
            ExpectedChecksum = ExpectedSha(goodBytes)
        };

        var (executor, fs, log, job, _) = Build(PlanOf(SyncMode.OneWayLeftToRight, actionFail, actionOk), seed =>
        {
            seed.AddFile(@"C:\Left\bad.txt", failBytes, T1);
            seed.AddFile(@"C:\Left\good.txt", goodBytes, T1);
        });

        await executor.ExecuteAsync(job);

        // bad.txt does not finalize.
        Assert.False(fs.HasFile(@"C:\Right\bad.txt"));
        // good.txt does finalize.
        Assert.True(fs.HasFile(@"C:\Right\good.txt"));

        // Both actions produced events.
        Assert.Contains(log.Events, e => e.ActionId == "act-0001");
        Assert.Contains(log.Events, e => e.ActionId == "act-0002");
        Assert.Equal(ActionState.Finalized, log.Events.Last(e => e.ActionId == "act-0002").ToState);
    }

    [Fact]
    public async Task Execute_SkippedExtra_PerformsNoIO()
    {
        var action = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("only-right.txt"),
            Type = SyncActionType.Skip,
            Reason = ActionReason.MissingLeft,
            Approval = PlanActionApproval.Ignore
        };

        var (executor, fs, log, job, _) = Build(PlanOf(SyncMode.OneWayLeftToRight, action), seed =>
        {
            seed.AddFile(@"C:\Right\only-right.txt", "x"u8.ToArray(), T1);
        });

        await executor.ExecuteAsync(job);

        // Right side untouched.
        Assert.True(fs.HasFile(@"C:\Right\only-right.txt"));
        // Left side untouched.
        Assert.False(fs.HasFile(@"C:\Left\only-right.txt"));
        var last = log.Events[^1];
        Assert.Equal(ActionState.Skipped, last.ToState);
    }

    [Fact]
    public async Task Execute_IgnoredNameConflict_LogsSkipped()
    {
        var action = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("conflict.txt"),
            Type = SyncActionType.Skip,
            Reason = ActionReason.NameConflict,
            Approval = PlanActionApproval.Ignore
        };

        var (executor, _, log, job, _) = Build(PlanOf(SyncMode.OneWayLeftToRight, action));

        await executor.ExecuteAsync(job);

        var ev = Assert.Single(log.Events);
        Assert.Equal(ActionState.Skipped, ev.ToState);
        Assert.Contains("Skipped", ev.Message);
    }

    [Fact]
    public async Task Execute_AppendsEventsPerActionInOrder()
    {
        var bytes = "data"u8.ToArray();
        var action = new SyncAction
        {
            ActionId = "act-0001",
            RelativePath = RelativeFilePath.Parse("a.txt"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.MissingRight,
            ExpectedSizeBytes = bytes.Length,
            ExpectedLastModifiedUtc = T1,
            ExpectedChecksum = ExpectedSha(bytes)
        };

        var (executor, _, log, job, _) = Build(PlanOf(SyncMode.OneWayLeftToRight, action), seed =>
        {
            seed.AddFile(@"C:\Left\a.txt", bytes, T1);
        });

        await executor.ExecuteAsync(job);

        // Expected transition trail.
        var transitions = log.Events.Select(e => (e.FromState, e.ToState)).ToList();
        Assert.Equal((ActionState.Approved, ActionState.CopyingToStaging), transitions[0]);
        Assert.Equal((ActionState.CopyingToStaging, ActionState.CopiedToStaging), transitions[1]);
        Assert.Equal((ActionState.CopiedToStaging, ActionState.DestinationVerifying), transitions[2]);
        Assert.Equal((ActionState.DestinationVerifying, ActionState.Finalizing), transitions[3]);
        Assert.Equal((ActionState.Finalizing, ActionState.Finalized), transitions[4]);
    }
}
