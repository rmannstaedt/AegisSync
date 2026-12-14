namespace AegisSync.Infrastructure.Tests;

// Verifies durable job control behavior against its callers' expectations.
public sealed class DurableJobControlTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    [Fact]
    public void QueuedGroupControlSurvivesRestartAndIgnoresSupersededAcknowledgments()
    {
        var storage = new FileSystemJobControlIntentStore(_directory.Root);
        var controller = new DurableJobPauseController(storage, new SystemClock());
        controller.ApplyGroup(["queued-first", "queued-second"], JobControlMode.Pause);

        var restarted = new DurableJobPauseController(storage, new SystemClock());
        var original = Assert.IsType<JobControlIntent>(restarted.CurrentIntent("queued-first"));
        Assert.Equal("Pausing", original.Phase);
        Assert.Equal("Pausing", restarted.CurrentIntent("queued-second")?.Phase);
        restarted.Pause("queued-first");
        Assert.Equal(original, restarted.CurrentIntent("queued-first"));

        restarted.Resume("queued-first");
        restarted.Acknowledge(original);
        Assert.Equal("Resuming", restarted.CurrentIntent("queued-first")?.Phase);
        restarted.Acknowledge(Assert.IsType<JobControlIntent>(restarted.CurrentIntent("queued-first")));
        Assert.Null(restarted.CurrentIntent("queued-first")?.Phase);
        var cancelling = Assert.Single(restarted.ApplyGroup(["queued-second"], JobControlMode.Cancel));
        var superseded = Assert.Single(restarted.ApplyGroup(["queued-second"], JobControlMode.Resume));
        Assert.Equal(cancelling, superseded);
        Assert.Equal(JobControlMode.Cancel, superseded.Mode);
        Assert.Equal(2, superseded.Revision);
        Assert.False(superseded.Acknowledged);

        var reopened = new DurableJobPauseController(storage, new SystemClock());
        Assert.Equal(2, reopened.CurrentIntent("queued-first")?.Revision);
        Assert.Equal("Cancelling", reopened.CurrentIntent("queued-second")?.Phase);
        Assert.True(reopened.IsCancelRequested("queued-second"));
    }

    [Fact]
    public void EndpointAcknowledgmentsPersistAcrossRestartAndMustMatchTheCurrentRevision()
    {
        var store = new FileSystemJobControlIntentStore(_directory.Root);
        var controller = new DurableJobPauseController(store, new SystemClock());
        controller.Pause("run");
        var pause = Assert.IsType<JobControlIntent>(controller.CurrentIntent("run"));
        controller.Acknowledge(pause, JobControlEndpointRole.Source);

        var restarted = new DurableJobPauseController(store, new SystemClock());
        Assert.True(restarted.CurrentIntent("run")!.SourceAcknowledged);
        Assert.False(restarted.CurrentIntent("run")!.Acknowledged);
        restarted.RequestCancel("run");
        restarted.Acknowledge(pause, JobControlEndpointRole.Destination);

        var cancel = Assert.IsType<JobControlIntent>(restarted.CurrentIntent("run"));
        Assert.False(cancel.DestinationAcknowledged);
        restarted.Acknowledge(cancel, JobControlEndpointRole.Destination);
        Assert.False(restarted.CurrentIntent("run")!.Acknowledged);
        restarted.Acknowledge(cancel, JobControlEndpointRole.Source);
        Assert.True(restarted.CurrentIntent("run")!.Acknowledged);
    }

    public void Dispose() => _directory.Dispose();
}
