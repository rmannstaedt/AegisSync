namespace AegisSync.Application.Tests;

// Checks when suspicious-change findings block an approved plan.
public sealed class PlanSafetyGuardTests
{
    [Fact]
    public void Assess_NormalSmallOverwritePlan_IsClear()
    {
        var plan = Plan(5, SyncActionType.CopyOverwrite);

        var assessment = new SuspiciousBatchPlanSafetyGuard().Assess(plan);

        Assert.False(assessment.IsBlocked);
    }

    [Fact]
    public void Assess_LargeOverwriteWave_IsBlocked()
    {
        var plan = Plan(20, SyncActionType.CopyOverwrite);

        var assessment = new SuspiciousBatchPlanSafetyGuard().Assess(plan);

        Assert.True(assessment.IsBlocked);
        Assert.Contains(assessment.Findings, f => f.Code == "SUSPICIOUS_OVERWRITE_WAVE");
    }

    [Fact]
    public void Assess_TwoWayCopyVolumeCannotHideAnOverwriteWaveOnOneEndpoint()
    {
        var seed = Plan(20, SyncActionType.CopyOverwrite);
        var overwrites = seed.Actions.Select(action => action with
        {
            TwoWayReview = new(EndpointSide.Right, false, false, null, "overwrite")
        });
        var additions = Enumerable.Range(21, 20).Select(index => Action(index, SyncActionType.CopyNew) with
        {
            TwoWayReview = new(EndpointSide.Left, false, false, null, "new")
        });
        var result = new SuspiciousBatchPlanSafetyGuard().Assess(seed with
        {
            SyncMode = SyncMode.TwoWay,
            Actions = overwrites.Concat(additions).ToArray()
        });
        Assert.True(result.IsBlocked);
        Assert.Equal("SUSPICIOUS_OVERWRITE_WAVE_FIREBIRD", Assert.Single(result.Findings).Code);
    }

    [Fact]
    public void Assess_OverwriteByteThreshold_IsBlocked()
    {
        var plan = new SyncPlan
        {
            RunIdCandidate = "run-1",
            LeftRoot = @"C:\Left",
            RightRoot = @"D:\Right",
            SyncMode = SyncMode.OneWayLeftToRight,
            Actions =
            [
                Action(1, SyncActionType.CopyOverwrite) with { ExpectedSizeBytes = 10_000 },
                Action(2, SyncActionType.CopyNew) with { ExpectedSizeBytes = 1 }
            ]
        };
        var guard = new SuspiciousBatchPlanSafetyGuard(new PlanSafetyGuardOptions
        {
            MinimumActionCountForOverwriteWave = 100,
            MaximumOverwriteBytes = 1_000
        });

        var assessment = guard.Assess(plan);

        Assert.True(assessment.IsBlocked);
        Assert.Contains(assessment.Findings, f => f.Code == "SUSPICIOUS_OVERWRITE_BYTES");
    }

    [Fact]
    public void Assess_NewExtensionWave_IsBlocked()
    {
        var plan = new SyncPlan
        {
            RunIdCandidate = "run-1",
            LeftRoot = @"C:\Left",
            RightRoot = @"D:\Right",
            SyncMode = SyncMode.OneWayLeftToRight,
            Actions = Enumerable.Range(1, 10)
                .Select(i => Action(i, SyncActionType.CopyNew) with
                {
                    RelativePath = RelativeFilePath.Parse($"file-{i}.locked")
                })
                .ToArray()
        };
        var guard = new SuspiciousBatchPlanSafetyGuard(new PlanSafetyGuardOptions
        {
            MinimumActionCountForNewExtensionWave = 10
        });

        var assessment = guard.Assess(plan);

        Assert.True(assessment.IsBlocked);
        Assert.Contains(assessment.Findings, f => f.Code == "SUSPICIOUS_NEW_EXTENSION_WAVE");
    }

    [Fact]
    public void Assess_SameSizeOverwriteWave_IsBlocked()
    {
        var plan = new SyncPlan
        {
            RunIdCandidate = "run-1",
            LeftRoot = @"C:\Left",
            RightRoot = @"D:\Right",
            SyncMode = SyncMode.OneWayLeftToRight,
            Actions = Enumerable.Range(1, 10)
                .Select(i => Action(i, SyncActionType.CopyOverwrite) with
                {
                    ExpectedSizeBytes = 100,
                    ExpectedDestinationSizeBytes = 100
                })
                .ToArray()
        };
        var guard = new SuspiciousBatchPlanSafetyGuard(new PlanSafetyGuardOptions
        {
            MinimumActionCountForOverwriteWave = 100,
            MinimumActionCountForSameSizeOverwriteWave = 10
        });

        var assessment = guard.Assess(plan);

        Assert.True(assessment.IsBlocked);
        Assert.Contains(assessment.Findings, f => f.Code == "SUSPICIOUS_SAME_SIZE_OVERWRITE_WAVE");
    }

    [Fact]
    public void Assess_IgnoredOverwrites_DoNotTrigger()
    {
        var plan = new SyncPlan
        {
            RunIdCandidate = "run-1",
            LeftRoot = @"C:\Left",
            RightRoot = @"D:\Right",
            SyncMode = SyncMode.OneWayLeftToRight,
            Actions = Enumerable.Range(1, 20)
                .Select(i => Action(i, SyncActionType.CopyOverwrite) with { Approval = PlanActionApproval.Ignore })
                .ToArray()
        };

        var assessment = new SuspiciousBatchPlanSafetyGuard().Assess(plan);

        Assert.False(assessment.IsBlocked);
    }

    [Fact]
    public void Assess_ZeroGuardThresholds_DisableSuspiciousPlanGuards()
    {
        var overwriteActions = Enumerable.Range(1, 20)
            .Select(i => Action(i, SyncActionType.CopyOverwrite) with
            {
                ExpectedSizeBytes = 10_000,
                ExpectedDestinationSizeBytes = 10_000
            });
        var copyNewActions = Enumerable.Range(21, 20)
            .Select(i => Action(i, SyncActionType.CopyNew) with
            {
                RelativePath = RelativeFilePath.Parse($"file-{i}.locked")
            });
        var plan = new SyncPlan
        {
            RunIdCandidate = "run-1",
            LeftRoot = @"C:\Left",
            RightRoot = @"D:\Right",
            SyncMode = SyncMode.OneWayLeftToRight,
            Actions = overwriteActions.Concat(copyNewActions).ToArray()
        };
        var guard = new SuspiciousBatchPlanSafetyGuard(new PlanSafetyGuardOptions
        {
            MinimumActionCountForOverwriteWave = 0,
            MaximumOverwriteRatio = 0,
            MaximumOverwriteBytes = 0,
            MinimumActionCountForNewExtensionWave = 0,
            MaximumSingleExtensionNewFileRatio = 0,
            MinimumActionCountForSameSizeOverwriteWave = 0,
            MaximumSameSizeOverwriteRatio = 0
        });

        var assessment = guard.Assess(plan);

        Assert.False(assessment.IsBlocked);
        Assert.Empty(assessment.Findings);
    }

    private static SyncPlan Plan(int count, SyncActionType actionType) => new()
    {
        RunIdCandidate = "run-1",
        LeftRoot = @"C:\Left",
        RightRoot = @"D:\Right",
        SyncMode = SyncMode.OneWayLeftToRight,
        Actions = Enumerable.Range(1, count).Select(i => Action(i, actionType)).ToArray()
    };

    private static SyncAction Action(int index, SyncActionType actionType) => new()
    {
        ActionId = $"act-{index:0000}",
        RelativePath = RelativeFilePath.Parse($"file-{index}.txt"),
        Type = actionType,
        Reason = ActionReason.NewerLeft,
        ExpectedSizeBytes = 100
    };
}
