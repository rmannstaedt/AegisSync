namespace AegisSync.Application.Tests;

// Checks that settled work contributes measurements only when its identity and evidence qualify.
public sealed class PerformanceObservationBuilderTests
{
    private static readonly DateTimeOffset StartedAt = new(2026, 6, 14, 10, 0, 0, TimeSpan.Zero);
    private const long MiB = 1024L * 1024L;

    [Fact]
    public async Task BuildAsync_CompletedJob_BuildsObservationWithKeyAndTimings()
    {
        var log = new FakeActionEventLog();
        var plan = Plan(actionCount: 5, actionSizeBytes: 128 * MiB);
        var job = Job(plan, log, profileId: "backup", folderPairId: "photos");
        await AppendCompletedActionsAsync(log, plan);

        var observations = await new PerformanceObservationBuilder()
            .BuildAsync(job, JobStatus.Completed);

        var observation = Assert.Single(observations);
        Assert.Equal("run-1", observation.RunId);
        Assert.Equal(StartedAt, observation.StartedAtUtc);
        Assert.Equal(StartedAt.AddSeconds(98), observation.CompletedAtUtc);
        Assert.Equal(5, observation.CompletedFileActions);
        Assert.Equal(0, observation.FailedFileActions);
        Assert.False(observation.WasCancelled);
        Assert.Equal(5 * 128 * MiB, observation.CopyBytes);
        Assert.Equal(50, observation.CopySeconds);
        Assert.Equal(5 * 128 * MiB, observation.VerifyBytes);
        Assert.Equal(25, observation.VerifySeconds);
        Assert.Equal(1, observation.ActionOverheadSeconds);
        Assert.Equal(2, observation.FinalizationOverheadSeconds);
        Assert.Equal("backup", observation.Key.ProfileId);
        Assert.Equal("photos", observation.Key.FolderPairId);
        Assert.Equal("OneWayLeftToRight", observation.Key.SyncDirection);
        Assert.Equal(@"C:\left", observation.Key.SourceRootIdentity);
        Assert.Equal(@"H:\right", observation.Key.DestinationRootIdentity);
        Assert.Equal("SHA-256", observation.Key.HashAlgorithm);
        Assert.Equal(JobExecutionDispatchProof.EndpointPreconditionedExecutorKind, observation.Key.TransferMode);
        Assert.Equal(@"C:\left", observation.Description?.SourcePath);
        Assert.Equal(@"H:\right", observation.Description?.DestinationPath);
    }

    [Fact]
    public async Task BuildAsync_WithoutSavedProfileOrFolderPair_ReturnsNoObservations()
    {
        var log = new FakeActionEventLog();
        var plan = Plan(actionCount: 5, actionSizeBytes: 128 * MiB);
        await AppendCompletedActionsAsync(log, plan);

        var withoutProfile = Job(plan, log, profileId: null, folderPairId: "photos");
        var withoutPair = Job(plan, log, profileId: "backup", folderPairId: null);

        Assert.Empty(await new PerformanceObservationBuilder().BuildAsync(withoutProfile, JobStatus.Completed));
        Assert.Empty(await new PerformanceObservationBuilder().BuildAsync(withoutPair, JobStatus.Completed));
    }

    [Fact]
    public async Task BuildAsync_FailedTerminalJob_IncludesFailedFileActionsForPolicy()
    {
        var log = new FakeActionEventLog();
        var plan = Plan(actionCount: 6, actionSizeBytes: 128 * MiB);
        var job = Job(plan, log, profileId: "backup", folderPairId: "photos");

        await AppendCompletedActionsAsync(log, plan with { Actions = plan.Actions.Take(1).ToArray() });
        foreach (var action in plan.Actions.Skip(1))
        {
            await log.AppendAsync(new ActionEvent
            {
                ActionId = action.ActionId,
                Timestamp = StartedAt.AddMinutes(5),
                FromState = ActionState.Approved,
                ToState = ActionState.Failed,
                Message = "Failed."
            });
        }

        var observation = Assert.Single(await new PerformanceObservationBuilder()
            .BuildAsync(job, JobStatus.Failed));

        Assert.Equal(1, observation.CompletedFileActions);
        Assert.Equal(5, observation.FailedFileActions);
        Assert.False(PerformanceHistoryPolicy.IsEligible(observation));
    }

    private static SyncPlan Plan(int actionCount, long actionSizeBytes) => new()
    {
        RunIdCandidate = "run-1",
        LeftRoot = @"C:\left",
        RightRoot = @"H:\right",
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        GeneratedAt = StartedAt,
        Actions = Enumerable.Range(1, actionCount)
            .Select(i => new SyncAction
            {
                ActionId = $"act-{i:0000}",
                RelativePath = RelativeFilePath.Parse($"file-{i}.bin"),
                Type = SyncActionType.CopyNew,
                Reason = ActionReason.MissingRight,
                ExpectedSizeBytes = actionSizeBytes,
                ExpectedChecksumAlgorithm = "SHA-256"
            })
            .ToArray()
    };

    private static JobHandle Job(
        SyncPlan plan,
        IActionEventLog log,
        string? profileId,
        string? folderPairId) =>
        new()
        {
            RunId = "run-1",
            JobFolder = @"C:\jobs\run-1",
            Metadata = new JobMetadata
            {
                RunId = "run-1",
                CreatedAt = StartedAt,
                ProfileId = profileId,
                FolderPairId = folderPairId,
                ExecutionDispatchProof = new JobExecutionDispatchProof
                {
                    ProofId = "proof-1",
                    CreatedAt = StartedAt,
                    DestinationSpaceProofSatisfied = true,
                    PlanSafetyProofSatisfied = true,
                    ExecutorKind = JobExecutionDispatchProof.EndpointPreconditionedExecutorKind
                }
            },
            Plan = plan,
            EventLog = log
        };

    private static async Task AppendCompletedActionsAsync(FakeActionEventLog log, SyncPlan plan)
    {
        for (var index = 0; index < plan.Actions.Count; index++)
        {
            var action = plan.Actions[index];
            var start = StartedAt.AddSeconds(index * 20);
            await log.AppendAsync(new ActionEvent
            {
                ActionId = action.ActionId,
                Timestamp = start,
                FromState = ActionState.Approved,
                ToState = ActionState.CopyingToStaging
            });
            await log.AppendAsync(new ActionEvent
            {
                ActionId = action.ActionId,
                Timestamp = start.AddSeconds(10),
                FromState = ActionState.CopyingToStaging,
                ToState = ActionState.CopiedToStaging,
                Details = new Dictionary<string, string> { ["bytes"] = action.ExpectedSizeBytes!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) }
            });
            await log.AppendAsync(new ActionEvent
            {
                ActionId = action.ActionId,
                Timestamp = start.AddSeconds(11),
                FromState = ActionState.CopiedToStaging,
                ToState = ActionState.DestinationVerifying
            });
            await log.AppendAsync(new ActionEvent
            {
                ActionId = action.ActionId,
                Timestamp = start.AddSeconds(16),
                FromState = ActionState.DestinationVerifying,
                ToState = ActionState.Finalizing
            });
            await log.AppendAsync(new ActionEvent
            {
                ActionId = action.ActionId,
                Timestamp = start.AddSeconds(18),
                FromState = ActionState.Finalizing,
                ToState = ActionState.Finalized
            });
        }
    }
}
