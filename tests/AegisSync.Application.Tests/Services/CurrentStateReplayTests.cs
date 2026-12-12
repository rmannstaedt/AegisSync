namespace AegisSync.Application.Tests;

// Exercises replay from initial approval through the last applicable journal event.
public class CurrentStateReplayTests
{
    private static readonly DateTimeOffset T = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static SyncPlan PlanWith(params string[] actionIds) => new()
    {
        Actions = [.. actionIds.Select(id => new SyncAction
        {
            ActionId = id,
            RelativePath = RelativeFilePath.Parse($"{id}.txt"),
            Type = SyncActionType.CopyNew,
            Reason = ActionReason.MissingRight
        })]
    };

    [Fact]
    public async Task Replay_NoEvents_AllActionsAreApproved()
    {
        var plan = PlanWith("a", "b");
        var log = new FakeActionEventLog();
        var states = await CurrentStateReplay.ReplayAsync(plan, log);

        Assert.All(states, s => Assert.Equal(ActionState.Approved, s.State));
    }

    [Fact]
    public async Task Replay_AppliesFinalState_FromLastEvent()
    {
        var plan = PlanWith("a");
        var log = new FakeActionEventLog();
        log.Events.AddRange(new[]
        {
            new ActionEvent { ActionId = "a", Timestamp = T,
                FromState = ActionState.Approved, ToState = ActionState.CopyingToStaging },
            new ActionEvent { ActionId = "a", Timestamp = T.AddSeconds(1),
                FromState = ActionState.CopyingToStaging, ToState = ActionState.Finalized,
                Message = "done" }
        });

        var states = await CurrentStateReplay.ReplayAsync(plan, log);
        var s = Assert.Single(states);
        Assert.Equal(ActionState.Finalized, s.State);
        Assert.Equal("done", s.LastMessage);
    }

    [Fact]
    public async Task Replay_EventForUnknownAction_IsIgnored()
    {
        var plan = PlanWith("a");
        var log = new FakeActionEventLog();
        log.Events.Add(new ActionEvent
        {
            ActionId = "unknown", Timestamp = T,
            FromState = ActionState.Approved, ToState = ActionState.Failed
        });

        var states = await CurrentStateReplay.ReplayAsync(plan, log);
        Assert.Equal(ActionState.Approved, Assert.Single(states).State);
    }

    [Fact]
    public async Task Replay_IgnoresLegacyStillRunningFailureArtifact()
    {
        var plan = PlanWith("a");
        var log = new FakeActionEventLog();
        log.Events.AddRange(new[]
        {
            new ActionEvent
            {
                ActionId = "a",
                Timestamp = T,
                FromState = ActionState.Approved,
                ToState = ActionState.CopyingToStaging,
                Message = "copying"
            },
            new ActionEvent
            {
                ActionId = "a",
                Timestamp = T.AddSeconds(1),
                FromState = ActionState.Approved,
                ToState = ActionState.Failed,
                Message = "Endpoint destination operation 'run-copy-batch-destination' is still running or not yet observable.",
                Details = new Dictionary<string, string>
                {
                    ["error"] = "Endpoint destination operation 'run-copy-batch-destination' is still running or not yet observable."
                }
            }
        });

        var states = await CurrentStateReplay.ReplayAsync(plan, log);
        var state = Assert.Single(states);
        Assert.Equal(ActionState.CopyingToStaging, state.State);
        Assert.Equal("copying", state.LastMessage);
    }
}
