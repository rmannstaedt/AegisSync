using System.Text.Json;
using System.Diagnostics;

namespace AegisSync.Service.Tests;

// Exercises approved two-way work through the control API, durable Orchestrator state, and both endpoint spools.
public sealed class TwoWayServiceTests
{
    private const string DefinitionName = "two-way";
    private static readonly DateTimeOffset Stamp = new(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(CompareMode.Fast, 1, 1, 1)]
    [InlineData(CompareMode.Checksum, 2, 2, 2)]
    public async Task ScanEfficiency_TwoWayPreparationAndRootOnlySettlement(
        CompareMode mode, int unchangedWalks, int editedLeftWalks, int editedRightWalks)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        var recorder = new PreparationScanRecorder();
        await using var host = await StartMeasuredAsync(recorder);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pair = NewPair(roots.Root, "pair", mode);
        await SaveDefinitionAsync(host, DefinitionName, [pair], ct);
        await PutBothAsync(pair, "keep.txt", "same", ct);
        await PutBothAsync(pair, "nested/keep.txt", "same", ct);
        AssertCompleted(await RunAsync(host, client, pair, await PrepareAsync(client, pair, ct), ct));

        var checkpoint = recorder.Checkpoint();
        Assert.Empty((await PrepareAsync(client, pair, ct)).Actions);
        var unchanged = recorder.Since(checkpoint);
        AssertWalks(pair, unchanged, unchangedWalks, unchangedWalks);
        Assert.Equal(mode == CompareMode.Fast ? 0 : 4, SuccessfulHashes(unchanged).Length);

        await PutAsync(pair.LeftPath, "additional.txt", "added", ct);
        checkpoint = recorder.Checkpoint();
        var plan = await PrepareAsync(client, pair, ct);
        var edited = recorder.Since(checkpoint);
        AssertWalks(pair, edited, editedLeftWalks, editedRightWalks);
        var hashes = SuccessfulHashes(edited);
        Assert.Equal(mode == CompareMode.Fast ? 0 : 4, hashes.Length);
        Assert.DoesNotContain(hashes, hash => hash.Path == Path.Combine(pair.LeftPath, "additional.txt"));
        var action = Assert.Single(plan.Actions);
        Assert.Equal("CopyNew", action.Type);
        Assert.Equal("additional.txt", action.RelativePath);
        Assert.Equal("Left", action.ReviewedSourceSide);

        checkpoint = recorder.Checkpoint();
        var finished = await RunAsync(host, client, pair, plan, ct);
        AssertCompleted(finished);
        Assert.Equal("added", await File.ReadAllTextAsync(Path.Combine(pair.RightPath, "additional.txt"), ct));
        AssertWalks(pair, recorder.Since(checkpoint), 0, 0);
        var baselines = new FileTwoWayBaselineStore(host.JobsRoot);
        var durable = await new JsonSyncPlanReader().ReadAsync(plan.PlanPath, ct);
        var review = await baselines.ReadReviewAsync(durable.TwoWayReview!.SnapshotId, ct);
        var baseline = await baselines.ReadCurrentAsync(review.Metadata.Binding, ct);
        Assert.NotNull(baseline);
        Assert.Equal(finished.GetProperty("baselineGeneration").GetString(), baseline.Metadata.Id);
        Assert.Equal(review.Metadata.SelectionStartedAt, baseline.Metadata.SelectionStartedAt);
        var digest = Assert.Single(baseline.Left.Entries, file => file.RelativePath.Value == "additional.txt").Checksum;
        Assert.Equal(64, digest?.Length);
        Assert.Equal(digest, Assert.Single(baseline.Right.Entries, file => file.RelativePath.Value == "additional.txt").Checksum);
        foreach (var side in new[] { EndpointSide.Left, EndpointSide.Right })
        {
            var spool = host.EndpointJobRoots[ManagedEndpointRoles.ForSide(side).Value];
            var operation = TwoWayOperations.Scan(baseline.Metadata.SettlementRunId!, side, settling: true);
            var probe = await new JsonlManifestReader().ReadAsync(EndpointJobLayout.CompletedEndpointWorkManifestPath(
                spool, PreparationRootOperation.For(operation, 0).Value), ct);
            Assert.True(probe.Header.RootObservationOnly);
            Assert.Empty(probe.Entries);
        }
    }

    [Theory]
    [InlineData(SyncMode.OneWayLeftToRight, true, "extra")]
    [InlineData(SyncMode.OneWayRightToLeft, true, "extra")]
    [InlineData(SyncMode.OneWayLeftToRight, false, "extra")]
    [InlineData(SyncMode.OneWayLeftToRight, true, "")]
    public async Task ScanEfficiency_FastMirrorRemovesWithoutReadingContent(SyncMode mode, bool hasMatch, string content)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        var recorder = new PreparationScanRecorder();
        await using var host = await StartMeasuredAsync(recorder);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pair = NewPair(roots.Root, "pair", CompareMode.Fast, DeletePolicy.Delete, mode);
        await SaveDefinitionAsync(host, DefinitionName, [pair], ct);
        var receiverPath = mode == SyncMode.OneWayLeftToRight ? pair.RightPath : pair.LeftPath;
        if (hasMatch)
            await PutBothAsync(pair, "keep.txt", new string('k', 1000), ct);
        else
        {
            Directory.CreateDirectory(pair.LeftPath);
            Directory.CreateDirectory(pair.RightPath);
        }
        await PutAsync(receiverPath, "extra.txt", content, ct);

        var prepared = await client.PrepareRunAsync(new("Mirror scan", [ToRequest(pair)], DefinitionName, DefinitionName), ct);
        AssertWalks(pair, recorder.Since(0), 1, 1);
        var plan = Assert.Single(prepared.Plans);
        var action = Assert.Single(plan.Actions);
        Assert.Equal("Delete", action.Type);
        Assert.Equal("extra.txt", action.RelativePath);
        Assert.True(File.Exists(Path.Combine(receiverPath, "extra.txt")));
        var receiver = Assert.Single(prepared.Snapshot.Endpoints, endpoint => endpoint.Side == mode.DestinationSide().ToString());
        Assert.Equal((hasMatch ? 2L : 1L, (hasMatch ? 1000L : 0L) + content.Length),
            (receiver.MetadataFilesScanned, receiver.MetadataBytesScanned));
        Assert.Equal((0L, 0L), (receiver.ContentFilesHashed, receiver.ContentBytesHashed));
        Assert.Equal((0L, 0L), (prepared.Snapshot.ContentFilesHashed, prepared.Snapshot.ContentBytesHashed));
        AssertCompleted(await RunAsync(host, client, pair, plan, ct));
        Assert.False(File.Exists(Path.Combine(receiverPath, "extra.txt")));
        Assert.Empty(SuccessfulHashes(recorder.Since(0)));
    }

    [Theory]
    [InlineData(CompareMode.Fast, SyncMode.TwoWay)]
    [InlineData(CompareMode.Checksum, SyncMode.TwoWay)]
    [InlineData(CompareMode.Fast, SyncMode.OneWayLeftToRight)]
    [InlineData(CompareMode.Checksum, SyncMode.OneWayLeftToRight)]
    [InlineData(CompareMode.Checksum, SyncMode.OneWayRightToLeft)]
    public async Task RemovalChecksMetadataWithoutRehashingAfterReview(CompareMode comparison, SyncMode mode)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        var recorder = new PreparationScanRecorder();
        await using var host = await StartMeasuredAsync(recorder);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pair = NewPair(roots.Root, "pair", comparison, DeletePolicies.ForSavedPair(mode), mode);
        await SaveDefinitionAsync(host, DefinitionName, [pair], ct);
        const string file = "obsolete.txt";
        await PutBothAsync(pair, file, "old!", ct);
        AssertCompleted(await RunAsync(host, client, pair, await PrepareAsync(client, pair, ct), ct));
        var receiver = mode == SyncMode.TwoWay ? pair.RightPath : pair.LeftPath;
        File.Delete(Path.Combine(mode == SyncMode.TwoWay ? pair.LeftPath : pair.RightPath, file));
        var checkpoint = recorder.Checkpoint();
        var plan = await PrepareAsync(client, pair, ct);
        if (mode == SyncMode.OneWayLeftToRight)
            plan = await client.ChangeReviewDirectionsAsync(new(plan.PlanPath, [], plan.PlanRevision,
                [new(file, false, nameof(TwoWayChoice.RightToLeft))]), ct);
        Assert.Equal("Delete", Assert.Single(plan.Actions).Type);
        Assert.DoesNotContain(recorder.Since(checkpoint), observation => observation.Kind.Contains("hash"));

        // The approved path still matches the reviewed size and timestamp, even though its bytes differ.
        await PutAsync(receiver, file, "edit", ct);
        checkpoint = recorder.Checkpoint();
        var result = await RunAsync(host, client, pair, plan, ct);
        AssertCompleted(result);
        Assert.False(File.Exists(Path.Combine(receiver, file)));
        Assert.DoesNotContain(recorder.Since(checkpoint), observation => observation.Kind.Contains("hash"));
        var removal = Assert.Single(result.GetProperty("actions").EnumerateArray());
        Assert.Null(removal.GetProperty("actualChecksum").GetString());
        Assert.NotNull(removal.GetProperty("mirrorHoldingPath").GetString());
        if (mode != SyncMode.OneWayRightToLeft)
            Assert.NotNull(result.GetProperty("baselineGeneration").GetString());
        Assert.Empty((await PrepareAsync(client, pair, ct)).Actions);
    }

    [Fact]
    public async Task DeepAfterFastHashesOnlySameSizeCounterpartsAndStagesNewOrResizedCopies()
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        var recorder = new PreparationScanRecorder();
        await using var host = await StartMeasuredAsync(recorder);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var fast = NewPair(roots.Root, "pair", CompareMode.Fast);
        var deep = NewPair(roots.Root, "pair");
        await SaveDefinitionAsync(host, DefinitionName, [fast], ct);
        foreach (var name in new[] { "same", "resized", "removed", "conflict" })
            await PutBothAsync(fast, name, "original", ct);
        AssertCompleted(await RunAsync(host, client, fast, await PrepareAsync(client, fast, ct), ct));

        await PutAsync(deep.LeftPath, "resized", "longer version", ct);
        await PutAsync(deep.RightPath, "added", "new", ct);
        File.Delete(Path.Combine(deep.LeftPath, "removed"));
        File.Delete(Path.Combine(deep.RightPath, "conflict"));
        File.SetLastWriteTimeUtc(Path.Combine(deep.LeftPath, "conflict"), Stamp.AddMinutes(-1).UtcDateTime);
        var checkpoint = recorder.Checkpoint();
        var plan = await PrepareAsync(client, deep, ct);
        var hashed = SuccessfulHashes(recorder.Since(checkpoint));
        Assert.Equal(2, hashed.Length);
        Assert.All(hashed, proof => Assert.Equal("same", Path.GetFileName(proof.Path)));
        var rows = plan.Actions.ToDictionary(action => action.RelativePath);
        Assert.Equal("Delete", rows["removed"].Type);
        Assert.True(rows["conflict"].NeedsResolution);
        Assert.Equal("CopyOverwrite", rows["resized"].Type);
        Assert.Equal("Left", rows["resized"].ReviewedSourceSide);
        Assert.Equal("CopyNew", rows["added"].Type);
        Assert.Equal("Right", rows["added"].ReviewedSourceSide);

        var revised = await client.ChangeReviewDirectionsAsync(new(plan.PlanPath, [], plan.PlanRevision,
            [new("conflict", false, nameof(TwoWayChoice.LeftToRight))]), ct);
        Assert.Equal(2, SuccessfulHashes(recorder.Since(checkpoint)).Length);
        var result = await RunAsync(host, client, deep, revised, ct);
        AssertCompleted(result);
        var copies = result.GetProperty("actions").EnumerateArray()
            .Where(item => item.GetProperty("type").GetString() is "CopyNew" or "CopyOverwrite").ToArray();
        Assert.Equal(3, copies.Length);
        Assert.All(copies, item =>
        {
            var actual = item.GetProperty("actualChecksum").GetString();
            Assert.Equal(64, actual?.Length);
            Assert.Equal(item.GetProperty("expectedChecksum").GetString(), actual);
        });
        Assert.Equal("longer version", await File.ReadAllTextAsync(Path.Combine(deep.RightPath, "resized"), ct));
        Assert.Empty((await PrepareAsync(client, deep, ct)).Actions);
    }

    [Fact]
    public async Task ScanEfficiency_FastMirrorRefreshAndReversalReadNoContent()
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        var recorder = new PreparationScanRecorder();
        await using var host = await StartMeasuredAsync(recorder);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pair = NewPair(roots.Root, "pair", CompareMode.Fast, DeletePolicy.Delete, SyncMode.OneWayLeftToRight);
        await SaveDefinitionAsync(host, DefinitionName, [pair], ct);
        await PutBothAsync(pair, "keep.txt", "same", ct);
        await PutAsync(pair.LeftPath, "overwrite.txt", "new source", ct);
        await PutAsync(pair.RightPath, "overwrite.txt", "old source", ct);
        File.SetLastWriteTimeUtc(Path.Combine(pair.RightPath, "overwrite.txt"), Stamp.AddMinutes(-1).UtcDateTime);
        await PutAsync(pair.RightPath, "extra.txt", "extra", ct);

        var request = new RunPreparationRequestDto("Mirror scan", [ToRequest(pair)], DefinitionName, DefinitionName);
        var initial = await client.PrepareRunAsync(request, ct);
        AssertWalks(pair, recorder.Since(0), 1, 1);
        Assert.Equal("CopyOverwrite", Assert.Single(Assert.Single(initial.Plans).Actions,
            action => action.RelativePath == "overwrite.txt").Type);

        var checkpoint = recorder.Checkpoint();
        var refreshed = await client.PrepareRunAsync(request, ct);
        var plan = Assert.Single(refreshed.Plans);
        Assert.NotEqual(initial.Snapshot.RunId, refreshed.Snapshot.RunId);
        Assert.Equal((0L, 0L), (refreshed.Snapshot.ContentFilesHashed, refreshed.Snapshot.ContentBytesHashed));
        AssertWalks(pair, recorder.Since(checkpoint), 1, 1);
        Assert.Empty(SuccessfulHashes(recorder.Since(checkpoint)));

        checkpoint = recorder.Checkpoint();
        var revised = await client.ChangeReviewDirectionsAsync(new(plan.PlanPath, [], plan.PlanRevision,
            [new("overwrite.txt", false, nameof(TwoWayChoice.RightToLeft))]), ct);
        Assert.Equal("Right", Assert.Single(revised.Actions, action => action.RelativePath == "overwrite.txt").ReviewedSourceSide);
        var reviewWork = recorder.Since(checkpoint);
        AssertWalks(pair, reviewWork, 0, 0);
        Assert.Empty(SuccessfulHashes(reviewWork));
    }

    [Theory]
    [InlineData(SyncMode.OneWayLeftToRight)]
    [InlineData(SyncMode.OneWayRightToLeft)]
    [InlineData(SyncMode.TwoWay)]
    public async Task FastReviewKeepsTimestampRowsWhenSelectingAnUnrelatedDeletion(SyncMode mode)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        var recorder = new PreparationScanRecorder();
        await using var host = await StartMeasuredAsync(recorder);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pair = NewPair(roots.Root, "pair", CompareMode.Fast,
            mode == SyncMode.TwoWay ? DeletePolicy.Ignore : DeletePolicy.Delete, mode);
        await SaveDefinitionAsync(host, DefinitionName, [pair], ct);
        await PutBothAsync(pair, "times.txt", "same", ct);
        File.SetLastWriteTimeUtc(Path.Combine(pair.RightPath, "times.txt"), Stamp.AddHours(-1).UtcDateTime);
        await PutAsync(pair.LeftPath, "album/track.flac", "left only", ct);

        var initial = await PrepareAsync(client, pair, ct);
        Assert.Contains(initial.Actions, item => item.RelativePath == "times.txt");
        var changed = await client.ChangeReviewDirectionsAsync(new(initial.PlanPath, [], initial.PlanRevision,
            [new("album", true, nameof(TwoWayChoice.RightToLeft))]), ct);
        Assert.Equal("Delete", Assert.Single(changed.Actions, row => row.RelativePath == "album/track.flac").Type);
        Assert.Contains(changed.Actions, item => item.RelativePath == "times.txt");
        var resolved = await client.ChangeReviewDirectionsAsync(new(changed.PlanPath, [], changed.PlanRevision,
            [new("times.txt", false, nameof(TwoWayChoice.LeftToRight))]), ct);
        Assert.Equal("CopyOverwrite", Assert.Single(resolved.Actions, row => row.RelativePath == "times.txt").Type);
        AssertWalks(pair, recorder.Since(0), 1, 1);
        Assert.Empty(SuccessfulHashes(recorder.Since(0)));
        var refresh = await client.PrepareRunAsync(new("Refresh",
            [ToRequest(pair) with { DirectionChoices = mode == SyncMode.TwoWay ? null : [] }],
            DefinitionName, DefinitionName, new Dictionary<string, PlanApprovalRequestDto>
            {
                [pair.Id] = new(resolved.PlanPath, [], resolved.PlanRevision)
            }), ct);
        var retained = Assert.Single(refresh.Plans);
        Assert.Equal("Fast", retained.CompareMode);
        Assert.Equal("Left", Assert.Single(retained.Actions, row => row.RelativePath == "times.txt").ReviewedSourceSide);
        Assert.Equal("Delete", Assert.Single(retained.Actions, row => row.RelativePath == "album/track.flac").Type);
        Assert.Equal((0L, 0L), (refresh.Snapshot.ContentFilesHashed, refresh.Snapshot.ContentBytesHashed));
        AssertWalks(pair, recorder.Since(0), 2, 2);
        Assert.DoesNotContain(recorder.Since(0), item => item.Endpoint is null);
        var result = await RunAsync(host, client, pair, retained, ct);
        AssertCompleted(result);
        var overwrite = Assert.Single(result.GetProperty("actions").EnumerateArray(),
            item => item.GetProperty("type").GetString() == "CopyOverwrite");
        var actual = overwrite.GetProperty("actualChecksum").GetString();
        Assert.Equal(64, actual?.Length);
        Assert.Equal(actual, overwrite.GetProperty("expectedChecksum").GetString());
        Assert.Equal(Stamp.UtcDateTime, File.GetLastWriteTimeUtc(Path.Combine(pair.RightPath, "times.txt")));
        Assert.False(File.Exists(Path.Combine(pair.LeftPath, "album", "track.flac")));
        Assert.DoesNotContain(SuccessfulHashes(recorder.Since(0)), proof =>
            Path.GetFileName(proof.Path) is "times.txt" or "track.flac");

        var spool = Path.Combine(host.EndpointJobRoots[ManagedEndpointRoles.RightId], EndpointJobLayout.CompletedDir);
        var workPath = Assert.Single(Directory.GetFiles(spool, "*-tw-left-copy-destination.endpoint-work.json", SearchOption.AllDirectories));
        var signed = await new JsonEndpointWorkArtifactStore().ReadRequestAsync(workPath, ct);
        var item = Assert.Single(signed.Items!);
        Assert.True(item.MatchDestinationByMetadata);
        Assert.Null(item.ExpectedDestinationChecksum);
        Assert.Null(item.ExpectedChecksum);
        Assert.NotEmpty(item.SourceProofPath!);
        var trust = new HmacEndpointWorkTrustService("test-orchestrator", ManagedEndpointRoles.RightId, "test-key", "fixture-shared-secret");
        Assert.True(trust.Validate(signed).IsAuthorized);
        Assert.False(trust.Validate(signed with { Items = [item with { MatchDestinationByMetadata = false }] }).IsAuthorized);
    }

    [Theory]
    [InlineData(SyncMode.OneWayLeftToRight)]
    [InlineData(SyncMode.OneWayRightToLeft)]
    [InlineData(SyncMode.TwoWay)]
    public async Task FastOverwritePreservesOldFileOnStagedChecksumMismatch(SyncMode mode)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        var recorder = new PreparationScanRecorder();
        var store = EndpointArtifactProbe.CreateStore(out var probe);
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true,
            orchestrationClock: new SystemClock(), endpointHash: recorder, usePerEndpointStagingRoots: true,
            endpointReader: recorder.Reader, artifacts: store);
        var observations = new List<bool>();
        EndpointWorkItemState? settled = null;
        probe.ObserveMismatch = async (state, written) =>
        {
            if (written && settled is not null)
                return;
            if (!written && settled is null)
                return;
            var job = await host.JobStore.LoadJobAsync(state.RunId, ct);
            await host.Reconciliation.ReconcileAsync(job, host.EndpointJobRoots.Values.ToArray(), ct);
            var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, ct);
            observations.Add(ActionStates.IsTerminal(states.Single().State));
            settled = state;
        };
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pair = NewPair(roots.Root, "pair", CompareMode.Fast,
            mode == SyncMode.TwoWay ? DeletePolicy.Ignore : DeletePolicy.Delete, mode);
        await SaveDefinitionAsync(host, DefinitionName, [pair], ct);
        await PutAsync(pair.LeftPath, "item.txt", "left", ct);
        await PutAsync(pair.RightPath, "item.txt", "rght", ct);
        File.SetLastWriteTimeUtc(Path.Combine(pair.RightPath, "item.txt"), Stamp.AddMinutes(1).UtcDateTime);
        var plan = await PrepareAsync(client, pair, ct);
        if (mode == SyncMode.TwoWay)
            plan = await client.ChangeReviewDirectionsAsync(new(plan.PlanPath, [], plan.PlanRevision,
                [new("item.txt", false, nameof(TwoWayChoice.RightToLeft))]), ct);
        Assert.DoesNotContain(recorder.Since(0), item => item.Endpoint is null);
        recorder.SimulateReceiverMismatch = true;
        var report = await RunAsync(host, client, pair, plan, ct);
        Assert.Equal("Failed", report.GetProperty("terminalStatus").GetString());
        var failure = Assert.Single(report.GetProperty("actions").EnumerateArray());
        Assert.Equal("DestinationVerificationFailed", failure.GetProperty("finalState").GetString());
        Assert.Equal([false, false], observations);
        Assert.NotNull(settled);
        var retained = failure.GetProperty("failedPayloadPath").GetString();
        Assert.Equal(settled.FailedPayloadPath, retained);
        Assert.NotNull(retained);
        Assert.Equal(mode == SyncMode.OneWayLeftToRight ? "left" : "rght", await File.ReadAllTextAsync(retained, ct));
        var job = await host.JobStore.LoadJobAsync(settled.RunId, ct);
        var events = await job.EventLog.ReadAllAsync(ct).ToListAsync(ct);
        Assert.Equal(retained, Assert.Single(events, e => e.ToState == ActionState.DestinationVerificationFailed)
            .Details!["failedPayloadPath"]);
        Assert.Contains(retained, await File.ReadAllTextAsync(Path.Combine(job.JobFolder, "reports", "report.md"), ct));
        var result = await store.ReadResultAsync(EndpointJobLayout.FailedEndpointWorkFailurePath(
            host.EndpointJobRoots[settled.EndpointId.Value], settled.OperationId.Value), ct);
        Assert.Equal(retained, Assert.Single(result.Items!).FailedPayloadPath);
        Assert.Equal("left", await File.ReadAllTextAsync(Path.Combine(pair.LeftPath, "item.txt"), ct));
        Assert.Equal("rght", await File.ReadAllTextAsync(Path.Combine(pair.RightPath, "item.txt"), ct));
        Assert.Empty(Directory.GetFiles(host.JobsRoot, "current.json", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(SyncMode.OneWayLeftToRight)]
    [InlineData(SyncMode.OneWayRightToLeft)]
    [InlineData(SyncMode.TwoWay)]
    public async Task FastOverwriteUsesMetadataHistoryAndRejectsLateTargetChanges(SyncMode mode)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        var recorder = new PreparationScanRecorder();
        await using var host = await StartMeasuredAsync(recorder);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pair = NewPair(roots.Root, "pair", CompareMode.Fast,
            mode == SyncMode.TwoWay ? DeletePolicy.Ignore : DeletePolicy.Delete, mode);
        await SaveDefinitionAsync(host, DefinitionName, [pair], ct);
        var source = mode == SyncMode.OneWayRightToLeft ? pair.RightPath : pair.LeftPath;
        var receiver = source == pair.LeftPath ? pair.RightPath : pair.LeftPath;
        Directory.CreateDirectory(receiver);
        await PutAsync(source, "shared.txt", "same", ct);
        var initial = await PrepareAsync(client, pair, ct);
        if (mode == SyncMode.TwoWay)
            initial = await client.ChangeReviewDirectionsAsync(new(initial.PlanPath, [], initial.PlanRevision,
                [new("shared.txt", false, nameof(TwoWayChoice.LeftToRight))]), ct);
        AssertCompleted(await RunAsync(host, client, pair, initial, ct));

        var checkpoint = recorder.Checkpoint();
        var target = Path.Combine(receiver, "shared.txt");
        File.SetLastWriteTimeUtc(target, Stamp.AddMinutes(1).UtcDateTime);
        var proposal = await PrepareAsync(client, pair, ct);
        Assert.Equal("CopyOverwrite", Assert.Single(proposal.Actions).Type);
        var automatic = await client.ChangeReviewDirectionsAsync(new(proposal.PlanPath, [], proposal.PlanRevision,
            [new("shared.txt", false, nameof(TwoWayChoice.TwoWay))]), ct);
        Assert.Equal(receiver == pair.LeftPath ? "Left" : "Right", Assert.Single(automatic.Actions).ReviewedSourceSide);
        Assert.DoesNotContain(recorder.Since(checkpoint), item => item.Endpoint is null);

        // Check the unconverted one-way plan too. The target changed after the operator saw it.
        var oldTarget = mode == SyncMode.TwoWay ? Path.Combine(source, "shared.txt") : target;
        await File.WriteAllTextAsync(oldTarget, "late", ct);
        File.SetLastWriteTimeUtc(oldTarget, Stamp.AddMinutes(2).UtcDateTime);
        var report = await RunAsync(host, client, pair, proposal, ct);
        Assert.Equal("Failed", report.GetProperty("terminalStatus").GetString());
        Assert.Equal("late", await File.ReadAllTextAsync(oldTarget, ct));
        Assert.DoesNotContain(SuccessfulHashes(recorder.Since(checkpoint)),
            read => Path.GetFileName(read.Path) == "shared.txt");
    }

    [Theory]
    [InlineData("add")]
    [InlineData("remove")]
    [InlineData("modify")]
    public async Task ScanEfficiency_RejectsDriftBetweenInventories(string change)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        var recorder = new PreparationScanRecorder();
        await using var host = await StartMeasuredAsync(recorder);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pair = NewPair(roots.Root, "pair", CompareMode.Checksum);
        await SaveDefinitionAsync(host, DefinitionName, [pair], ct);
        await PutBothAsync(pair, "keep.txt", "same", ct);
        var leftPasses = 0;
        recorder.BeforeTraversal = (endpoint, root) =>
        {
            if (endpoint != "firebird" || Interlocked.Increment(ref leftPasses) != 2)
                return;
            var path = Path.Combine(root, "keep.txt");
            switch (change)
            {
                case "add": File.WriteAllText(Path.Combine(root, "new.txt"), "added"); break;
                case "remove": File.Delete(path); break;
                case "modify": File.WriteAllText(path, "changed size"); break;
            }
        };
        var result = await client.PrepareRunAsync(new("Drift fixture", [ToRequest(pair)], DefinitionName, DefinitionName), ct);
        Assert.Empty(result.Plans);
        var failed = Assert.Single(result.PairResults);
        Assert.Equal("SkippedFailed", failed.Status);
        Assert.Contains("inventory changed", failed.FailureMessage, StringComparison.OrdinalIgnoreCase);
        AssertWalks(pair, recorder.Since(0), 2, 2);
        Assert.Equal("same", await File.ReadAllTextAsync(Path.Combine(pair.RightPath, "keep.txt"), ct));
    }

    [Fact]
    public async Task ScanEfficiency_RecorderCountsBothOuterTraversalEntryPoints()
    {
        using var roots = new TempDirectory();
        var ct = TestContext.Current.CancellationToken;
        await PutAsync(roots.Root, "nested/keep.txt", "same", ct);
        var recorder = new PreparationScanRecorder();
        var reader = recorder.Reader("firebird");
        await foreach (var entry in reader.EnumerateTreeAsync(roots.Root, ct))
            Assert.False(entry.IsError);
        var first = Assert.Single(recorder.Since(0));
        Assert.Equal("tree", first.Kind);
        await foreach (var entry in reader.EnumerateAsync(roots.Root, ct))
            Assert.False(entry.IsError);
        Assert.Collection(recorder.Since(0), walk => Assert.True(walk.Completed),
            walk => Assert.Equal("files", walk.Kind));
    }

    [Fact]
    public async Task ScanEfficiency_LargerMirrorTiming()
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        var recorder = new PreparationScanRecorder();
        await using var host = await StartMeasuredAsync(recorder);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pair = NewPair(roots.Root, "timing", CompareMode.Fast, DeletePolicy.Delete, SyncMode.OneWayLeftToRight);
        await SaveDefinitionAsync(host, DefinitionName, [pair], ct);
        var content = new string('a', 1024);
        for (var index = 0; index < 512; index++)
            await PutBothAsync(pair, $"dir-{index / 32}/file-{index}.txt", content, ct);
        await PutAsync(pair.RightPath, "extra.txt", "extra", ct);

        foreach (var condition in new[] { "first preparation after fixture creation", "immediate warm repeat" })
        {
            var checkpoint = recorder.Checkpoint();
            var elapsed = Stopwatch.StartNew();
            var prepared = await client.PrepareRunAsync(new("Mirror timing", [ToRequest(pair)], DefinitionName, DefinitionName), ct);
            elapsed.Stop();
            Assert.Equal("extra.txt", Assert.Single(Assert.Single(prepared.Plans).Actions).RelativePath);
            AssertWalks(pair, recorder.Since(checkpoint), 1, 1);
            TestContext.Current.TestOutputHelper?.WriteLine($"{condition}: {elapsed.Elapsed.TotalMilliseconds:F0} ms");
        }
    }

    private static Task<OrchestratorHttpHostFixture> StartMeasuredAsync(PreparationScanRecorder recorder) =>
        OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true, orchestrationClock: new SystemClock(),
            endpointHash: recorder, usePerEndpointStagingRoots: true, endpointReader: recorder.Reader);

    private static PreparationScanRecorder.Observation[] SuccessfulHashes(PreparationScanRecorder.Observation[] observations) =>
        observations.Where(entry => entry.Digest is not null).ToArray();

    private static void AssertWalks(FolderPair pair, PreparationScanRecorder.Observation[] observations, int left, int right)
    {
        var walks = observations.Where(entry => entry.Endpoint is not null).ToArray();
        Assert.All(walks, walk =>
        {
            Assert.True(walk.Completed);
            Assert.False(walk.Cancelled);
            Assert.Equal(walk.Endpoint == "firebird" ? pair.LeftPath : pair.RightPath, walk.Path);
        });
        Assert.Equal(left, walks.Count(walk => walk.Endpoint == "firebird"));
        Assert.Equal(right, walks.Count(walk => walk.Endpoint == "aegis"));
    }

    [Theory]
    [InlineData(false, "same")]
    [InlineData(false, "changed")]
    [InlineData(false, "expired")]
    [InlineData(true, "same")]
    [InlineData(true, "changed")]
    [InlineData(true, "expired")]
    public async Task LockedDefinitionReleasesGateAndRetainsAdmissionIdentity(bool dispatch, string resolution)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        using var profiles = new LockingProfiles();
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pauseAtRelease = !dispatch && resolution == "same";
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true,
            orchestrationClock: new SystemClock(), usePerEndpointStagingRoots: true, profiles: profiles,
            wrapSetupGate: gate => new ObservedSetupGate(gate, async () =>
            {
                if (pauseAtRelease && profiles.Blocked.Task.IsCompleted && released.TrySetResult())
                    await resume.Task.WaitAsync(TimeSpan.FromSeconds(8), ct);
            }));
        var clock = new AdmissionClock();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress, timeProvider: clock);
        var pair = dispatch ? NewPair(roots.Root, "pair")
            : NewPair(roots.Root, "pair", CompareMode.Fast, DeletePolicy.Delete, SyncMode.OneWayLeftToRight);
        await SaveDefinitionAsync(host, DefinitionName, [pair], ct);
        await PutBothAsync(pair, "keep.txt", "same", ct);
        await PutAsync(pair.LeftPath, "new.txt", "new", ct);
        var other = NewPair(roots.Root, "second", CompareMode.Fast, DeletePolicy.Delete, SyncMode.OneWayLeftToRight);
        await SaveDefinitionAsync(host, "second", [other], ct);
        await PutBothAsync(other, "keep.txt", "same", ct);
        var alternate = await PrepareAsync(client, other, ct, "second");
        var prepared = await PrepareAsync(client, pair, ct);
        if (dispatch)
            prepared = await client.SavePlanApprovalsAsync(new(prepared.PlanPath, [], prepared.PlanRevision,
                [new("new.txt", false, nameof(TwoWayChoice.LeftToRight))]), ct);
        var dto = new SubmitDto(prepared.PlanPath, false, DefinitionName, "Locked job", pair.Id,
            prepared.PlanRevision, RequestId: Guid.NewGuid());
        if (resolution == "expired" || pauseAtRelease)
        {
            var settings = await client.GetConfigurationAsync(ct);
            await client.UpdateConfigurationAsync(settings with { Waits = new(JobRecordMinutes: pauseAtRelease ? 3 : 0) }, ct);
        }
        // Each two-way admission round reads the pair and the combined scope.
        // Lock at the first subsequent dispatch read, or the Mirror approval read.
        profiles.Arm(dispatch ? 5 : 1);
        var attempt = client.SubmitAsync(dto, ct);
        var admitted = dispatch ? await attempt : null;
        await profiles.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        if (pauseAtRelease)
        {
            await released.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            try
            {
                Assert.Contains(TimeSpan.FromSeconds(210), clock.Timers);
                var contender = new SubmitDto(alternate.PlanPath, false, "second", "Second", other.Id,
                    alternate.PlanRevision, RequestId: Guid.NewGuid());
                var blocked = await Assert.ThrowsAsync<HttpRequestException>(() => client.SubmitAsync(contender, ct));
                Assert.Equal(System.Net.HttpStatusCode.Conflict, blocked.StatusCode);
                Assert.Contains("job-active", blocked.Message);
                var group = new SubmitGroupDto([new(alternate.PlanPath, other.Id, "Second",
                    JobDefinitionName: "second", PlanRevision: alternate.PlanRevision)], Guid.NewGuid());
                await Assert.ThrowsAsync<HttpRequestException>(() => client.SubmitGroupAsync(group, ct));
                Assert.Equal(3, clock.Timers.Count(due => due == TimeSpan.FromSeconds(210)));
                Assert.Contains(TimeSpan.FromSeconds(150), clock.Timers);
                using var cancelled = new CancellationTokenSource();
                cancelled.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SubmitAsync(contender, cancelled.Token));
            }
            finally { resume.TrySetResult(); }
        }
        if (resolution != "expired")
        {
            await profiles.Retried.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            if (!dispatch)
                Assert.False(attempt.IsCompleted);
            await client.ListJobsAsync(ct).WaitAsync(TimeSpan.FromSeconds(3), ct);
            var busy = await Assert.ThrowsAsync<HttpRequestException>(() =>
                client.ListProfilesAsync(ct).WaitAsync(TimeSpan.FromSeconds(3), ct));
            Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, busy.StatusCode);
            var competing = await Assert.ThrowsAsync<HttpRequestException>(() =>
                client.SubmitAsync(new SubmitDto(alternate.PlanPath, false, "second", "Second", other.Id,
                    alternate.PlanRevision, RequestId: Guid.NewGuid()), ct).WaitAsync(TimeSpan.FromSeconds(3), ct));
            Assert.Equal(System.Net.HttpStatusCode.Conflict, competing.StatusCode);
            await using (await host.SetupGate.EnterAsync(ct))
            {
                profiles.Dispose();
                if (resolution == "changed")
                    await SaveDefinitionAsync(host, DefinitionName,
                        [NewPair(roots.Root, pair.Id, syncMode: SyncMode.OneWayRightToLeft)], ct);
            }
        }
        if (!dispatch && resolution != "same")
        {
            var failure = await Assert.ThrowsAsync<HttpRequestException>(() => attempt);
            if (resolution == "changed")
                Assert.Contains("mirror-definition-changed", failure.Message);
            else
                Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, failure.StatusCode);
            Assert.Empty(await host.JobStore.ListJobsAsync(ct));
            return;
        }

        admitted ??= await attempt;
        Assert.Equal(admitted.RunId, (await client.SubmitAsync(dto, ct)).RunId);
        if (resolution != "same")
        {
            var folder = Path.Combine(host.SubmitFolder, "failed-submissions", admitted.RunId);
            while (!Directory.Exists(folder))
                await Task.Delay(25, ct);
            var reason = await File.ReadAllTextAsync(Path.Combine(folder, "failure.json"), ct);
            Assert.Contains(resolution == "expired" ? "Admission blocked by a file lock" : "saved job or folder pair changed", reason);
            Assert.Empty(await host.JobStore.ListJobsAsync(ct));
            Assert.False(File.Exists(Path.Combine(pair.RightPath, "new.txt")));
            // The live queue reader can still have the directory open immediately
            // after publication. Only retry this test's archival move on Windows contention.
            var archived = Path.Combine(host.ScratchFolder, "archived-lock-failure");
            for (var attemptNumber = 0; ; attemptNumber++)
            {
                try { Directory.Move(folder, archived); break; }
                catch (IOException ex) when (attemptNumber < 40 && (ex.HResult & 0xffff) is 5 or 32 or 33)
                {
                    await Task.Delay(50, ct);
                }
            }
            var restarted = new FileSystemJobGroupStore(host.JobsRoot, new SystemClock());
            var recorded = Assert.IsType<SubmissionFailure>(await restarted.ReadFailureAsync(admitted.RunId, ct));
            var status = Assert.IsType<JobStatusDto>(await client.GetJobAsync(admitted.RunId, ct));
            Assert.Equal(JobStatus.Failed, status.Status);
            Assert.Equal(recorded.Message, status.SubmissionFailure);
            Assert.Equal(admitted, await client.SubmitAsync(dto, ct));
            return;
        }
        while (!(await host.JobStore.ListJobsAsync(ct)).Any(job => JobStatuses.IsTerminal(job.Status)))
            await Task.Delay(25, ct);
        var only = Assert.Single(await host.JobStore.ListJobsAsync(ct));
        Assert.Equal(admitted.RunId, only.RunId);
        Assert.Equal(JobStatus.Completed, only.Status);
        Assert.Equal("new", await File.ReadAllTextAsync(Path.Combine(pair.RightPath, "new.txt"), ct));
    }

    [Theory]
    [InlineData(true, "profile")]
    [InlineData(false, "profile")]
    [InlineData(true, "plan")]
    [InlineData(false, "plan")]
    [InlineData(false, "staged")]
    [InlineData(false, "stalled")]
    public async Task SequentialMirrorLocksRenewOnlyThePendingGroupRequest(bool cancel, string source)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        using var profiles = new LockingProfiles();
        var plans = new ObservedAdmissionPlans();
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true,
            usePerEndpointStagingRoots: true, profiles: profiles, admissionPlans: plans);
        var clock = new AdmissionClock();
        using var prepare = new HttpOrchestratorControlClient(host.BaseAddress, timeProvider: clock);
        var children = new List<SubmitGroupPlanDto>();
        foreach (var name in new[] { "alpha", "beta" })
        {
            var pair = NewPair(roots.Root, name, CompareMode.Fast, DeletePolicy.Delete, SyncMode.OneWayLeftToRight);
            await SaveDefinitionAsync(host, name, [pair], ct);
            await PutBothAsync(pair, "keep.txt", "same", ct);
            await PutAsync(pair.LeftPath, "item.txt", "new", ct);
            var plan = await PrepareAsync(prepare, pair, ct, name);
            children.Add(new(plan.PlanPath, name, name, JobDefinitionName: name, PlanRevision: plan.PlanRevision));
        }
        var config = await prepare.GetConfigurationAsync(ct);
        await prepare.UpdateConfigurationAsync(config with { Waits = new(JobRecordMinutes: 3) }, ct);
        var submit = prepare;
        var group = new SubmitGroupDto(children, Guid.NewGuid());
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (source == "stalled")
        {
            await using var gate = await host.SetupGate.EnterAsync(ct);
            var unresponsive = submit.SubmitGroupAsync(group, ct);
            await plans.FirstRead.Task.WaitAsync(ct);
            while (!clock.Timers.Contains(TimeSpan.FromSeconds(210)))
                await Task.Delay(10, ct);
            clock.Expire(TimeSpan.FromSeconds(210));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => unresponsive.WaitAsync(TimeSpan.FromSeconds(5), ct));
            Assert.Equal(1, clock.Timers.Count(due => due == TimeSpan.FromSeconds(210)));
            Assert.Empty(await prepare.ListJobGroupsAsync(ct));
            return;
        }
        var reviewed = source == "plan";
        plans.Second = children[1].PlanPath;
        string PathFor(int index)
        {
            if (reviewed) return children[index].PlanPath;
            if (source == "profile") return Path.Combine(host.ProfilesFolder, children[index].JobDefinitionName + ".profile.json");
            var path = new FileSubmitQueue(host.SubmitFolder).ApprovedPlanPath(GroupedRunId.Create(group.RequestId, index));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(children[index].PlanPath, path);
            return path;
        }
        using var alpha = File.Open(PathFor(0), FileMode.Open, FileAccess.Read, FileShare.None);
        using var beta = File.Open(PathFor(1), FileMode.Open, FileAccess.Read, FileShare.None);
        var request = submit.SubmitGroupAsync(group, caller.Token);
        if (source == "staged")
        {
            while (!host.Admission.IsRetryingAdmission(group.RequestId, group: true))
                await Task.Delay(10, ct);
        }
        else
            await (reviewed ? plans.Retried : profiles.Retried).Task.WaitAsync(ct);
        Assert.True(host.Admission.IsRetryingAdmission(group.RequestId, group: true));
        Assert.False(host.Admission.IsRetryingAdmission(Guid.NewGuid(), group: true));
        Assert.False(host.Admission.IsRetryingAdmission(group.RequestId, group: false));
        alpha.Dispose();
        if (source == "staged")
        {
            while (!File.Exists(new FileSubmitQueue(host.SubmitFolder)
                .SubmitPath(GroupedRunId.Create(group.RequestId, 0), groupChild: true)))
                await Task.Delay(10, ct);
        }
        else
            await (reviewed ? plans.SecondLocked : profiles.SecondLocked).Task.WaitAsync(ct);
        clock.Expire(TimeSpan.FromSeconds(210));
        while (!request.IsCompleted && clock.Timers.Count(due => due == TimeSpan.FromSeconds(210)) < 2)
            await Task.Delay(20, ct);
        Assert.False(request.IsCompleted);
        if (cancel)
        {
            await caller.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
            while (host.Admission.IsRetryingAdmission(group.RequestId, group: true))
                await Task.Delay(20, ct);
            Assert.Empty(await prepare.ListJobGroupsAsync(ct));
        }
        beta.Dispose();
        var receipt = cancel ? await prepare.SubmitGroupAsync(group, ct) : await request;
        Assert.Equal(2, receipt.Children.Count);
        Assert.Equal(receipt.GroupId, Assert.Single(await prepare.ListJobGroupsAsync(ct)).GroupId);
        var recovered = await prepare.SubmitGroupAsync(group, ct);
        Assert.Equal(receipt.Children.ToArray(), recovered.Children.ToArray());
        Assert.False(host.Admission.IsRetryingAdmission(group.RequestId, group: true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportHeaderWaitHonorsTheControlTimeout(bool deep)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        server.Start();
        var clock = new AdmissionClock();
        using var client = new HttpOrchestratorControlClient($"http://{server.LocalEndpoint}", timeProvider: clock);
        var read = deep ? client.DownloadDeepVerificationMarkdownAsync("id", Stream.Null, ct)
            : client.DownloadRunMarkdownAsync("id", Stream.Null, ct);
        using var stalled = await server.AcceptTcpClientAsync(ct);
        clock.Expire(TimeSpan.FromSeconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(3), ct));
        Assert.False(ct.IsCancellationRequested);
    }

    private sealed class ObservedAdmissionPlans : IAdmissionPlanReader
    {
        private int _busy;
        public string? Second { get; set; }
        public TaskCompletionSource FirstRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Retried { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondLocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<SyncPlan> ReadForAdmissionAsync(string path, CancellationToken ct)
        {
            FirstRead.TrySetResult();
            try { return await new JsonSyncPlanReader().ReadForAdmissionAsync(path, ct); }
            catch (FileBusyException)
            {
                if (Second == path) SecondLocked.TrySetResult();
                if (Interlocked.Increment(ref _busy) > 1) Retried.TrySetResult();
                throw;
            }
        }
    }

    private sealed class AdmissionClock : TimeProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<TimeSpan> Timers { get; } = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<TimeSpan, Action> _expire = new();

        public void Expire(TimeSpan due) => _expire[due]();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _expire[dueTime] = () => callback(state);
            Timers.Enqueue(dueTime);
            return TimeProvider.System.CreateTimer(callback, state, dueTime, period);
        }
    }

    // Hold the original attempt immediately after releasing its lease. A competing
    // request must already see its owner before any retry or delay can run.
    private sealed class ObservedSetupGate(ISetupWorkGate inner, Func<Task> released) : ISetupWorkGate
    {
        public Task<Guid> ReadRevisionAsync(CancellationToken ct) => inner.ReadRevisionAsync(ct);
        public Task AdvanceRevisionAsync(CancellationToken ct) => inner.AdvanceRevisionAsync(ct);
        public async Task<IAsyncDisposable> EnterAsync(CancellationToken ct = default) =>
            new Lease(await inner.EnterAsync(ct), released);

        private sealed class Lease(IAsyncDisposable innerLease, Func<Task> after) : IAsyncDisposable
        {
            public async ValueTask DisposeAsync()
            {
                await innerLease.DisposeAsync();
                await after();
            }
        }
    }

    private sealed class LockingProfiles : IProfileRepository, IDisposable
    {
        private readonly JsonProfileRepository _inner = new();
        private int _remaining;
        private FileStream? _file;
        public TaskCompletionSource Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Retried { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondLocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Arm(int read) => Volatile.Write(ref _remaining, read);
        public void Dispose() => Interlocked.Exchange(ref _file, null)?.Dispose();
        public Task WriteAsync(SyncProfile profile, string path, CancellationToken ct = default) =>
            _inner.WriteAsync(profile, path, ct);

        public async Task<SyncProfile> ReadAsync(string path, CancellationToken ct = default)
        {
            if (Interlocked.Decrement(ref _remaining) == 0)
                _file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            try { return await _inner.ReadAsync(path, ct); }
            catch (IOException)
            {
                if (Path.GetFileName(path) == "beta.profile.json")
                    SecondLocked.TrySetResult();
                if (!Blocked.TrySetResult())
                    Retried.TrySetResult();
                throw;
            }
        }
    }

    [Theory]
    [InlineData(SyncMode.OneWayLeftToRight)]
    [InlineData(SyncMode.TwoWay)]
    public async Task LegacyFlagCannotDisableAListedPairAndReviewSkipIsLimitedToOneRun(SyncMode mode)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        await using var host = await StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var first = NewPair(roots.Root, "first", syncMode: mode);
        var second = NewPair(roots.Root, "second", syncMode: mode);
        await SaveDefinitionAsync(host, DefinitionName, [first, second], ct);
        var path = Path.Combine(host.ProfilesFolder, DefinitionName + ".profile.json");
        var legacy = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path, ct))!;
        legacy["folderPairs"]![1]!["isEnabled"] = false;
        var original = legacy.ToJsonString();
        await File.WriteAllTextAsync(path, original, ct);
        foreach (var pair in new[] { first, second })
        {
            await PutBothAsync(pair, "keep.txt", "same", ct);
            await PutAsync(pair.LeftPath, "item.txt", "new", ct);
        }
        await PutAsync(second.LeftPath, "hidden/sub.txt", "subtree", ct);
        var request = new RunPreparationRequestDto("Test", [ToRequest(first), ToRequest(second) with { IsEnabled = false }],
            DefinitionName, DefinitionName);
        var loaded = Assert.IsType<ProfileDto>(await client.GetProfileAsync(DefinitionName, ct));
        Assert.Equal(2, loaded.FolderPairs.Count);
        Assert.Equal(original, await File.ReadAllTextAsync(path, ct));
        var incomplete = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.PrepareRunAsync(request with { FolderPairs = [ToRequest(first)] }, ct));
        Assert.Contains("folder-pair-scope-changed", incomplete.Message);
        var initial = await client.PrepareRunAsync(request, ct);
        Assert.Equal(2, initial.Plans.Count);
        var run = initial.Plans[0];
        var skip = initial.Plans[1];
        Assert.Contains(skip.Actions, row => row.RelativePath == "hidden/sub.txt");
        if (mode == SyncMode.TwoWay)
        {
            run = await client.SavePlanApprovalsAsync(new(run.PlanPath, [], run.PlanRevision,
                [new("item.txt", false, nameof(TwoWayChoice.LeftToRight))]), ct);
            // Resolve the initial two-way conflicts before exercising the folder-wide Skip.
            skip = await client.SavePlanApprovalsAsync(new(skip.PlanPath, [], skip.PlanRevision,
                [new("item.txt", false, nameof(TwoWayChoice.LeftToRight)),
                 new("hidden", true, nameof(TwoWayChoice.LeftToRight))]), ct);
            skip = await client.SavePlanApprovalsAsync(new(skip.PlanPath, [], skip.PlanRevision,
                [new(".", true, nameof(TwoWayChoice.Skip))]), ct);
        }
        else
            skip = await client.SavePlanApprovalsAsync(new(skip.PlanPath, skip.Actions.Select(row =>
                new PlanActionApprovalDto(row.ActionId, "Ignore")).ToArray(), skip.PlanRevision), ct);

        var submitted = await client.SubmitGroupAsync(new(
            [new(run.PlanPath, first.Id, first.DisplayName, JobDefinitionName: DefinitionName, PlanRevision: run.PlanRevision),
             new(skip.PlanPath, second.Id, second.DisplayName, JobDefinitionName: DefinitionName, PlanRevision: skip.PlanRevision)],
            Guid.NewGuid()), ct);
        Assert.Equal(2, submitted.Children.Count);
        while ((await host.JobStore.ListJobsAsync(ct)).Count(j => JobStatuses.IsTerminal(j.Status)) != 2)
            await Task.Delay(25, ct);
        Assert.All(await host.JobStore.ListJobsAsync(ct), job => Assert.Equal(JobStatus.Completed, job.Status));
        Assert.True(File.Exists(Path.Combine(first.RightPath, "item.txt")));
        Assert.False(File.Exists(Path.Combine(second.RightPath, "item.txt")));
        Assert.False(Directory.Exists(Path.Combine(second.RightPath, "hidden")));
        Assert.Equal(original, await File.ReadAllTextAsync(path, ct));
        var refreshed = await client.PrepareRunAsync(request, ct);
        Assert.Equal(2, refreshed.Plans.Count);
        Assert.Contains(refreshed.Plans[1].Actions, row => row.RelativePath == "item.txt");
        Assert.Equal(original, await File.ReadAllTextAsync(path, ct));

        var endpoints = new EndpointDefinitionDto[] { new("firebird", "LEFT-PC"), new("aegis", "RIGHT-PC") };
        var rename = await client.SaveProfileAsync(new(DefinitionName,
            loaded with { Name = "Renamed", Endpoints = endpoints }, loaded.Revision), ct);
        var renamed = Assert.IsType<ProfileDto>(await client.GetProfileAsync(DefinitionName, ct));
        Assert.Equal(loaded.Id, renamed.Id);
        Assert.Equal(rename.Revision, renamed.Revision);
        Assert.All(renamed.FolderPairs, pair => Assert.True(pair.IsEnabled));
        Assert.Equal(endpoints, renamed.Endpoints);
        Assert.Equal(2, (await client.PrepareRunAsync(request, ct)).Plans.Count);
        var duplicate = await client.SaveProfileAsync(new("copy", renamed with { Name = "Copy" }), ct);
        var copied = Assert.IsType<ProfileDto>(await client.GetProfileAsync("copy", ct));
        Assert.Equal(duplicate.DefinitionId, copied.Id);
        Assert.NotEqual(loaded.Id, copied.Id);
        Assert.Equal(endpoints, copied.Endpoints);
        Assert.Equal(renamed.FolderPairs.ToArray(), copied.FolderPairs.ToArray());
        var copyReview = await client.PrepareRunAsync(request with
            { JobDefinitionName = "copy", JobDefinitionId = copied.Id }, ct);
        Assert.Equal(2, copyReview.Plans.Count);
        Assert.Equal(renamed.Revision, (await client.GetProfileAsync(DefinitionName, ct))?.Revision);
    }

    [Fact]
    public async Task ScanEfficiency_AdmissionMeasuresProfileReadsAndRejectsAnEditAcrossTheGate() =>
        await MeasureAdmissionAsync(3, changeBetweenRounds: true);

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public Task ScanEfficiency_AdmissionMeasuresProfileReadsForAcceptedReviews(int pairCount) =>
        MeasureAdmissionAsync(pairCount, changeBetweenRounds: false);

    private static async Task MeasureAdmissionAsync(int pairCount, bool changeBetweenRounds)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        var profiles = new AdmissionProfileReads(pairCount + 1);
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true,
            orchestrationClock: new SystemClock(), usePerEndpointStagingRoots: true, profiles: profiles);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pairs = Enumerable.Range(0, pairCount).Select(index => NewPair(roots.Root, $"pair-{index}")).ToArray();
        foreach (var pair in pairs)
            await PutBothAsync(pair, "keep.txt", "same", ct);
        await SaveDefinitionAsync(host, DefinitionName, pairs, ct);
        var prepared = await client.PrepareRunAsync(new("Admission measurement", pairs.Select(ToRequest).ToArray(),
            DefinitionName, DefinitionName), ct);
        Assert.Equal(pairCount, prepared.Plans.Count);
        var request = new SubmitGroupDto(prepared.PairResults.Select(pair => new SubmitGroupPlanDto(pair.Plan!.PlanPath,
            pair.FolderPairId, pair.DisplayName, JobDefinitionName: DefinitionName, PlanRevision: pair.Plan.PlanRevision)).ToArray(),
            Guid.NewGuid());

        Task<SubmitGroupResultDto> submission;
        await using (await host.SetupGate.EnterAsync(ct))
        {
            profiles.MeasureCurrentFlow.Value = true;
            var desktop = Assert.Single(host.WizardTaskStore.Inspect(ct)).Review!.Desktop;
            submission = host.Admission.SubmitGroupAsync(request, ct, desktop);
            await profiles.FirstRoundRead.WaitAsync(ct);
            Assert.Equal(pairCount + 1, profiles.Paths.Count);
            Assert.False(submission.IsCompleted);
            if (changeBetweenRounds)
            {
                pairs[0] = NewPair(roots.Root, pairs[0].Id, syncMode: SyncMode.OneWayLeftToRight);
                await SaveDefinitionAsync(host, DefinitionName, pairs, ct);
            }
        }

        if (changeBetweenRounds)
        {
            var failure = await Assert.ThrowsAsync<JobAdmissionException>(() => submission);
            Assert.Equal("two-way-definition-changed", failure.Code);
            Assert.Equal(pairCount + 2, profiles.Paths.Count);
            Assert.Empty(Directory.GetFiles(host.SubmitFolder, "*.submit.json"));
        }
        else
        {
            var result = await submission;
            Assert.Equal(pairCount, result.Children.Count);
            Assert.Equal(2 * (pairCount + 1), profiles.Paths.Count);
        }
        var definitionCount = profiles.Paths.Distinct(StringComparer.OrdinalIgnoreCase).Count();
        Assert.Equal(1, definitionCount);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{pairCount} pairs, edit={changeBetweenRounds}: {profiles.Paths.Count} reads; {definitionCount} unique definition per validation round.");
    }

    private sealed class AdmissionProfileReads(int firstRoundReads) : IProfileRepository
    {
        private readonly JsonProfileRepository _inner = new();
        private readonly TaskCompletionSource _firstRoundRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public AsyncLocal<bool> MeasureCurrentFlow { get; } = new();
        public List<string> Paths { get; } = [];
        public Task FirstRoundRead => _firstRoundRead.Task;

        public async Task<SyncProfile> ReadAsync(string path, CancellationToken ct = default)
        {
            var profile = await _inner.ReadAsync(path, ct);
            if (MeasureCurrentFlow.Value)
            {
                Paths.Add(path);
                if (Paths.Count == firstRoundReads)
                    _firstRoundRead.TrySetResult();
            }
            return profile;
        }

        public Task WriteAsync(SyncProfile profile, string path, CancellationToken ct = default) =>
            _inner.WriteAsync(profile, path, ct);
    }

    [Fact]
    public async Task UnreadableTwoWayProgressKeepsBothRootsReservedUntilLastWriterFinishes()
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        var pair = NewPair(roots.Root, "active", CompareMode.Fast);
        await PutBothAsync(pair, "tracked.txt", "stable", ct);
        var store = EndpointArtifactProbe.CreateStore(out var probe);
        await using var host = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true,
            orchestrationClock: new SystemClock(), usePerEndpointStagingRoots: true, artifacts: store);
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        await SaveDefinitionAsync(host, DefinitionName, [pair], ct);
        var initial = await RunAsync(host, client, pair, await PrepareAsync(client, pair, ct), ct);
        AssertCompleted(initial);
        var generation = initial.GetProperty("baselineGeneration").GetString()!;
        var pointer = Assert.Single(Directory.GetFiles(host.JobsRoot, "current.json", SearchOption.AllDirectories));
        await PutAsync(pair.LeftPath, "from-left.txt", "left", ct);
        await PutAsync(pair.RightPath, "from-right.txt", "right", ct);
        var plan = await PrepareAsync(client, pair, ct);
        Assert.Equal(2, plan.Actions.Count);
        var unavailable = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        probe.BeforeProgressRead = path =>
        {
            if (File.Exists(path) && unavailable.TrySetResult())
                throw new IOException("The first progress sample is temporarily inaccessible.");
        };
        SubmitResultDto submission;
        using (File.Open(Path.Combine(pair.RightPath, "from-right.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            submission = await SubmitAsync(client, pair, plan, ct);
            await unavailable.Task.WaitAsync(ct);
            while (!File.Exists(Path.Combine(pair.RightPath, "from-left.txt")))
                await Task.Delay(25, ct);
            Assert.False(File.Exists(Path.Combine(pair.LeftPath, "from-right.txt")));
            var rejection = await Assert.ThrowsAsync<HttpRequestException>(() => SubmitAsync(client, pair, plan, ct));
            Assert.Equal(System.Net.HttpStatusCode.Conflict, rejection.StatusCode);
            Assert.Equal(submission.RunId, Assert.Single(await host.JobStore.InspectActiveJobsAsync(ct)).RunId);
            Assert.Contains(generation, await File.ReadAllTextAsync(pointer, ct));
        }
        JobMetadata metadata;
        while (!JobStatuses.IsTerminal((metadata = await host.JobStore.ReadMetadataAsync(submission.RunId, ct)).Status))
            await Task.Delay(35, ct);
        Assert.Equal(JobStatus.Completed, metadata.Status);
        Assert.Equal("right", await File.ReadAllTextAsync(Path.Combine(pair.LeftPath, "from-right.txt"), ct));
        Assert.Equal("left", await File.ReadAllTextAsync(Path.Combine(pair.RightPath, "from-left.txt"), ct));
        Assert.DoesNotContain(generation, await File.ReadAllTextAsync(pointer, ct));
    }

    [Fact]
    public async Task OneRunVerifiesBothDirectionsAndRejectsAStaleBaseline()
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        await using var host = await StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pair = await SavePairAsync(host, roots.Root, ct);
        await PutBothAsync(pair, "left-edit.txt", "old!", ct);
        await PutBothAsync(pair, "right-edit.txt", "old!", ct);

        var baseline = await PrepareAsync(client, pair, ct);
        Assert.True(baseline.IsInitialTwoWayComparison);
        Assert.Empty(baseline.Actions);
        var first = await RunAsync(host, client, pair, baseline, ct);
        Assert.Equal("Completed", first.GetProperty("terminalStatus").GetString());
        var earlier = first.GetProperty("baselineGeneration").GetString();
        Assert.False(string.IsNullOrEmpty(earlier));

        await PutAsync(pair.LeftPath, "left-edit.txt", "left", ct);
        await PutAsync(pair.RightPath, "right-edit.txt", "rght", ct);
        var plan = await PrepareAsync(client, pair, ct);
        Assert.False(plan.IsInitialTwoWayComparison);
        Assert.Equal("Left", Assert.Single(plan.Actions, action => action.RelativePath == "left-edit.txt").ReviewedSourceSide);
        Assert.Equal("Right", Assert.Single(plan.Actions, action => action.RelativePath == "right-edit.txt").ReviewedSourceSide);
        var result = await RunAsync(host, client, pair, plan, ct);
        AssertCompleted(result);
        Assert.NotEqual(earlier, result.GetProperty("baselineGeneration").GetString());
        Assert.Equal(2, result.GetProperty("summary").GetProperty("finalized").GetInt32());
        Assert.Equal("left", await File.ReadAllTextAsync(Path.Combine(pair.RightPath, "left-edit.txt"), ct));
        Assert.Equal("rght", await File.ReadAllTextAsync(Path.Combine(pair.LeftPath, "right-edit.txt"), ct));

        var stale = await Assert.ThrowsAsync<HttpRequestException>(() => SubmitAsync(client, pair, plan, ct));
        Assert.Contains("two-way-review-stale", stale.Message);
        Assert.Empty((await PrepareAsync(client, pair, ct)).Actions);
    }

    [Fact]
    public async Task FastRunOfChecksumProfile_DeepComparisonRequiresAChoiceForAnInvisibleEdit()
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        await using var host = await StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var saved = await SavePairAsync(host, roots.Root, ct);
        await PutBothAsync(saved, "notes.txt", "draft", ct);
        var left = Path.Combine(saved.LeftPath, "notes.txt");
        var right = Path.Combine(saved.RightPath, "notes.txt");
        var timestamp = File.GetLastWriteTimeUtc(left);
        File.SetLastWriteTimeUtc(right, timestamp);

        var fast = NewPair(roots.Root, saved.Id, CompareMode.Fast);
        var initial = await PrepareAsync(client, fast, ct);
        Assert.Empty(initial.Actions);
        var report = await RunAsync(host, client, fast, initial, ct);
        AssertCompleted(report);
        Assert.Equal("Fast", report.GetProperty("compareMode").GetString());

        await File.WriteAllTextAsync(right, "edits", ct);
        File.SetLastWriteTimeUtc(right, timestamp);
        Assert.Empty((await PrepareAsync(client, fast, ct)).Actions);
        var deep = await PrepareAsync(client, saved, ct);
        Assert.True(deep.IsInitialTwoWayComparison);
        Assert.True(Assert.Single(deep.Actions).NeedsResolution);
        Assert.Equal("draft", await File.ReadAllTextAsync(left, ct));
        Assert.Equal("edits", await File.ReadAllTextAsync(right, ct));
    }

    [Fact]
    public async Task DeepCompareOfALegacyFastJobWithADormantMirrorSettingCapturesANewChecksumBaseline()
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        await using var host = await StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pair = NewPair(roots.Root, "fast", CompareMode.Fast, DeletePolicy.Delete);
        await SaveDefinitionAsync(host, DefinitionName, [pair], ct);
        await PutAsync(pair.LeftPath, "only-left.txt", "fast", ct);
        Directory.CreateDirectory(pair.RightPath);

        var initial = await PrepareAsync(client, pair, ct);
        Assert.True(Assert.Single(initial.Actions).NeedsResolution);
        var approved = await client.SavePlanApprovalsAsync(new(initial.PlanPath, [], initial.PlanRevision,
            [new("only-left.txt", false, nameof(TwoWayChoice.LeftToRight))]), ct);
        var fast = await RunAsync(host, client, pair, approved, ct);
        AssertCompleted(fast);
        Assert.Equal("Fast", fast.GetProperty("compareMode").GetString());
        Assert.Equal("fast", await File.ReadAllTextAsync(Path.Combine(pair.RightPath, "only-left.txt"), ct));

        var prepared = await client.PrepareRunAsync(new("Two-way integration",
            [ToRequest(pair) with { CompareMode = "Checksum" }], DefinitionName, DefinitionName), ct);
        var deep = Assert.Single(prepared.Plans);
        Assert.True(deep.IsInitialTwoWayComparison);
        Assert.Empty(deep.Actions);
        var settled = await RunAsync(host, client, pair, deep, ct);
        AssertCompleted(settled);
        var generation = settled.GetProperty("baselineGeneration").GetString()!;
        var directory = Assert.Single(Directory.GetDirectories(host.JobsRoot, generation, SearchOption.AllDirectories),
            path => Path.GetFileName(Path.GetDirectoryName(path)) == "generations");
        var manifest = await new JsonlManifestReader().ReadAsync(Path.Combine(directory, "right.jsonl"), ct);
        Assert.Equal(64, Assert.Single(manifest.Entries).Checksum!.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RootRemovalCanRestoreOneFileThenRemoveAndRecreateTheConfiguredRoot(bool swapBeforeSettlement)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        PublicationInterruptingStore? fault = null;
        await using var host = await StartAsync(store => fault = new(store));
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pair = await SavePairAsync(host, roots.Root, ct);
        await PutBothAsync(pair, "sub/restore.txt", "keep", ct);
        await PutBothAsync(pair, "sub/remove.txt", "gone", ct);
        var first = await RunAsync(host, client, pair, await PrepareAsync(client, pair, ct), ct);
        Assert.Equal("Completed", first.GetProperty("terminalStatus").GetString());

        Directory.Delete(pair.LeftPath, recursive: true);
        var missing = await PrepareAsync(client, pair, ct);
        Assert.Contains(missing.Actions, action => action.RelativePath == "." && action.Type == "RemoveEmptyDirectory");
        var restored = await client.SavePlanApprovalsAsync(new(missing.PlanPath, [], missing.PlanRevision,
            [new("sub/restore.txt", false, nameof(TwoWayChoice.RightToLeft))]), ct);
        Assert.DoesNotContain(restored.Actions, action => action.Type == "RemoveEmptyDirectory");
        Assert.Contains(restored.Actions, action => action.RelativePath == "." && action.Type == "CreateDirectory");
        Assert.Equal("sub/remove.txt", Assert.Single(restored.Actions, action => action.Type == "Delete").RelativePath);

        var result = await RunAsync(host, client, pair, restored, ct);
        AssertCompleted(result);
        Assert.True(File.Exists(Path.Combine(pair.LeftPath, "sub", "restore.txt")));
        Assert.True(File.Exists(Path.Combine(pair.RightPath, "sub", "restore.txt")));
        Assert.False(File.Exists(Path.Combine(pair.RightPath, "sub", "remove.txt")));
        var removal = Assert.Single(result.GetProperty("actions").EnumerateArray(), action => action.GetProperty("type").GetString() == "Delete");
        Assert.Matches("Recycle Bin|Permanently deleted", removal.GetProperty("message").GetString()!);

        Directory.Delete(pair.LeftPath, recursive: true);
        var all = await RunAsync(host, client, pair, await PrepareAsync(client, pair, ct), ct);
        AssertCompleted(all);
        Assert.False(Directory.Exists(pair.LeftPath));
        Assert.False(Directory.Exists(pair.RightPath));
        Assert.True(File.Exists(Path.Combine(host.ProfilesFolder, DefinitionName + ".profile.json")));

        Directory.CreateDirectory(pair.RightPath);
        var empty = await PrepareAsync(client, pair, ct);
        Assert.Equal("CreateDirectory", Assert.Single(empty.Actions).Type);
        var head = Assert.Single(Directory.GetFiles(host.JobsRoot, "current.json", SearchOption.AllDirectories));
        var previous = await File.ReadAllTextAsync(head, ct);
        if (swapBeforeSettlement)
            fault!.BeforeSettlement = () =>
            {
                Directory.Move(pair.LeftPath, pair.LeftPath + "-original");
                Directory.CreateDirectory(pair.LeftPath);
            };
        var recreated = await RunAsync(host, client, pair, empty, ct);
        if (swapBeforeSettlement)
        {
            Assert.Equal("Failed", recreated.GetProperty("terminalStatus").GetString());
            Assert.Equal(previous, await File.ReadAllTextAsync(head, ct));
            Assert.True(Directory.Exists(pair.LeftPath + "-original"));
            Assert.Empty(Directory.GetFileSystemEntries(pair.LeftPath));
            return;
        }
        AssertCompleted(recreated);
        Assert.Empty(Directory.GetFileSystemEntries(pair.LeftPath));
        Assert.Empty(Directory.GetFileSystemEntries(pair.RightPath));
    }

    public enum EditPoint { DuringReview, AfterCopy, BeforePublication }

    [Theory]
    [InlineData(CompareMode.Fast, EditPoint.DuringReview)]
    [InlineData(CompareMode.Fast, EditPoint.AfterCopy)]
    [InlineData(CompareMode.Fast, EditPoint.BeforePublication)]
    [InlineData(CompareMode.Checksum, EditPoint.DuringReview)]
    [InlineData(CompareMode.Checksum, EditPoint.AfterCopy)]
    [InlineData(CompareMode.Checksum, EditPoint.BeforePublication)]
    public async Task BaselinePreservesTheReviewedVersionOfAnUnrelatedFile(CompareMode mode, EditPoint when)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        PublicationInterruptingStore? store = null;
        await using var host = await StartAsync(real => store = new(real));
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pair = NewPair(roots.Root, "pair", mode);
        await SaveDefinitionAsync(host, DefinitionName, [pair], ct);
        await PutBothAsync(pair, "tracked.txt", "same", ct);
        AssertCompleted(await RunAsync(host, client, pair, await PrepareAsync(client, pair, ct), ct));
        await PutAsync(pair.LeftPath, "transfer.txt", "payload", ct);
        var started = DateTimeOffset.UtcNow;
        var plan = await PrepareAsync(client, pair, ct);
        Assert.Equal("transfer.txt", Assert.Single(plan.Actions).RelativePath);
        var prepared = await new JsonSyncPlanReader().ReadAsync(plan.PlanPath, ct);
        var baselines = new FileTwoWayBaselineStore(host.JobsRoot);
        var review = await baselines.ReadReviewAsync(prepared.TwoWayReview!.SnapshotId, ct);
        Assert.InRange(review.Metadata.SelectionStartedAt!.Value, started, review.Left.Header.ScannedAt);
        var survivor = Path.Combine(pair.RightPath, "tracked.txt");
        void Edit()
        {
            File.WriteAllText(survivor, "edit");
            // Only a checksum can distinguish the edit in the deep run.
            File.SetLastWriteTimeUtc(survivor, (mode == CompareMode.Fast ? Stamp.AddMinutes(1) : Stamp).UtcDateTime);
        }

        switch (when)
        {
            case EditPoint.DuringReview: Edit(); break;
            case EditPoint.AfterCopy: store!.BeforeSettlement = Edit; break;
            case EditPoint.BeforePublication: store!.BeforePublication = Edit; break;
        }

        var result = await RunAsync(host, client, pair, plan, ct);
        AssertCompleted(result);
        Assert.Equal("payload", await File.ReadAllTextAsync(Path.Combine(pair.RightPath, "transfer.txt"), ct));
        Assert.Equal("edit", await File.ReadAllTextAsync(survivor, ct));
        var baseline = await baselines.ReadCurrentAsync(review.Metadata.Binding, ct);
        Assert.NotNull(baseline);
        Assert.Equal(result.GetProperty("baselineGeneration").GetString(), baseline.Metadata.Id);
        Assert.Equal(review.Metadata.SelectionStartedAt, baseline.Metadata.SelectionStartedAt);
        Assert.Equal(Assert.Single(review.Right.Entries),
            Assert.Single(baseline.Right.Entries, entry => entry.RelativePath.Value == "tracked.txt"));
        var transferred = Assert.Single(review.Left.Entries, entry => entry.RelativePath.Value == "transfer.txt");
        Assert.Null(transferred.Checksum);
        var verified = Assert.Single(baseline.Right.Entries, entry => entry.RelativePath == transferred.RelativePath);
        Assert.Equal(64, verified.Checksum?.Length);
        Assert.Contains(verified, baseline.Left.Entries);
        foreach (var side in new[] { EndpointSide.Left, EndpointSide.Right })
        {
            var operation = TwoWayOperations.Scan(baseline.Metadata.SettlementRunId!, side, settling: true);
            var spool = host.EndpointJobRoots[ManagedEndpointRoles.ForSide(side).Value];
            var path = EndpointJobLayout.CompletedEndpointWorkManifestPath(spool, PreparationRootOperation.For(operation, 0).Value);
            var probe = await new JsonlManifestReader().ReadAsync(path, ct);
            Assert.True(probe.Header.RootObservationOnly);
            Assert.Empty(probe.Entries);
            Assert.Empty(probe.Directories);
        }

        // Deep can detect a same-metadata edit while it has a same-size counterpart.
        if (mode == CompareMode.Checksum)
        {
            var changed = Assert.Single((await PrepareAsync(client, pair, ct)).Actions);
            Assert.Equal("Right", changed.ReviewedSourceSide);
            Assert.Equal("CopyOverwrite", changed.Type);
            File.SetLastWriteTimeUtc(survivor, Stamp.AddMinutes(1).UtcDateTime);
        }
        // With the counterpart gone, a metadata change must still force a conflict in either mode.
        File.Delete(Path.Combine(pair.LeftPath, "tracked.txt"));
        var next = await PrepareAsync(client, pair, ct);
        Assert.False(next.IsInitialTwoWayComparison);
        Assert.True(Assert.Single(next.Actions, row => row.RelativePath == "tracked.txt").NeedsResolution);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DriftAfterReviewCannotAuthorizeADifferentWrite(bool rootReappears)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        await using var host = await StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pair = await SavePairAsync(host, roots.Root, ct);
        await PutBothAsync(pair, "tracked.txt", "old!", ct);
        var initial = await RunAsync(host, client, pair, await PrepareAsync(client, pair, ct), ct);
        var generation = initial.GetProperty("baselineGeneration").GetString();
        Assert.NotNull(generation);

        if (rootReappears)
            Directory.Delete(pair.LeftPath, recursive: true);
        else
            await PutAsync(pair.LeftPath, "tracked.txt", "edit", ct);
        var plan = await PrepareAsync(client, pair, ct);
        if (rootReappears)
            await PutAsync(pair.LeftPath, "new.txt", "keep", ct);
        else
            await PutAsync(pair.RightPath, "tracked.txt", "late", ct);

        var result = await RunAsync(host, client, pair, plan, ct);
        Assert.Equal("Failed", result.GetProperty("terminalStatus").GetString());
        var failedRun = result.GetProperty("runId").GetString()!;
        var queue = new FileSubmitQueue(host.SubmitFolder);
        while (queue.HasPendingSubmission(failedRun)) await Task.Delay(20, ct);
        Assert.False(queue.HasFailedSubmission(failedRun));
        Assert.Null(await new FileSystemJobGroupStore(host.JobsRoot, new SystemClock()).ReadFailureAsync(failedRun, ct));
        Assert.Null(result.GetProperty("baselineGeneration").GetString());
        var head = Assert.Single(Directory.GetFiles(host.JobsRoot, "current.json", SearchOption.AllDirectories));
        Assert.Contains(generation, await File.ReadAllTextAsync(head, ct));
        Assert.Equal(rootReappears ? "old!" : "late", await File.ReadAllTextAsync(Path.Combine(pair.RightPath, "tracked.txt"), ct));
    }

    [Fact]
    public async Task DispatchRechecksOneWayProofAfterQueueAdmission()
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        using var retained = new TempDirectory();
        var pair = NewPair(roots.Root, "queued", CompareMode.Fast, DeletePolicy.Delete, SyncMode.OneWayLeftToRight);
        var survivor = Path.Combine(pair.RightPath, "tracked");
        string first;
        await using (var worker = await OpenAsync(true))
        {
            using var client = new HttpOrchestratorControlClient(worker.BaseAddress);
            await SaveDefinitionAsync(worker, DefinitionName, [pair], ct);
            await PutAsync(pair.LeftPath, "tracked", "shared", ct);
            var report = await RunAsync(worker, client, pair, await PrepareAsync(client, pair, ct), ct);
            AssertCompleted(report);
            first = report.GetProperty("runId").GetString()!;
        }

        // Accept the request without running the queue worker. This puts the
        // change to its evidence strictly between admission and dispatch.
        File.Delete(Path.Combine(pair.LeftPath, "tracked"));
        string queued;
        await using (var control = await OpenAsync(false))
        {
            using var client = new HttpOrchestratorControlClient(control.BaseAddress);
            var plan = await PrepareAsync(client, pair, ct);
            var review = await client.ChangeReviewDirectionsAsync(new(plan.PlanPath, [], plan.PlanRevision,
                [new(".", true, nameof(TwoWayChoice.TwoWay))]), ct);
            Assert.Equal("Delete", Assert.Single(review.Actions).Type);
            queued = (await SubmitAsync(client, pair, review, ct)).RunId;
            var prior = await control.JobStore.LoadJobAsync(first, ct);
            var report = Assert.IsType<RunReport>(await control.JobStore.ReadPublishedReportAsync(prior, ct));
            var copy = Assert.Single(report.Actions);
            Assert.NotNull(copy.TransferProof);
            await control.JobStore.WriteReportAsync(prior, "report.json", report with
            {
                Actions = [copy with { TransferProof = null }]
            }, new JsonReportWriter(), ct);
        }

        await using var resumed = await OpenAsync(true);
        var groups = new FileSystemJobGroupStore(resumed.JobsRoot, new SystemClock());
        SubmissionFailure? failure;
        while ((failure = await groups.ReadFailureAsync(queued, ct)) is null)
        {
            Assert.DoesNotContain(await resumed.JobStore.ListJobsAsync(ct), job => job.RunId == queued);
            await Task.Delay(25, ct);
        }
        Assert.Contains("copy history changed", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Path.Combine(resumed.JobsRoot, queued)));
        Assert.Equal("shared", await File.ReadAllTextAsync(survivor, ct));

        Task<OrchestratorHttpHostFixture> OpenAsync(bool runQueue) =>
            OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true,
                orchestrationClock: runQueue ? new SystemClock() : null, usePerEndpointStagingRoots: true, retainedState: retained);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SettlementIntervalCannotHideALaterWriter(bool copied)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        await using var host = await StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pair = NewPair(roots.Root, "settled", CompareMode.Fast, DeletePolicy.Delete);
        await SaveDefinitionAsync(host, DefinitionName, [pair], ct);
        await PutBothAsync(pair, "unaffected", "same", ct);
        await PutAsync(pair.LeftPath, "tracked", "old", ct);
        if (!copied) await PutAsync(pair.RightPath, "tracked", "old", ct);
        var initial = await PrepareAsync(client, pair, ct);
        if (copied)
            initial = await client.ChangeReviewDirectionsAsync(new(initial.PlanPath, [], initial.PlanRevision,
                [new("tracked", false, nameof(TwoWayChoice.LeftToRight))]), ct);
        var settled = await RunAsync(host, client, pair, initial, ct);
        AssertCompleted(settled);
        Assert.Equal(copied ? 1 : 0, settled.GetProperty("summary").GetProperty("finalized").GetInt32());
        var job = await host.JobStore.LoadJobAsync(settled.GetProperty("runId").GetString()!, ct);

        var writer = NewPair(roots.Root, pair.Id, CompareMode.Fast, DeletePolicy.Delete, SyncMode.OneWayLeftToRight);
        await SaveDefinitionAsync(host, "intervening", [writer], ct);
        await PutAsync(pair.LeftPath, "tracked", "later write", ct);
        var write = await PrepareAsync(client, writer, ct, "intervening");
        AssertCompleted(await RunAsync(host, client, writer, write, ct, "intervening"));
        Assert.Equal("later write", await File.ReadAllTextAsync(Path.Combine(pair.RightPath, "tracked"), ct));
        File.Delete(Path.Combine(pair.LeftPath, "tracked"));
        File.Delete(Path.Combine(pair.LeftPath, "unaffected"));
        await PutAsync(pair.RightPath, "tracked", "old", ct);
        var intact = await PrepareAsync(client, pair, ct);
        Assert.True(intact.Actions.Single(row => row.RelativePath == "tracked").NeedsResolution);
        Assert.Equal("Delete", intact.Actions.Single(row => row.RelativePath == "unaffected").Type);

        var status = Path.Combine(job.JobFolder, "job.json");
        var saved = await File.ReadAllTextAsync(status, ct);
        var shifted = System.Text.Json.Nodes.JsonNode.Parse(saved)!;
        shifted["createdAt"] = DateTimeOffset.UtcNow.AddHours(1);
        shifted["lastUpdatedAt"] = DateTimeOffset.UtcNow.AddHours(2);
        await File.WriteAllTextAsync(status, shifted.ToJsonString(), ct);
        await CheckReviewAndRefreshAsync();
        var report = Path.Combine(job.JobFolder, "reports", "report.json");
        var original = await File.ReadAllTextAsync(report, ct);

        // A no-op settlement has no finalized row timestamps. Moving the report
        // inside the shifted interval must still disagree with the durable intent.
        var movedReport = System.Text.Json.Nodes.JsonNode.Parse(original)!;
        movedReport["generatedAt"] = DateTimeOffset.UtcNow.AddMinutes(90);
        await File.WriteAllTextAsync(report, movedReport.ToJsonString(), ct);
        AssertUnverified(await PrepareAsync(client, pair, ct));
        await File.WriteAllTextAsync(status, saved, ct);

        foreach (var field in new[] { "baselineGeneration", "generatedAt", "completionRevision", "actions" })
        {
            if (field == "actions" && !copied) continue;
            var damaged = System.Text.Json.Nodes.JsonNode.Parse(original)!.AsObject();
            if (field == "actions" && copied)
                damaged[field]![0]!["timestamp"] = job.Metadata.CreatedAt.AddMinutes(-2);
            else
                Assert.True(damaged.Remove(field));
            await File.WriteAllTextAsync(report, damaged.ToJsonString(), ct);
            AssertUnverified(await PrepareAsync(client, pair, ct));
        }
        if (copied)
        {
            foreach (var side in new[] { "left", "right" })
            {
                var damaged = System.Text.Json.Nodes.JsonNode.Parse(original)!;
                var row = damaged["actions"]![0]!;
                var observations = row["verifiedCopyRoots"] ??= System.Text.Json.JsonSerializer.SerializeToNode(
                    new VerifiedCopyRoots(new SystemFileSystem().ObserveSyncRoot(pair.LeftPath),
                        new SystemFileSystem().ObserveSyncRoot(pair.RightPath)), JsonSerializerOptions.Web);
                if (side == "left") Assert.True(observations!.AsObject().Remove(side));
                else observations![side] = null;
                await File.WriteAllTextAsync(report, damaged.ToJsonString(), ct);
                await CheckReviewAndRefreshAsync();
            }
        }
        await File.WriteAllTextAsync(report, original, ct);
        var repaired = await PrepareAsync(client, pair, ct);
        Assert.True(repaired.Actions.Single(row => row.RelativePath == "tracked").NeedsResolution);
        Assert.Equal("Delete", repaired.Actions.Single(row => row.RelativePath == "unaffected").Type);

        // A valid Review cannot outlive the evidence behind its proposed deletion.
        var approved = await client.ChangeReviewDirectionsAsync(new(repaired.PlanPath, [], repaired.PlanRevision,
            [new("tracked", false, nameof(TwoWayChoice.RightToLeft))]), ct);
        Assert.DoesNotContain(approved.Actions, row => row.NeedsResolution);
        await File.WriteAllTextAsync(report, movedReport.ToJsonString(), ct);
        var rejected = await Assert.ThrowsAsync<HttpRequestException>(() => SubmitAsync(client, pair, approved, ct));
        Assert.Contains("two-way-review-stale", rejected.Message);
        Assert.True(File.Exists(Path.Combine(pair.RightPath, "unaffected")));

        async Task CheckReviewAndRefreshAsync()
        {
            var fresh = await PrepareAsync(client, pair, ct);
            AssertUnverified(fresh);
            var refresh = await client.PrepareRunAsync(new("Two-way integration", [ToRequest(pair)], DefinitionName,
                DefinitionName, new Dictionary<string, PlanApprovalRequestDto>
                {
                    [pair.Id] = new(fresh.PlanPath, [], fresh.PlanRevision)
                }), ct);
            AssertUnverified(Assert.Single(refresh.Plans));
        }

        static void AssertUnverified(PlanResultDto review)
        {
            Assert.Equal(2, review.Actions.Count);
            Assert.All(review.Actions, row => Assert.True(row.NeedsResolution, row.RelativePath));
        }
    }

    [Theory]
    [InlineData("intact")]
    [InlineData("truncated")]
    [InlineData("missing-root")]
    [InlineData("malformed")]
    [InlineData("missing")]
    [InlineData("damaged-settlement")]
    [InlineData("tail")]
    public async Task PublishedBaselineNeedsMatchingCompletionEvidenceAfterRestart(string journal)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        using var retained = new TempDirectory();
        PublicationInterruptingStore? fault = null;
        FolderPair pair;
        string run;
        JobCompletion original;
        string pointer;
        string log;
        await using (var first = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true,
            orchestrationClock: new SystemClock(), usePerEndpointStagingRoots: true, retainedState: retained,
            wrapBaselineStore: store => fault = new(store)))
        {
            using var client = new HttpOrchestratorControlClient(first.BaseAddress);
            pair = NewPair(roots.Root, "published", CompareMode.Fast, DeletePolicy.Delete);
            await SaveDefinitionAsync(first, DefinitionName, [pair], ct);
            await PutBothAsync(pair, "tracked.txt", "old!", ct);
            AssertCompleted(await RunAsync(first, client, pair, await PrepareAsync(client, pair, ct), ct));
            await PutAsync(pair.LeftPath, "tracked.txt", "changed!", ct);
            var plan = await PrepareAsync(client, pair, ct);
            fault!.InterruptAfterPublish = true;
            run = (await SubmitAsync(client, pair, plan, ct)).RunId;
            await fault.PublicationAttempted.Task.WaitAsync(ct);
            original = Assert.IsType<JobCompletion>((await first.JobStore.ReadMetadataAsync(run, ct)).PendingCompletion);
            Assert.Equal(JobStatus.Completed, original.Status);
            pointer = Assert.Single(Directory.GetFiles(first.JobsRoot, "current.json", SearchOption.AllDirectories));
            Assert.Contains(original.BaselineGeneration!, await File.ReadAllTextAsync(pointer, ct));
            log = Path.Combine(first.JobsRoot, run, "action-events.jsonl");
        }

        Assert.True(File.Exists(log));
        if (journal is "truncated" or "missing-root")
            await File.WriteAllTextAsync(log, "", ct);
        if (journal == "malformed")
            await File.WriteAllTextAsync(log, "broken\ninvalid\n", ct);
        if (journal == "missing")
            File.Delete(log);
        if (journal == "tail")
            await File.AppendAllTextAsync(log, "{", ct);
        if (journal == "damaged-settlement")
        {
            var descriptor = Directory.GetFiles(retained.Root, "snapshot.json", SearchOption.AllDirectories)
                .Single(path => path.Contains(Path.Combine("settlements", original.BaselineGeneration!)));
            var document = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(descriptor, ct))!;
            document["metadata"]!["settlementRunId"] = "different-run";
            await File.WriteAllTextAsync(descriptor, document.ToJsonString(), ct);
        }
        var intact = journal == "intact";
        var expected = intact ? JobStatus.Completed : JobStatus.Unverified;
        await using (var recoveryHost = await OrchestratorHttpHostFixture.StartAsync(retainedState: retained))
        {
            var spools = EndpointJobRootMap.FromDictionary(recoveryHost.EndpointJobRoots);
            var clock = new AfterExpiry();
            var fs = new SystemFileSystem();
            var workspace = new WizardWorkspaceOptions(recoveryHost.JobsRoot, recoveryHost.ScratchFolder, spools);
            var noWork = new NoNewVerification();
            var verification = new TwoWayRunVerification(new FileTwoWayBaselineStore(recoveryHost.JobsRoot), noWork,
                new EndpointManifestImporter(new JsonlManifestReader(), new JsonlManifestWriter(), fs, workspace, clock), workspace, fs);
            var recovery = new OrchestratorJobRecoveryService(recoveryHost.JobStore, noWork,
                new OrchestratorJobReconciliationService(new JsonEndpointWorkArtifactStore(), clock, spools,
                    dispatches: InspectSpools(spools, clock)),
                clock, new ReportBuilder(clock), new MarkdownReportWriter(), new JsonReportWriter(),
                twoWayVerification: verification, operations: InspectSpools(spools, clock));
            var outcome = Assert.Single((await recovery.RecoverAsync("", recoveryHost.EndpointJobRoots.Values.ToArray(), ct)).Jobs);
            Assert.Equal(intact ? RecoveryOutcome.Completed : RecoveryOutcome.Unverified, outcome.Outcome);
            var metadata = await recoveryHost.JobStore.ReadMetadataAsync(run, ct);
            Assert.Equal(expected, metadata.Status);
            Assert.Null(metadata.PendingCompletion);
            Assert.Equal(intact, original.Revision == metadata.CompletionRevision);
            if (!intact)
                Assert.Equal(original, metadata.DisputedCompletion);
            using var returning = new HttpOrchestratorControlClient(recoveryHost.BaseAddress);
            var report = Assert.IsType<RunReport>(await returning.GetReportAsync(run, ct));
            Assert.Equal(metadata.CompletionRevision, report.CompletionRevision);
            Assert.Equal(expected, report.TerminalStatus);
            Assert.Equal(intact ? original.BaselineGeneration : null, report.BaselineGeneration);
            Assert.Equal(report.Summary, metadata.CompletionSummary);
            var job = await recoveryHost.JobStore.LoadJobAsync(run, ct);
            var markdown = await File.ReadAllTextAsync(Path.Combine(job.JobFolder, "reports", "report.md"), ct);
            Assert.Contains($"`{report.CompletionRevision}`", markdown);
            Assert.Contains($"Planned: {report.Summary.Planned}", markdown);
            Assert.Contains($"Finalized: {report.Summary.Finalized}", markdown);
            Assert.Contains($"Skipped: {report.Summary.Skipped}", markdown);
            Assert.Contains($"Failed: {report.Summary.Failed}", markdown);
            Assert.Contains($"Verification failed: {report.Summary.VerificationFailed}", markdown);
            using var state = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(job.JobFolder, "current-state.json"), ct));
            Assert.Equal(report.CompletionRevision, state.RootElement.GetProperty("completionRevision").GetGuid());
            Assert.Equal(report.Actions.Count, state.RootElement.GetProperty("actions").GetArrayLength());
            if (intact)
            {
                var store = new FileTwoWayBaselineStore(recoveryHost.JobsRoot);
                var staged = Assert.IsType<TwoWaySnapshot>(await store.FindSettlementAsync(original.BaselineGeneration!, ct));
                var current = Assert.IsType<TwoWaySnapshot>(await store.ReadCurrentAsync(staged.Metadata.Binding, ct));
                Assert.Equal(original.SnapshotRevision, staged.Metadata.SnapshotRevision);
                Assert.NotEmpty(original.EvidenceRevision!);
                Assert.Equal(original.EvidenceRevision, current.Metadata.SettlementEvidence);
                Assert.Equal(metadata.SettlementEvidence, current.Metadata.SettlementEvidence);
                Assert.Equal(report.CompletionRevision, current.Metadata.CompletionRevision);
                Assert.Equal(report.Summary, current.Metadata.CompletionSummary);
            }
            if (journal == "tail")
            {
                Assert.EndsWith("{", await File.ReadAllTextAsync(log, ct));
                var beforeRepair = await File.ReadAllBytesAsync(log, ct);
                File.Delete(Path.Combine(job.JobFolder, "progress.json"));
                Assert.Null(await recoveryHost.JobStore.ReadProgressAsync(run, ct));
                Assert.Equal(JobStatus.Unverified, (await returning.GetJobAsync(run, ct))?.Status);
                while (await recoveryHost.JobStore.ReadProgressAsync(run, ct) is null)
                    await Task.Delay(TimeSpan.FromMilliseconds(20), ct);
                Assert.Equal(beforeRepair, await File.ReadAllBytesAsync(log, ct));
            }
            if (journal == "missing")
                Assert.False(File.Exists(log));
            Assert.Contains(original.BaselineGeneration!, await File.ReadAllTextAsync(pointer, ct));
        }

        File.Delete(Path.Combine(pair.RightPath, "tracked.txt"));
        if (journal == "missing-root")
        {
            Directory.CreateDirectory(Path.Combine(pair.LeftPath, "empty"));
            Directory.Delete(pair.RightPath);
        }
        await using var reopened = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true,
            orchestrationClock: new SystemClock(), usePerEndpointStagingRoots: true, retainedState: retained);
        using var next = new HttpOrchestratorControlClient(reopened.BaseAddress);
        var fresh = await PrepareAsync(next, pair, ct);
        if (journal == "missing-root")
        {
            Assert.Equal([".", "empty", "tracked.txt"], fresh.Actions.Select(row => row.RelativePath).Order());
            Assert.All(fresh.Actions, row => Assert.True(row.NeedsResolution, row.RelativePath));
            var copy = await next.ChangeReviewDirectionsAsync(new(fresh.PlanPath, [], fresh.PlanRevision,
                [new("tracked.txt", false, nameof(TwoWayChoice.LeftToRight))]), ct);
            Assert.Equal("CreateDirectory", Assert.Single(copy.Actions, row => row.RelativePath == ".").Type);
            Assert.True(Assert.Single(copy.Actions, row => row.RelativePath == "empty").NeedsResolution);
        }
        var action = Assert.Single(fresh.Actions, row => row.RelativePath == "tracked.txt");
        if (journal != "missing-root")
            Assert.Single(fresh.Actions);
        Assert.Equal(!intact, action.NeedsResolution);
        if (intact)
            Assert.Equal("Delete", action.Type);
        Assert.Equal("changed!", await File.ReadAllTextAsync(Path.Combine(pair.LeftPath, "tracked.txt"), ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExpiredTwoWayRecoveryOnlyUsesExistingSettlement(bool saved)
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        using var retained = new TempDirectory();
        PublicationInterruptingStore? fault = null;
        string runId, prior;
        await using (var original = await OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true,
            orchestrationClock: new SystemClock(), usePerEndpointStagingRoots: true, retainedState: retained,
            wrapBaselineStore: store => fault = new(store)))
        {
            using var client = new HttpOrchestratorControlClient(original.BaseAddress);
            var pair = await SavePairAsync(original, roots.Root, ct);
            await PutBothAsync(pair, "tracked.txt", "old!", ct);
            var initial = await RunAsync(original, client, pair, await PrepareAsync(client, pair, ct), ct);
            prior = initial.GetProperty("baselineGeneration").GetString()!;
            await PutAsync(pair.LeftPath, "tracked.txt", "edit", ct);
            var plan = await PrepareAsync(client, pair, ct);
            fault!.InterruptSettlement = true;
            fault.SaveBeforeInterruption = saved;
            runId = (await SubmitAsync(client, pair, plan, ct)).RunId;
            await fault.PublicationAttempted.Task.WaitAsync(ct);
            Assert.Equal("edit", await File.ReadAllTextAsync(Path.Combine(pair.RightPath, "tracked.txt"), ct));
            Assert.Null((await original.JobStore.ReadMetadataAsync(runId, ct)).PendingCompletion);
        }

        await using var host = await OrchestratorHttpHostFixture.StartAsync(retainedState: retained);
        var spools = EndpointJobRootMap.FromDictionary(host.EndpointJobRoots);
        var clock = new AfterExpiry();
        var fs = new SystemFileSystem();
        var workspace = new WizardWorkspaceOptions(host.JobsRoot, host.ScratchFolder, spools);
        var noWork = new NoNewVerification();
        var verification = new TwoWayRunVerification(new FileTwoWayBaselineStore(host.JobsRoot), noWork,
            new EndpointManifestImporter(new JsonlManifestReader(), new JsonlManifestWriter(), fs, workspace, clock), workspace, fs);
        var recovery = new OrchestratorJobRecoveryService(host.JobStore, noWork,
            new OrchestratorJobReconciliationService(new JsonEndpointWorkArtifactStore(), clock, spools,
                dispatches: InspectSpools(spools, clock)),
            clock, new ReportBuilder(clock), new MarkdownReportWriter(), new JsonReportWriter(),
            twoWayVerification: verification, operations: InspectSpools(spools, clock));
        var recovered = Assert.Single((await recovery.RecoverAsync(string.Empty, host.EndpointJobRoots.Values.ToArray(), ct)).Jobs);
        Assert.Equal(saved ? RecoveryOutcome.Completed : RecoveryOutcome.ExecuteFailed, recovered.Outcome);
        var metadata = await host.JobStore.ReadMetadataAsync(runId, ct);
        Assert.Equal(saved ? JobStatus.Completed : JobStatus.Failed, metadata.Status);
        var head = Assert.Single(Directory.GetFiles(host.JobsRoot, "current.json", SearchOption.AllDirectories));
        Assert.Equal(!saved, (await File.ReadAllTextAsync(head, ct)).Contains(prior, StringComparison.Ordinal));
    }

    private sealed class AfterExpiry : IClock
    {
        public DateTimeOffset UtcNow { get; } = DateTimeOffset.UtcNow.AddDays(2);
    }

    private static FileEndpointExecutionWorkClient InspectSpools(EndpointJobRootMap spools, IClock clock) =>
        new(spools, new JsonEndpointWorkArtifactStore(),
            new HmacEndpointWorkTrustService("test-orchestrator", "firebird", "test-key", "fixture-shared-secret"),
            clock, OrchestratorIdentity.Parse("test-orchestrator"));

    [Fact]
    public async Task SettlementCannotPublishWhileTheEndpointStillOwnsItsProbe()
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        PublicationInterruptingStore? fault = null;
        await using var host = await StartAsync(store => fault = new(store));
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pair = await SavePairAsync(host, roots.Root, ct);
        await PutBothAsync(pair, "tracked.txt", "same", ct);
        var plan = await PrepareAsync(client, pair, ct);
        var held = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        fault!.AfterSave = async snapshot =>
        {
            var root = host.EndpointJobRoots["aegis"];
            var operation = TwoWayOperations.Scan(snapshot.Metadata.SettlementRunId!, EndpointSide.Right, settling: true);
            var id = PreparationRootOperation.For(operation, 0).Value;
            var name = EndpointJobLayout.EndpointWorkRequestFileName(id);
            var working = Path.Combine(EndpointJobLayout.Working(root), name);
            var completed = Path.Combine(root, EndpointJobLayout.CompletedDir, id, name);
            while (!File.Exists(completed))
                await Task.Delay(10, ct);
            File.Move(completed, working);
            held.SetResult(working);
        };
        var run = (await SubmitAsync(client, pair, plan, ct)).RunId;
        var claim = await held.Task.WaitAsync(ct);
        IAsyncDisposable? writer;
        while ((writer = await host.JobStore.TryAcquireRunWriterAsync(run, ct)) is null)
            await Task.Delay(10, ct);
        await using (writer)
        {
            var metadata = await host.JobStore.ReadMetadataAsync(run, ct);
            Assert.Null(metadata.PendingCompletion);
            Assert.Equal(JobStatus.Running, metadata.Status);
            Assert.Empty(Directory.GetFiles(host.JobsRoot, "current.json", SearchOption.AllDirectories));
            Assert.Single(await host.JobStore.InspectActiveJobsAsync(ct));
            File.Move(claim, claim + ".retired");
        }
        while (!JobStatuses.IsTerminal((await host.JobStore.ReadMetadataAsync(run, ct)).Status))
            await Task.Delay(20, ct);
        Assert.Equal(JobStatus.Completed, (await host.JobStore.ReadMetadataAsync(run, ct)).Status);
    }

    [Fact]
    public async Task RecoveryPublishesVerifiedGenerationWithoutReplayingWritesAndBlocksAnOverlappingRun()
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        PublicationInterruptingStore? fault = null;
        await using var host = await StartAsync(store => fault = new(store));
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var pair = await SavePairAsync(host, roots.Root, ct);
        await PutBothAsync(pair, "tracked.txt", "old!", ct);
        var initial = await RunAsync(host, client, pair, await PrepareAsync(client, pair, ct), ct);
        AssertCompleted(initial);
        var earlier = initial.GetProperty("baselineGeneration").GetString()!;

        await PutAsync(pair.LeftPath, "tracked.txt", "edit", ct);
        var plan = await PrepareAsync(client, pair, ct);
        fault!.StopPublication();
        const string copiedJob = "overlapping-copy";
        await SaveDefinitionAsync(host, copiedJob, [pair], ct);
        var overlapping = await PrepareAsync(client, pair, ct, copiedJob);
        overlapping = await client.ChangeReviewDirectionsAsync(new(overlapping.PlanPath, [], overlapping.PlanRevision,
            [new("tracked.txt", false, nameof(TwoWayChoice.LeftToRight))]), ct);
        var submitted = await SubmitAsync(client, pair, plan, ct);
        await fault.PublicationAttempted.Task.WaitAsync(ct);
        var metadata = await host.JobStore.ReadMetadataAsync(submitted.RunId, ct);
        var pending = Assert.IsType<JobCompletion>(metadata.PendingCompletion);
        Assert.Equal("edit", await File.ReadAllTextAsync(Path.Combine(pair.RightPath, "tracked.txt"), ct));
        Assert.Equal(JobStatus.Completed, pending.Status);
        Assert.NotEmpty(pending.BaselineGeneration!);
        var pointer = Assert.Single(Directory.GetFiles(host.JobsRoot, "current.json", SearchOption.AllDirectories));
        Assert.Contains(earlier, await File.ReadAllTextAsync(pointer, ct));

        var prepareBlocked = await Assert.ThrowsAsync<HttpRequestException>(() =>
            PrepareAsync(client, pair, ct, copiedJob));
        Assert.Contains("job-active", prepareBlocked.Message);
        var blocked = await Assert.ThrowsAsync<HttpRequestException>(() =>
            SubmitAsync(client, pair, overlapping, ct, copiedJob));
        Assert.Contains("job-active", blocked.Message);
        Assert.Equal(submitted.RunId, Assert.Single(await host.JobStore.InspectActiveJobsAsync(ct)).RunId);
        Assert.Contains(earlier, await File.ReadAllTextAsync(pointer, ct));

        var clock = new SystemClock();
        var fs = new SystemFileSystem();
        var spools = EndpointJobRootMap.FromDictionary(host.EndpointJobRoots);
        var workspace = new WizardWorkspaceOptions(host.JobsRoot, host.ScratchFolder, spools);
        var manifests = new JsonlManifestReader();
        var verification = new TwoWayRunVerification(new FileTwoWayBaselineStore(host.JobsRoot), new NoNewVerification(),
            new EndpointManifestImporter(manifests, new JsonlManifestWriter(), fs, workspace, clock), workspace, fs);
        // Even a previously staged baseline cannot substitute for a missing finalization checksum.
        var job = await host.JobStore.LoadJobAsync(submitted.RunId, ct);
        var report = await new ReportBuilder(clock).BuildAsync(job, ct);
        var incomplete = report with { Actions = [Assert.Single(report.Actions) with { ActualChecksum = null }] };
        var rejected = await Assert.ThrowsAsync<InvalidDataException>(() =>
            verification.StageVerifiedSettlementAsync(job, incomplete, ct));
        Assert.Contains("checksum proof", rejected.Message);
        var savedAction = Assert.Single(report.Actions);
        var receipt = Assert.IsType<TransferProof>(savedAction.TransferProof);
        foreach (var invalid in new[]
        {
            savedAction with { TransferProof = null },
            savedAction with { TransferProof = receipt with { ReceiverOperation = "another-operation" } },
            savedAction with { TransferProof = receipt with { Algorithm = "SHA-1" } },
            savedAction with { ExpectedChecksum = "abc", ActualChecksum = "abc" },
            savedAction with { ExpectedChecksum = new string('b', 64), ActualChecksum = new string('b', 64) }
        })
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                verification.StageVerifiedSettlementAsync(job, report with { Actions = [invalid] }, ct));
        Assert.Contains(earlier, await File.ReadAllTextAsync(pointer, ct));

        var recovery = new OrchestratorJobRecoveryService(host.JobStore, new NoNewVerification(),
            new OrchestratorJobReconciliationService(new JsonEndpointWorkArtifactStore(), clock, spools,
                dispatches: InspectSpools(spools, clock)),
            clock, new ReportBuilder(clock), new MarkdownReportWriter(), new JsonReportWriter(),
            twoWayVerification: verification, operations: InspectSpools(spools, clock));
        do
        {
            await recovery.RecoverAsync(string.Empty, host.EndpointJobRoots.Values.ToArray(), ct);
            metadata = await host.JobStore.ReadMetadataAsync(submitted.RunId, ct);
            if (metadata.Status != JobStatus.Completed)
                await Task.Delay(TimeSpan.FromMilliseconds(20), ct);
        } while (metadata.Status != JobStatus.Completed);
        Assert.Contains(pending.BaselineGeneration!, await File.ReadAllTextAsync(pointer, ct));
        Assert.NotEqual(earlier, pending.BaselineGeneration);
    }

    [Fact]
    public async Task CombinedPlanCannotOmitAPairWithUnresolvedConflicts()
    {
        using var limit = Deadline();
        var ct = limit.Token;
        using var roots = new TempDirectory();
        await using var host = await StartAsync();
        using var client = new HttpOrchestratorControlClient(host.BaseAddress);
        var first = NewPair(roots.Root, "first");
        var second = NewPair(roots.Root, "second");
        await SaveDefinitionAsync(host, DefinitionName, [first, second], ct);
        await PutBothAsync(first, "tracked.txt", "same", ct);
        await PutAsync(second.LeftPath, "conflict.txt", "left", ct);
        await PutAsync(second.RightPath, "conflict.txt", "rght", ct);
        var prepared = await client.PrepareRunAsync(new("Two-way integration", [ToRequest(first), ToRequest(second)],
            DefinitionName, DefinitionName), ct);
        Assert.Equal(2, prepared.Plans.Count);
        var ready = prepared.Plans[0];
        var conflict = prepared.Plans[1];
        Assert.True(Assert.Single(conflict.Actions).NeedsResolution);
        var omitted = await Assert.ThrowsAsync<HttpRequestException>(() => SubmitAsync(client, first, ready, ct));
        Assert.Contains("two-way-combined-review-required", omitted.Message);
        var rejected = await Assert.ThrowsAsync<HttpRequestException>(() => client.SubmitGroupAsync(new(
            [new(ready.PlanPath, first.Id, first.DisplayName, JobDefinitionName: DefinitionName, PlanRevision: ready.PlanRevision),
             new(conflict.PlanPath, second.Id, second.DisplayName, JobDefinitionName: DefinitionName, PlanRevision: conflict.PlanRevision)],
            Guid.NewGuid()), ct));
        Assert.Contains("Resolve all two-way conflicts", rejected.Message);
        Assert.Empty(await host.JobStore.ListJobsAsync(ct));
    }

    [Fact]
    public async Task ReceivingEndpointRejectsSourceProofWithReversedRoles()
    {
        using var root = new TempDirectory();
        var ct = TestContext.Current.CancellationToken;
        var directory = Directory.CreateDirectory(Path.Combine(root.Root, "receiver")).FullName;
        var staging = Directory.CreateDirectory(Path.Combine(root.Root, "stage")).FullName;
        var payload = Path.Combine(staging, "file.aegissync-part");
        var destination = Path.Combine(directory, "file.txt");
        await File.WriteAllTextAsync(payload, "proof", ct);
        var sourceSpool = Path.Combine(root.Root, "firebird");
        var destinationSpool = Path.Combine(root.Root, "aegis");
        var run = Guid.NewGuid().ToString("N");
        var sourceOperation = TwoWayOperations.Copy(run, EndpointSide.Left, onSource: true);
        var destinationOperation = TwoWayOperations.Copy(run, EndpointSide.Left, onSource: false);
        var proofPath = EndpointJobLayout.EndpointSourceProofPath(sourceSpool, sourceOperation.Value, "act");
        var fs = new SystemFileSystem();
        var hashes = new StreamingSha256HashCalculator();
        var digest = (await hashes.ComputeAsync(payload, ct)).Hash!;
        var artifacts = new JsonEndpointWorkArtifactStore();
        var clock = new SystemClock();
        await artifacts.WriteSourceProofAsync(new EndpointSourceProof
        {
            OperationId = sourceOperation, RunId = run, ActionId = "act", RelativePath = "file.txt",
            SourceSide = EndpointSide.Right, DestinationSide = EndpointSide.Left,
            SourceEndpointId = ManagedEndpointRoles.Right, DestinationEndpointId = ManagedEndpointRoles.Left,
            StagedPayloadPath = payload, FinalDestinationPath = destination, FinalSizeBytes = 5,
            ExpectedSourceSizeBytes = 5, ExpectedSourceLastModifiedUtc = Stamp,
            Checksum = digest, ChecksumAlgorithm = "SHA-256", FinalizationMode = FinalizationMode.CreateNew, CreatedAt = clock.UtcNow
        }, proofPath, ct);

        var trust = new HmacEndpointWorkTrustService("test-orchestrator", ManagedEndpointRoles.RightId, "test",
            Guid.NewGuid().ToString("N"));
        var work = trust.Sign(new EndpointWorkRequest
        {
            SchemaVersion = EndpointWorkRequest.TwoWaySchemaVersion, RunId = run, OperationId = destinationOperation,
            EndpointId = ManagedEndpointRoles.Right, OrchestratorId = OrchestratorIdentity.Parse("test-orchestrator"),
            SourceSide = EndpointSide.Left, DestinationSide = EndpointSide.Right,
            SourceEndpointId = ManagedEndpointRoles.Left, DestinationEndpointId = ManagedEndpointRoles.Right,
            RootPath = directory, ExpectedSyncRoot = fs.ObserveSyncRoot(directory), RequestedAt = clock.UtcNow,
            OperationKind = EndpointOperationKind.DestinationVerifyFinalizeBatch,
            Items = [new()
            {
                ActionId = "act", RelativePath = "file.txt", SourceSide = EndpointSide.Left, DestinationSide = EndpointSide.Right,
                ExpectedChecksum = digest, ExpectedSizeBytes = 5, ExpectedLastModifiedUtc = Stamp,
                DestinationPath = destination, StagedPayloadPath = payload, SourceProofPath = proofPath,
                FinalizationMode = FinalizationMode.CreateNew
            }]
        });
        await artifacts.WriteRequestAsync(work, Path.Combine(EndpointJobLayout.Incoming(destinationSpool),
            EndpointJobLayout.EndpointWorkRequestFileName(destinationOperation.Value)), ct);
        var endpoint = new EndpointWorkService(fs, hashes, new ScanService(new FileSystemReader(), hashes,
            new JsonlManifestWriter(), clock), artifacts, trust, clock,
            new EndpointWorkServiceOptions { StagingRoots = new DestinationStagingRoots(staging) });
        await endpoint.ProcessOneAsync(destinationSpool, ManagedEndpointRoles.Right, UnrestrictedEndpointPathPolicy.Instance, ct);
        var result = await artifacts.ReadResultAsync(
            EndpointJobLayout.FailedEndpointWorkFailurePath(destinationSpool, destinationOperation.Value), ct);
        Assert.Equal(EndpointOperationStatus.Rejected, Assert.Single(result.Items!).Status);
        Assert.False(File.Exists(destination));
        Assert.Equal("proof", await File.ReadAllTextAsync(payload, ct));
    }

    // Simulates the loss of the original Orchestrator at its atomic publication boundary.
    private sealed class PublicationInterruptingStore(ITwoWayBaselineStore real) : ITwoWayBaselineStore
    {
        private int _stopped;
        public TaskCompletionSource PublicationAttempted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void StopPublication() => Volatile.Write(ref _stopped, 1);
        public Task<TwoWaySnapshot?> ReadCurrentAsync(TwoWayPairBinding pair, CancellationToken ct) => real.ReadCurrentAsync(pair, ct);
        public Task<TwoWaySnapshot> ReadReviewAsync(string id, CancellationToken ct) => real.ReadReviewAsync(id, ct);
        public Task SaveReviewAsync(TwoWaySnapshot snapshot, CancellationToken ct) => real.SaveReviewAsync(snapshot, ct);
        public Action? BeforeSettlement { get; set; }
        public Task<TwoWaySnapshot?> FindSettlementAsync(string id, CancellationToken ct)
        {
            if (InterruptSettlement && PublicationAttempted.Task.IsCompleted)
                throw new IOException("The test host is awaiting restart.");
            var callback = BeforeSettlement;
            BeforeSettlement = null;
            callback?.Invoke();
            return real.FindSettlementAsync(id, ct);
        }
        public bool InterruptSettlement { get; set; }
        public bool SaveBeforeInterruption { get; set; }
        public Func<TwoWaySnapshot, Task>? AfterSave { get; set; }

        public async Task SaveSettlementAsync(TwoWaySnapshot snapshot, CancellationToken ct)
        {
            if (!InterruptSettlement || SaveBeforeInterruption)
                await real.SaveSettlementAsync(snapshot, ct);
            if (AfterSave is not null)
                await AfterSave(snapshot);
            if (InterruptSettlement)
            {
                PublicationAttempted.TrySetResult();
                throw new IOException("Settlement interrupted before completion was recorded.");
            }
        }

        public Action? BeforePublication { get; set; }
        public bool InterruptAfterPublish { get; set; }
        public async Task PublishAsync(TwoWaySnapshot settled, CancellationToken ct)
        {
            var callback = BeforePublication;
            BeforePublication = null;
            callback?.Invoke();
            if (Volatile.Read(ref _stopped) == 0)
            {
                await real.PublishAsync(settled, ct);
                if (!InterruptAfterPublish)
                    return;
            }
            PublicationAttempted.TrySetResult();
            throw new IOException("Publication interrupted after verified settlement.");
        }
    }

    // Fails the test if a retained settlement needs additional verification or sends new writes.
    private sealed class NoNewVerification : IStagedPlanExecutor, IEndpointRunPreparationWorker
    {
        public bool NeedsCopyBatchDelivery(string runId) => false;

        public Task ExecuteAsync(JobHandle job, string endpointJobsFolder, EndpointExecutionDispatchPreconditions proof, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Recovery attempted to replay an already verified two-way job.");

        public Task<EndpointPreparationResult> PrepareAsync(EndpointRunPreparationRequest request,
            IProgress<EndpointPreparationProgress>? progress, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Recovery attempted to recreate an already verified settlement.");
    }

    private static Task<OrchestratorHttpHostFixture> StartAsync(Func<ITwoWayBaselineStore, ITwoWayBaselineStore>? wrap = null) =>
        OrchestratorHttpHostFixture.StartAsync(startEndpointRunners: true, orchestrationClock: new SystemClock(),
            usePerEndpointStagingRoots: true, wrapBaselineStore: wrap);

    private static void AssertCompleted(JsonElement report) =>
        Assert.True(report.GetProperty("terminalStatus").GetString() == "Completed", report.GetRawText());

    private static CancellationTokenSource Deadline()
    {
        var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(55));
        return limit;
    }

    private static async Task<FolderPair> SavePairAsync(OrchestratorHttpHostFixture host, string root, CancellationToken ct)
    {
        var pair = NewPair(root, "pair");
        await SaveDefinitionAsync(host, DefinitionName, [pair], ct);
        return pair;
    }

    private static FolderPair NewPair(string root, string id, CompareMode compareMode = CompareMode.Checksum,
        DeletePolicy deletePolicy = DeletePolicy.Ignore, SyncMode syncMode = SyncMode.TwoWay) => new()
    {
        Id = id, DisplayName = id, LeftPath = Path.Combine(root, id, "left"), RightPath = Path.Combine(root, id, "right"),
        SyncMode = syncMode, CompareMode = compareMode, DeletePolicy = deletePolicy
    };

    private static Task SaveDefinitionAsync(OrchestratorHttpHostFixture host, string name, IReadOnlyList<FolderPair> pairs,
        CancellationToken ct) => new JsonProfileRepository().WriteAsync(new SyncProfile
    {
        Id = name, Name = "Two-way integration", FolderPairs = pairs
    }, Path.Combine(host.ProfilesFolder, name + ".profile.json"), ct);

    private static RunPreparationFolderPairDto ToRequest(FolderPair pair) =>
        new(pair.Id, pair.DisplayName, true, pair.LeftPath, pair.RightPath, null, null,
            pair.SyncMode.ToString(), pair.CompareMode.ToString(), pair.DeletePolicy.ToString());

    private static async Task<PlanResultDto> PrepareAsync(HttpOrchestratorControlClient client, FolderPair pair, CancellationToken ct,
        string definition = DefinitionName)
    {
        var prepared = await client.PrepareRunAsync(new("Two-way integration",
            [ToRequest(pair)], definition, definition), ct);
        Assert.True(prepared.Plans.Count == 1, string.Join(" ", prepared.PairResults.Select(pair => pair.FailureMessage)));
        return prepared.Plans[0];
    }

    private static async Task<SubmitResultDto> SubmitAsync(HttpOrchestratorControlClient client, FolderPair pair, PlanResultDto plan,
        CancellationToken ct, string definition = DefinitionName)
    {
        var durable = await new JsonSyncPlanReader().ReadAsync(plan.PlanPath, ct);
        var assessment = new SuspiciousBatchPlanSafetyGuard().Assess(durable);
        return await client.SubmitAsync(new(plan.PlanPath, assessment.IsBlocked, definition, "Two-way integration",
            pair.Id, plan.PlanRevision, assessment.IsBlocked ? PlanRevision.ComputeSafetyAssessment(assessment) : null, Guid.NewGuid()), ct);
    }

    private static async Task<JsonElement> RunAsync(OrchestratorHttpHostFixture host, HttpOrchestratorControlClient client,
        FolderPair pair, PlanResultDto plan, CancellationToken ct, string definition = DefinitionName)
    {
        var submission = await SubmitAsync(client, pair, plan, ct, definition);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var metadata = await host.JobStore.ReadMetadataAsync(submission.RunId, ct);
                if (JobStatuses.IsTerminal(metadata.Status))
                {
                    var folder = (await host.JobStore.LoadJobAsync(submission.RunId, ct)).JobFolder;
                    using var report = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "reports", "report.json"), ct));
                    return report.RootElement.Clone();
                }
            }
            catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException ||
                                         (ex.HResult & 0xFFFF) is 32 or 33)
            {
                // The worker can be publishing the next atomic metadata revision while we poll.
            }
            await Task.Delay(TimeSpan.FromMilliseconds(35), ct);
        }
    }

    private static Task PutBothAsync(FolderPair pair, string path, string value, CancellationToken ct) =>
        Task.WhenAll(PutAsync(pair.LeftPath, path, value, ct), PutAsync(pair.RightPath, path, value, ct));

    private static async Task PutAsync(string root, string relative, string value, CancellationToken ct)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, value, ct);
        File.SetLastWriteTimeUtc(path, Stamp.UtcDateTime);
    }
}
