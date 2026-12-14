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
    public async Task BuildAsync_TwoWayHistoryUsesOnlyTheActualApprovedRoute()
    {
        var plan = Plan(actionCount: 6, actionSizeBytes: 128 * MiB) with { SyncMode = SyncMode.TwoWay };
        var left = plan.Actions.Select(action => WithSource(action, EndpointSide.Left)).ToArray();
        var right = plan.Actions.Select(action => WithSource(action, EndpointSide.Right)).ToArray();
        var leftPlan = plan with { Actions = left };
        var rightPlan = plan with { Actions = right };
        var mixedPlan = plan with { Actions = [.. left.Take(5), right[^1]] };
        var skipOpposite = mixedPlan with { Actions = [.. left.Take(5), right[^1] with { Approval = PlanActionApproval.Ignore }] };

        var leftSample = await Observe(leftPlan);
        var rightSample = await Observe(rightPlan);
        var mixed = await Observe(mixedPlan);
        var skipped = await Observe(skipOpposite);

        Assert.NotEqual(leftSample.Key, rightSample.Key);
        Assert.Equal(leftSample.Key, skipped.Key);
        Assert.Equal(5, skipped.CompletedFileActions);
        Assert.Equal(6, mixed.CompletedFileActions);
        Assert.Equal(@"H:\right", rightSample.Key.SourceRootIdentity);
        Assert.Equal(@"C:\left", rightSample.Key.DestinationRootIdentity);
        Assert.Equal(plan.RightEndpointId, rightSample.Key.SourceEndpointId);
        Assert.Equal(plan.LeftEndpointId, rightSample.Key.DestinationEndpointId);
        Assert.Equal(new PerformanceHistoryDescription(plan.RightRoot, plan.LeftRoot), rightSample.Description);
        Assert.True(PerformanceHistoryPolicy.IsEligible(rightSample));
        Assert.False(PerformanceHistoryPolicy.IsEligible(mixed));
        Assert.False(PerformanceHistoryPolicy.IsEligible(leftSample with
        {
            Key = leftSample.Key with { SyncDirection = nameof(SyncMode.TwoWay) }
        }));

        async Task<PerformanceObservation> Observe(SyncPlan reviewed)
        {
            var log = new FakeActionEventLog();
            await AppendCompletedActionsAsync(log, reviewed);
            return Assert.Single(await new PerformanceObservationBuilder().BuildAsync(
                Job(reviewed, log, "backup", "photos"), JobStatus.Completed));
        }

        static SyncAction WithSource(SyncAction action, EndpointSide source) =>
            action with { TwoWayReview = new(source, false, false, null, "observation") };
    }

    [Fact]
    public async Task ProgressAndTimingCountOnlyApprovedCopies()
    {
        var plan = Plan(5, MiB);
        plan = plan with
        {
            Actions = [
                plan.Actions[0],
                plan.Actions[1] with { Approval = PlanActionApproval.Ignore },
                plan.Actions[2] with { Approval = PlanActionApproval.RightToLeft },
                plan.Actions[3] with { Approval = PlanActionApproval.LeftToRight },
                plan.Actions[4] with { Type = SyncActionType.Skip, Approval = PlanActionApproval.Ignore }
            ]
        };
        Assert.Contains("unsupported approval", PlanExecutionAdmission.CheckShape(plan, endpointExecution: true)?.Message);
        Assert.Equal(MiB, JobProgressCheckpoint.MeasureBacklog(plan).Bytes);

        var log = new FakeActionEventLog();
        await AppendCompletedActionsAsync(log, plan);
        var observation = Assert.Single(await new PerformanceObservationBuilder().BuildAsync(
            Job(plan, log, "backup", "photos"), JobStatus.Completed));
        Assert.Equal(1, observation.CompletedFileActions);
        Assert.Equal(MiB, observation.CopyBytes);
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
                ExpectedLastModifiedUtc = StartedAt,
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
