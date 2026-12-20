namespace AegisSync.Tests;

// Run against a fresh adapter over the same files and the recovery fixture's retained state.
internal static class JobRecoveryContract
{
    public static async Task VerifyAsync(
        Func<IJobRecoveryStore> open, string runId, Func<Task<Guid?>> readSnapshotRevision)
    {
        var ct = TestContext.Current.CancellationToken;
        var store = open();
        var completion = new JobCompletion(Guid.NewGuid(), JobStatus.Failed, DateTimeOffset.UtcNow);
        await using (var lease = await store.TryAcquireRunWriterAsync(runId, ct))
        {
            Assert.NotNull(lease);
            await using var contender = await open().TryAcquireRunWriterAsync(runId, ct);
            Assert.Null(contender);
            await store.RecordOrchestratorInterruptionAsync(runId, ct);
            var interruption = (await open().ReadMetadataAsync(runId, ct)).InterruptedAt;
            Assert.NotNull(interruption);
            await store.CheckpointAsync(runId, ct);
            await store.RecordOrchestratorInterruptionAsync(runId, ct);
            Assert.Equal(interruption, (await open().ReadMetadataAsync(runId, ct)).InterruptedAt);
            await store.RecordResumptionAsync(runId, interruption.Value, ct);
            var job = await open().LoadJobAsync(runId, ct);
            Assert.Null(job.Metadata.InterruptedAt);
            Assert.False(job.Metadata.OrchestratorExecutionInterrupted);
            await store.WriteCompletionAsync(job, completion, null, ct);
            await store.WriteCurrentStateAsync(job,
                [new ActionCurrentState { ActionId = "act-0001", State = ActionState.Failed }],
                completion.Revision, ct);
        }

        var resumed = open();
        await using var writer = await resumed.TryAcquireRunWriterAsync(runId, ct);
        Assert.NotNull(writer);
        var pending = await resumed.LoadJobAsync(runId, ct);
        Assert.Equal(completion, pending.Metadata.PendingCompletion);
        Assert.Equal(completion.Revision, await readSnapshotRevision());
        await resumed.WriteCompletionAsync(pending, completion, new(1, 0), ct);
        var finished = await open().ReadMetadataAsync(runId, ct);
        Assert.Equal(JobStatus.Failed, finished.Status);
        Assert.Equal(completion.Revision, finished.CompletionRevision);
        Assert.Null(finished.PendingCompletion);
        Assert.DoesNotContain(await open().InspectActiveJobsAsync(ct), summary => summary.RunId == runId);
    }
}
