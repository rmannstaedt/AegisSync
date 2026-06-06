namespace AegisSync.Application.Tests;

public sealed class ReportBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 4, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task BuildAsync_EndpointCoordinatedEvents_PopulatesTopologyMetadata()
    {
        var job = Job();
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = Now,
            FromState = ActionState.Approved,
            ToState = ActionState.CopyingToStaging,
            Details = new Dictionary<string, string>
            {
                ["sourceEndpointId"] = "firebird",
                ["destinationEndpointId"] = "aegis"
            }
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = Now.AddSeconds(1),
            FromState = ActionState.CopiedToStaging,
            ToState = ActionState.DestinationVerifying,
            Details = new Dictionary<string, string>
            {
                ["destinationEndpointId"] = "aegis"
            }
        });
        await job.EventLog.AppendAsync(new ActionEvent
        {
            ActionId = "act-0001",
            Timestamp = Now.AddSeconds(2),
            FromState = ActionState.Finalizing,
            ToState = ActionState.Finalized,
            Details = new Dictionary<string, string>
            {
                ["actualHash"] = "abc"
            }
        });

        var report = await new ReportBuilder(new FakeClock(Now)).BuildAsync(job);

        Assert.NotNull(report.Topology);
        Assert.Equal("Orchestrator", report.Topology!.CoordinatorRole);
        Assert.Equal("EndpointCoordinated", report.Topology.ExecutionModel);
        Assert.Equal(["firebird"], report.Topology.SourceEndpointIds);
        Assert.Equal(["aegis"], report.Topology.DestinationEndpointIds);
    }

    private static JobHandle Job() => new()
    {
        RunId = "run-1",
        JobFolder = @"C:\jobs\run-1",
        Metadata = new JobMetadata { RunId = "run-1", CreatedAt = Now },
        Plan = new SyncPlan
        {
            RunIdCandidate = "run-1",
            LeftRoot = @"C:\left",
            RightRoot = @"D:\right",
            SyncMode = SyncMode.OneWayLeftToRight,
            CompareMode = CompareMode.Checksum,
            GeneratedAt = Now,
            Actions =
            [
                new SyncAction
                {
                    ActionId = "act-0001",
                    RelativePath = RelativeFilePath.Parse("a.bin"),
                    Type = SyncActionType.CopyNew,
                    Reason = ActionReason.MissingRight
                }
            ]
        },
        EventLog = new FakeActionEventLog()
    };
}
