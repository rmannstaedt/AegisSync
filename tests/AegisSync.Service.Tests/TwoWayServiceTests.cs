using System.Text.Json;
using System.Diagnostics;

namespace AegisSync.Service.Tests;

// Exercises approved two-way work through the control API, durable Orchestrator state, and both endpoint spools.
public sealed class TwoWayServiceTests
{
    private const string DefinitionName = "two-way";
    private static readonly DateTimeOffset Stamp = new(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(CompareMode.Fast, 1, 2, 1)]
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
        Assert.Equal(mode == CompareMode.Fast ? 1 : 5, hashes.Length);
        Assert.Single(hashes, hash => hash.Path == Path.Combine(pair.LeftPath, "additional.txt") && hash.Bytes == 5);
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
    public async Task ScanEfficiency_MirrorTerminalSnapshotWithOneSelectedProof(SyncMode mode, bool hasMatch, string content)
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
        AssertWalks(pair, recorder.Since(0), mode == SyncMode.OneWayLeftToRight ? 1 : 2,
            mode == SyncMode.OneWayLeftToRight ? 2 : 1);
        var proof = Assert.Single(SuccessfulHashes(recorder.Since(0)));
        Assert.Equal(Path.Combine(receiverPath, "extra.txt"), proof.Path);
        Assert.Equal(content.Length, proof.Bytes);
        var action = Assert.Single(Assert.Single(prepared.Plans).Actions);
        Assert.Equal("Delete", action.Type);
        Assert.Equal("extra.txt", action.RelativePath);
        Assert.True(File.Exists(proof.Path));
        var receiver = Assert.Single(prepared.Snapshot.Endpoints, endpoint => endpoint.Side == mode.DestinationSide().ToString());
        Assert.Equal((hasMatch ? 2L : 1L, (hasMatch ? 1000L : 0L) + content.Length),
            (receiver.MetadataFilesScanned, receiver.MetadataBytesScanned));
        Assert.Equal((1L, (long)content.Length), (receiver.ContentFilesHashed, receiver.ContentBytesHashed));
        Assert.Equal((1L, (long)content.Length), (prepared.Snapshot.ContentFilesHashed, prepared.Snapshot.ContentBytesHashed));
    }

    [Fact]
    public async Task ScanEfficiency_FastMirrorRefreshAndExactPathReviewProof()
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
        await PutAsync(pair.RightPath, "overwrite.txt", "old", ct);
        await PutAsync(pair.RightPath, "extra.txt", "extra", ct);

        var request = new RunPreparationRequestDto("Mirror scan", [ToRequest(pair)], DefinitionName, DefinitionName);
        var initial = await client.PrepareRunAsync(request, ct);
        AssertWalks(pair, recorder.Since(0), 1, 2);
        Assert.Equal("CopyOverwrite", Assert.Single(Assert.Single(initial.Plans).Actions,
            action => action.RelativePath == "overwrite.txt").Type);

        var checkpoint = recorder.Checkpoint();
        var refreshed = await client.PrepareRunAsync(request, ct);
        var plan = Assert.Single(refreshed.Plans);
        Assert.NotEqual(initial.Snapshot.RunId, refreshed.Snapshot.RunId);
        Assert.Equal((1L, 5L), (refreshed.Snapshot.ContentFilesHashed, refreshed.Snapshot.ContentBytesHashed));
        AssertWalks(pair, recorder.Since(checkpoint), 1, 2);
        Assert.Single(SuccessfulHashes(recorder.Since(checkpoint)));

        checkpoint = recorder.Checkpoint();
        var revised = await client.ChangeReviewDirectionsAsync(new(plan.PlanPath, [], plan.PlanRevision,
            [new("overwrite.txt", false, nameof(TwoWayChoice.RightToLeft))]), ct);
        Assert.Equal("Right", Assert.Single(revised.Actions, action => action.RelativePath == "overwrite.txt").ReviewedSourceSide);
        var reviewWork = recorder.Since(checkpoint);
        AssertWalks(pair, reviewWork, 0, 0);
        Assert.Equal(2, SuccessfulHashes(reviewWork).Length);
        Assert.All(SuccessfulHashes(reviewWork), proof =>
        {
            Assert.Equal("verified hash", proof.Kind);
            Assert.Equal("overwrite.txt", Path.GetFileName(proof.Path));
        });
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
            AssertWalks(pair, recorder.Since(checkpoint), 1, 2);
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
            submission = host.Admission.SubmitGroupAsync(request, ct);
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
        Assert.NotNull(transferred.Checksum);
        Assert.Contains(transferred, baseline.Right.Entries);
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

        // A subsequent deletion on the left must conflict with the unreviewed edit on the right.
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
        Assert.Null(result.GetProperty("baselineGeneration").GetString());
        var head = Assert.Single(Directory.GetFiles(host.JobsRoot, "current.json", SearchOption.AllDirectories));
        Assert.Contains(generation, await File.ReadAllTextAsync(head, ct));
        Assert.Equal(rootReappears ? "old!" : "late", await File.ReadAllTextAsync(Path.Combine(pair.RightPath, "tracked.txt"), ct));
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
        var submitted = await SubmitAsync(client, pair, plan, ct);
        await fault.PublicationAttempted.Task.WaitAsync(ct);
        var metadata = await host.JobStore.ReadMetadataAsync(submitted.RunId, ct);
        var pending = Assert.IsType<JobCompletion>(metadata.PendingCompletion);
        Assert.Equal("edit", await File.ReadAllTextAsync(Path.Combine(pair.RightPath, "tracked.txt"), ct));
        Assert.Equal(JobStatus.Completed, pending.Status);
        Assert.NotEmpty(pending.BaselineGeneration!);
        var pointer = Assert.Single(Directory.GetFiles(host.JobsRoot, "current.json", SearchOption.AllDirectories));
        Assert.Contains(earlier, await File.ReadAllTextAsync(pointer, ct));

        const string copiedJob = "overlapping-copy";
        await SaveDefinitionAsync(host, copiedJob, [pair], ct);
        var overlapping = await PrepareAsync(client, pair, ct, copiedJob);
        var blocked = await RunAsync(host, client, pair, overlapping, ct, copiedJob);
        Assert.Equal("Failed", blocked.GetProperty("terminalStatus").GetString());
        Assert.Null(blocked.GetProperty("baselineGeneration").GetString());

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
        Assert.Contains(earlier, await File.ReadAllTextAsync(pointer, ct));

        var recovery = new OrchestratorJobRecoveryService(host.JobStore, new NoNewVerification(),
            new OrchestratorJobReconciliationService(new JsonEndpointWorkArtifactStore(), clock, spools),
            clock, new ReportBuilder(clock), new MarkdownReportWriter(), new JsonReportWriter(), twoWayVerification: verification);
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
            var callback = BeforeSettlement;
            BeforeSettlement = null;
            callback?.Invoke();
            return real.FindSettlementAsync(id, ct);
        }
        public Task SaveSettlementAsync(TwoWaySnapshot snapshot, CancellationToken ct) => real.SaveSettlementAsync(snapshot, ct);

        public Action? BeforePublication { get; set; }
        public Task PublishAsync(TwoWaySnapshot settled, CancellationToken ct)
        {
            var callback = BeforePublication;
            BeforePublication = null;
            callback?.Invoke();
            if (Volatile.Read(ref _stopped) == 0)
                return real.PublishAsync(settled, ct);
            PublicationAttempted.TrySetResult();
            throw new IOException("Publication interrupted after verified settlement.");
        }
    }

    // Fails the test if a retained settlement needs additional verification or sends new writes.
    private sealed class NoNewVerification : IStagedPlanExecutor, IEndpointRunPreparationWorker
    {
        public Task ExecuteAsync(JobHandle job, string endpointJobsFolder, CancellationToken cancellationToken) =>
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
