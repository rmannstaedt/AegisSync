using AegisSync.Infrastructure;

namespace AegisSync.Cli.Tests;

// Verifies submit command behavior against its callers' expectations.
public sealed class SubmitCommandTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Submit_CreatesFreshRunIdForEachSubmission()
    {
        var command = SubmitCommand.Build(
            new FakePlanReader(EmptyPlan("plan-candidate")),
            new SuspiciousBatchPlanSafetyGuard());

        var exitCode = await command
            .Parse($"--plan plan.json --submit-folder \"{_dir.Root}\"")
            .InvokeAsync();

        Assert.Equal(0, exitCode);
        var submitPath = Assert.Single(Directory.GetFiles(_dir.Root, "*.submit.json"));
        var submit = await SubmitProtocol.TryReadAsync(submitPath);

        Assert.NotNull(submit);
        Assert.NotEqual("plan-candidate", submit!.RunId);
        Assert.Matches("^[a-f0-9]{32}$", submit.RunId);
        Assert.Equal(SubmitProtocol.ApprovedSchemaVersion, submit.SchemaVersion);
        Assert.Equal(SubmitProtocol.ApprovedPlanPath(_dir.Root, submit.RunId), submit.PlanPath);
        var sealedPlan = await new JsonSyncPlanReader().ReadAsync(submit.PlanPath);
        Assert.Equal(PlanRevision.Compute(EmptyPlan("plan-candidate")), submit.PlanRevision);
        Assert.Equal(submit.PlanRevision, PlanRevision.Compute(sealedPlan));
    }

    [Fact]
    public async Task Submit_TwoWayReviewDoesNotPublishAnUnboundQueueRequest()
    {
        var plan = EmptyPlan("two-way") with
        {
            SchemaVersion = SyncPlan.TwoWaySchemaVersion, SyncMode = SyncMode.TwoWay,
            TwoWayReview = new(Guid.NewGuid().ToString("N"), null, true, "roots", [])
        };
        var command = SubmitCommand.Build(new FakePlanReader(plan), new SuspiciousBatchPlanSafetyGuard());
        var exitCode = await command.Parse($"--plan plan.json --submit-folder \"{_dir.Root}\"").InvokeAsync();
        Assert.Equal(2, exitCode);
        Assert.Empty(Directory.GetFileSystemEntries(_dir.Root));
    }

    private static SyncPlan EmptyPlan(string runIdCandidate) => new()
    {
        RunIdCandidate = runIdCandidate,
        LeftRoot = @"C:\Left",
        RightRoot = @"D:\Right",
        SyncMode = SyncMode.OneWayLeftToRight,
        CompareMode = CompareMode.Checksum,
        Actions = []
    };

    // Provides a controllable plan reader so the test can exercise its caller in isolation.
    private sealed class FakePlanReader(SyncPlan plan) : ISyncPlanReader
    {
        public Task<SyncPlan> ReadAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(plan);
    }

    // Allocates an isolated filesystem root and disposes the fixture after the test.
    private sealed class TempDirectory : IDisposable
    {
        public string Root { get; } = Path.Combine(
            Path.GetTempPath(),
            "AegisSyncCliTests",
            Path.GetRandomFileName());

        public TempDirectory() => Directory.CreateDirectory(Root);

        public void Dispose()
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
    }
}
