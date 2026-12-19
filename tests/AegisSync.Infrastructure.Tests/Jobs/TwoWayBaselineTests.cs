namespace AegisSync.Infrastructure.Tests;

// Exercises the immutable Review and verified-generation lifecycle against the filesystem.
public sealed class TwoWayBaselineTests : IDisposable
{
    private static readonly DateTimeOffset Stamp = new(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task InitialReviewResolvesDeletionAndRetainsTiedConflictAfterRoundTrip()
    {
        var (store, review, pair) = Fixture();
        var left = Document(pair, EndpointSide.Left, File("tie", 'A'));
        var right = Document(pair, EndpointSide.Right, File("tie", 'B'), File("right-only", 'A'));
        var initial = await review.PrepareAsync(pair, "definition", left, right, null, TestContext.Current.CancellationToken);
        Assert.All(initial.Actions, item => Assert.True(item.TwoWayReview?.NeedsResolution));
        Assert.Null(await store.ReadCurrentAsync(Binding(pair, left, right), TestContext.Current.CancellationToken));

        var revised = await review.ReviseAsync(initial,
            [new(".", true, nameof(TwoWayChoice.LeftToRight)), new("tie", false, nameof(TwoWayChoice.KeepLastModified))],
            TestContext.Current.CancellationToken);
        Assert.Equal(SyncActionType.Delete, revised.Actions.Single(item => item.RelativePath.Value == "right-only").Type);
        var tie = revised.Actions.Single(item => item.RelativePath.Value == "tie");
        Assert.True(tie.TwoWayReview?.NeedsResolution);
        Assert.Contains("same modification time", tie.Message);
        Assert.Contains("Resolve all", PlanExecutionAdmission.CheckShape(revised, true)?.Message);
        var planPath = Path.Combine(_dir.Root, "review.json");
        await new JsonSyncPlanWriter().WriteAsync(revised, planPath, TestContext.Current.CancellationToken);
        var reopened = await new JsonSyncPlanReader().ReadAsync(planPath, TestContext.Current.CancellationToken);
        Assert.Equal(PlanRevision.Compute(revised), PlanRevision.Compute(reopened));
        await review.ValidateAsync(reopened, TestContext.Current.CancellationToken);

        var rescanned = await review.PrepareAsync(pair, "definition", left, Document(pair, EndpointSide.Right, File("tie", 'A')),
            reopened, TestContext.Current.CancellationToken);
        Assert.Empty(rescanned.Actions);
        Assert.NotEqual(reopened.TwoWayReview!.SnapshotId, rescanned.TwoWayReview!.SnapshotId);
    }

    [Fact]
    public async Task NativeTwoWaySkipRetainsTheApprovedDirectionAndRestoresAutomaticComparison()
    {
        var (store, review, pair) = Fixture();
        var ct = TestContext.Current.CancellationToken;
        var oldLeft = Document(pair, EndpointSide.Left, File("song", 'A'));
        var right = Document(pair, EndpointSide.Right, File("song", 'A'));
        await PublishVerifiedAsync(store, Snapshot(pair, oldLeft, right, CompareMode.Checksum, null), ct);
        var left = Document(pair, EndpointSide.Left, File("song", 'B'));
        var initial = await review.PrepareAsync(pair, "definition", left, right, null, ct);
        var reversed = await review.ReviseAsync(initial, [new("song", false, nameof(TwoWayChoice.RightToLeft))], ct);
        var skipped = await review.ReviseAsync(reversed, [new(".", true, nameof(TwoWayChoice.Skip))], ct);

        var ignored = Assert.Single(skipped.Actions);
        Assert.Equal(PlanActionApproval.Ignore, ignored.Approval);
        Assert.Equal(EndpointSide.Right, ignored.TwoWayReview?.SourceSide);
        Assert.Null(PlanExecutionAdmission.CheckShape(skipped, true));

        var planPath = Path.Combine(_dir.Root, "skip.plan.json");
        await new JsonSyncPlanWriter().WriteAsync(skipped, planPath, ct);
        var reopened = await new JsonSyncPlanReader().ReadAsync(planPath, ct);
        var restored = await review.ReviseAsync(reopened, [new("song", false, nameof(TwoWayChoice.TwoWay))], ct);

        var automatic = Assert.Single(restored.Actions);
        Assert.Equal(PlanActionApproval.Process, automatic.Approval);
        Assert.Equal(EndpointSide.Left, automatic.TwoWayReview?.SourceSide);
        Assert.Equal(initial.TwoWayReview!.SnapshotId, restored.TwoWayReview!.SnapshotId);
    }

    [Fact]
    public async Task LegacyFastReviewReplaysItsApprovedActionsWhenHashesMatch()
    {
        var (store, review, _) = Fixture();
        var ct = TestContext.Current.CancellationToken;
        const string id = "99999999999949999999999999999999";
        var pair = new FolderPair { Id = "pair", LeftPath = @"D:\Left", RightPath = @"E:\Right",
            SyncMode = SyncMode.TwoWay, CompareMode = CompareMode.Fast };
        var left = Document(pair, EndpointSide.Left, File("times.txt", 'A')) with
        {
            Header = new() { FolderPairId = pair.Id, RootPath = pair.LeftPath,
                ObservedRoot = new(pair.LeftPath, "volume-Left", true, "id-Left") }
        };
        var right = Document(pair, EndpointSide.Right, File("times.txt", 'A') with { LastModifiedUtc = Stamp.AddHours(-1) }) with
        {
            Header = new() { FolderPairId = pair.Id, RootPath = pair.RightPath,
                ObservedRoot = new(pair.RightPath, "volume-Right", true, "id-Right") }
        };
        var snapshot = new TwoWaySnapshot(new(1, id, null, null,
            Binding(pair, left, right) with { JobDefinitionId = "job" }, CompareMode.Fast, Stamp), left, right);
        await store.SaveReviewAsync(snapshot, ct);

        // Recreate a plan generated by the metadata-only Fast planner.
        var plan = new SyncPlan
        {
            SchemaVersion = SyncPlan.TwoWaySchemaVersion, RunIdCandidate = id, LeftRoot = pair.LeftPath,
            RightRoot = pair.RightPath, JobDefinitionId = "job", ReviewedFolderPairId = pair.Id,
            SyncMode = SyncMode.TwoWay, CompareMode = CompareMode.Fast, GeneratedAt = Stamp,
            TwoWayReview = new(id, null, true, "AF319C1A15C7436531C7E7E665F053F4B4CBDB0AEEB371B010D7F1A604DFD382",
                [new("times.txt", false, TwoWayChoice.RightToLeft)]),
            Actions = [new()
            {
                ActionId = "0A40AA5B60C5B50A45019904", RelativePath = RelativeFilePath.Parse("times.txt"),
                Type = SyncActionType.CopyOverwrite, Reason = ActionReason.HashDiffers,
                ExpectedSizeBytes = 5, ExpectedLastModifiedUtc = Stamp.AddHours(-1),
                ExpectedChecksum = new('A', 64), ExpectedChecksumAlgorithm = "SHA-256",
                ExpectedDestinationSizeBytes = 5, ExpectedDestinationLastModifiedUtc = Stamp,
                ExpectedDestinationChecksum = new('A', 64), ExpectedDestinationChecksumAlgorithm = "SHA-256",
                Message = "Initial comparison found different modification times.",
                TwoWayReview = new(EndpointSide.Right, false, false, TwoWayChoice.RightToLeft,
                    "5A7ABFE1A57052CA0A5E53AD7C933CC67427B91C6C79882535DE73D4A904F7C5")
            }]
        };
        await review.ValidateAsync(plan, ct);

        // A later legacy version hid the matching content. Replaying that approval must not
        // acquire a new overwrite simply because the current rules would show the row.
        var v7 = Guid.CreateVersion7(Stamp).ToString("N");
        await store.SaveReviewAsync(snapshot with
        {
            Metadata = snapshot.Metadata with { Id = v7, SelectiveComparison = true }
        }, ct);
        await review.ValidateAsync(plan with
        {
            RunIdCandidate = v7,
            TwoWayReview = plan.TwoWayReview! with { SnapshotId = v7, Resolutions = [] },
            Actions = []
        }, ct);

        var refreshed = await review.PrepareAsync(pair, "job", left, right, plan, ct);
        Assert.Equal(ActionReason.NewerLeft, Assert.Single(refreshed.Actions).Reason);
        await review.ValidateAsync(refreshed, ct);
        await Assert.ThrowsAsync<WizardEngineValidationException>(() =>
            review.ValidateAsync(refreshed with { Actions = plan.Actions }, ct));
    }

    [Theory]
    [InlineData(CompareMode.Fast, null)]
    [InlineData(CompareMode.Fast, SyncMode.OneWayLeftToRight)]
    [InlineData(CompareMode.Checksum, null)]
    [InlineData(CompareMode.Checksum, SyncMode.OneWayRightToLeft)]
    public async Task ReviewKeepsComparisonModeWhenAnotherFileIsReversed(CompareMode mode, SyncMode? defaultMode)
    {
        var (_, review, original) = Fixture();
        var pair = new FolderPair { Id = original.Id, LeftPath = original.LeftPath, RightPath = original.RightPath,
            SyncMode = SyncMode.TwoWay, CompareMode = mode };
        var ct = TestContext.Current.CancellationToken;
        var left = Document(pair, EndpointSide.Left, File("times.txt", 'A'), File("reverse.txt", 'B'), File("hidden.txt", 'D'));
        var right = Document(pair, EndpointSide.Right, File("times.txt", 'A') with { LastModifiedUtc = Stamp.AddHours(-1) },
            File("reverse.txt", 'C') with { LastModifiedUtc = Stamp.AddHours(1) }, File("hidden.txt", 'E'));
        var defaults = defaultMode is { } direction ? new DirectionalReviewDefaults(direction, DeletePolicy.Ignore) : null;
        var plan = await review.PrepareAsync(pair, "definition", left, right, null, ct, defaults);
        var expected = mode == CompareMode.Fast ? "times.txt" : "hidden.txt";
        Assert.Equal(2, plan.Actions.Count);
        Assert.Contains(plan.Actions, item => item.RelativePath.Value == expected);

        var choice = defaultMode == SyncMode.OneWayRightToLeft ? TwoWayChoice.LeftToRight : TwoWayChoice.RightToLeft;
        var updated = await review.ReviseAsync(plan, [new("reverse.txt", false, choice.ToString())], ct);
        Assert.Equal(2, updated.Actions.Count);
        Assert.Contains(updated.Actions, item => item.RelativePath.Value == expected);
        var copy = Assert.Single(updated.Actions, item => item.RelativePath.Value == "reverse.txt");
        Assert.Equal(mode == CompareMode.Fast ? ActionReason.NewerRight : ActionReason.HashDiffers, copy.Reason);
        Assert.Equal(SyncActionType.CopyOverwrite, copy.Type);
        Assert.Equal(choice, copy.TwoWayReview?.Choice);
        await review.ValidateAsync(updated, ct);
    }

    [Fact]
    public async Task TwoWayChoiceUsesBaselineAndOverridesInheritedDirection()
    {
        var (store, review, pair) = Fixture();
        var ct = TestContext.Current.CancellationToken;
        var baselineFiles = new[] { File("album/changed", 'A'), File("album/conflict", 'A'), File("album/other", 'A') };
        var baselineLeft = AddDirectory(Document(pair, EndpointSide.Left, baselineFiles), "album");
        var baselineRight = AddDirectory(Document(pair, EndpointSide.Right, baselineFiles), "album");
        await PublishVerifiedAsync(store, Snapshot(pair, baselineLeft, baselineRight, CompareMode.Checksum, null), ct);
        var left = AddDirectory(Document(pair, EndpointSide.Left,
            File("album/changed", 'B'), File("album/conflict", 'B'), File("album/other", 'B')), "album");
        var right = AddDirectory(Document(pair, EndpointSide.Right,
            File("album/changed", 'A'), File("album/conflict", 'C'), File("album/other", 'A')), "album");
        var initial = await review.PrepareAsync(pair, "definition", left, right, null, ct);
        var forced = await review.ReviseAsync(initial, [new("album", true, nameof(TwoWayChoice.RightToLeft))], ct);
        Assert.All(forced.Actions, row => Assert.Equal(EndpointSide.Right, row.TwoWayReview?.SourceSide));

        var revised = await review.ReviseAsync(forced,
            [new("album/changed", false, nameof(TwoWayChoice.TwoWay)),
             new("album/conflict", false, nameof(TwoWayChoice.TwoWay))], ct);

        Assert.Equal(EndpointSide.Left, revised.Actions.Single(a => a.RelativePath.Value == "album/changed").TwoWayReview?.SourceSide);
        Assert.True(revised.Actions.Single(a => a.RelativePath.Value == "album/conflict").TwoWayReview?.NeedsResolution);
        Assert.Equal(EndpointSide.Right, revised.Actions.Single(a => a.RelativePath.Value == "album/other").TwoWayReview?.SourceSide);
        var path = Path.Combine(_dir.Root, "two-way-choice.json");
        await new JsonSyncPlanWriter().WriteAsync(revised, path, ct);
        var reopened = await new JsonSyncPlanReader().ReadAsync(path, ct);
        await review.ValidateAsync(reopened, ct);
    }

    [Fact]
    public async Task RefreshKeepsCompatibleDirectionsAndDoesNotApplyFolderChoiceToNewFiles()
    {
        var (_, review, pair) = Fixture();
        var ct = TestContext.Current.CancellationToken;
        var left = AddDirectory(Document(pair, EndpointSide.Left, File("album/overwrite", 'A'),
            File("album/removed", 'A'), File("album/missing", 'A')), "album");
        var right = AddDirectory(Document(pair, EndpointSide.Right, File("album/overwrite", 'B'),
            File("album/missing", 'B')), "album");
        var initial = await review.PrepareAsync(pair, "definition", left, right, null, ct);
        var revised = await review.ReviseAsync(initial,
            [new("album", true, nameof(TwoWayChoice.LeftToRight)),
             new("album/overwrite", false, nameof(TwoWayChoice.RightToLeft))], ct);

        // The fresh right-to-left overwrite uses new bytes. The formerly bidirectional row
        // whose left copy disappeared now needs review because the old choice would delete it.
        var freshLeft = AddDirectory(Document(pair, EndpointSide.Left, File("album/overwrite", 'A')), "album");
        var freshRight = AddDirectory(Document(pair, EndpointSide.Right, File("album/overwrite", 'C'),
            File("album/missing", 'B'), File("album/new", 'B')), "album");
        var refreshed = await review.PrepareAsync(pair, "definition", freshLeft, freshRight, revised, ct);
        var copy = Assert.Single(refreshed.Actions, action => action.RelativePath.Value == "album/overwrite");
        Assert.Equal(SyncActionType.CopyOverwrite, copy.Type);
        Assert.Equal(TwoWayChoice.RightToLeft, copy.TwoWayReview?.Choice);
        Assert.Equal(new string('C', 64), copy.ExpectedChecksum);
        Assert.DoesNotContain(refreshed.Actions, action => action.RelativePath.Value == "album/removed");
        Assert.All(refreshed.Actions.Where(action => action != copy), action =>
        {
            Assert.True(action.TwoWayReview?.NeedsResolution);
            Assert.Null(action.TwoWayReview?.Choice);
        });
        await review.ValidateAsync(refreshed, ct);
    }

    [Fact]
    public async Task RefreshKeepsChoiceForAnEmptyDirectoryThatIsStillDisplayed()
    {
        var (_, review, pair) = Fixture();
        var ct = TestContext.Current.CancellationToken;
        var left = AddDirectory(Document(pair, EndpointSide.Left), "empty");
        var right = Document(pair, EndpointSide.Right);
        var initial = await review.PrepareAsync(pair, "definition", left, right, null, ct);
        var revised = await review.ReviseAsync(initial,
            [new("empty", true, nameof(TwoWayChoice.RightToLeft))], ct);

        var refreshed = await review.PrepareAsync(pair, "definition", left, right, revised, ct);

        var directory = Assert.Single(refreshed.Actions);
        Assert.Equal(SyncActionType.RemoveEmptyDirectory, directory.Type);
        Assert.Equal(TwoWayChoice.RightToLeft, directory.TwoWayReview?.Choice);
        Assert.Single(refreshed.TwoWayReview!.Resolutions, resolution => resolution.IsFolder && resolution.Path == "empty");
        await review.ValidateAsync(refreshed, ct);
    }

    [Fact]
    public async Task PublicationSurvivesRestartAndRejectsStaleOrDamagedEvidence()
    {
        var (store, _, pair) = Fixture();
        var left = Document(pair, EndpointSide.Left, File("shared", 'A'));
        var right = Document(pair, EndpointSide.Right, File("shared", 'A'));
        var first = Snapshot(pair, left, right, CompareMode.Checksum, null);
        await store.PublishAsync(first, TestContext.Current.CancellationToken);

        var head = Assert.Single(Directory.GetFiles(_dir.Root, "current.json", SearchOption.AllDirectories));
        var previousPointer = await System.IO.File.ReadAllTextAsync(head, TestContext.Current.CancellationToken);
        var second = Snapshot(pair, left, right, CompareMode.Checksum, first.Metadata.Id);
        await store.PublishAsync(second, TestContext.Current.CancellationToken);
        // Recreate the state after a completed generation write but before the atomic head replacement.
        await System.IO.File.WriteAllTextAsync(head, previousPointer, TestContext.Current.CancellationToken);
        store = new FileTwoWayBaselineStore(_dir.Root);
        Assert.Equal(first.Metadata.Id, (await store.ReadCurrentAsync(first.Metadata.Binding, TestContext.Current.CancellationToken))?.Metadata.Id);
        await store.PublishAsync(second, TestContext.Current.CancellationToken);
        await store.PublishAsync(second, TestContext.Current.CancellationToken);
        Assert.Equal(second.Metadata.Id, (await store.ReadCurrentAsync(first.Metadata.Binding, TestContext.Current.CancellationToken))?.Metadata.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.PublishAsync(Snapshot(pair, left, right, CompareMode.Checksum, first.Metadata.Id), TestContext.Current.CancellationToken));
        Assert.Null(await store.ReadCurrentAsync(first.Metadata.Binding with { JobDefinitionId = "copied-job" },
            TestContext.Current.CancellationToken));

        var generation = Assert.Single(Directory.GetDirectories(_dir.Root, second.Metadata.Id, SearchOption.AllDirectories));
        await System.IO.File.AppendAllTextAsync(Path.Combine(generation, "left.jsonl"), "damaged", TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            store.ReadCurrentAsync(first.Metadata.Binding, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(CompareMode.Fast, EndpointSide.Left)]
    [InlineData(CompareMode.Fast, EndpointSide.Right)]
    [InlineData(CompareMode.Checksum, EndpointSide.Left)]
    [InlineData(CompareMode.Checksum, EndpointSide.Right)]
    public async Task ReplacedPresentRootCannotAuthorizeDeletion(CompareMode mode, EndpointSide side)
    {
        var (store, review, original) = Fixture();
        var pair = new FolderPair { Id = original.Id, LeftPath = original.LeftPath, RightPath = original.RightPath,
            SyncMode = SyncMode.TwoWay, CompareMode = mode };
        var ct = TestContext.Current.CancellationToken;
        var left = Document(pair, EndpointSide.Left, File("shared", 'A'));
        var right = Document(pair, EndpointSide.Right, File("shared", 'A'));
        await PublishVerifiedAsync(store, Snapshot(pair, left, right, mode, null), ct);
        var empty = Document(pair, side);
        var replacement = empty with { Header = empty.Header with
        {
            ObservedRoot = empty.Header.ObservedRoot! with { DirectoryIdentity = "new-id" }
        } };
        await Assert.ThrowsAsync<InvalidDataException>(() => review.PrepareAsync(pair, "definition",
            side == EndpointSide.Left ? replacement : left, side == EndpointSide.Right ? replacement : right, null, ct));
        Assert.False((await review.PrepareAsync(pair, "definition", left, right, null, ct)).TwoWayReview!.IsInitialComparison);
    }

    [Fact]
    public async Task DeepComparisonCannotTreatTwoMissingDigestsAsMatchingContent()
    {
        var (_, review, pair) = Fixture();
        var file = File("same-size", 'A') with { Checksum = null, ChecksumAlgorithm = null };
        var left = Document(pair, EndpointSide.Left, file);
        var right = Document(pair, EndpointSide.Right, file);
        var failure = await Assert.ThrowsAsync<InvalidDataException>(() =>
            review.PrepareAsync(pair, "definition", left, right, null, TestContext.Current.CancellationToken));
        Assert.Contains("SHA-256", failure.Message);
    }

    [Fact]
    public async Task UpgradeToChecksumRestartsComparisonAndReplacedVolumeBlocks()
    {
        var (store, review, pair) = Fixture();
        var left = Document(pair, EndpointSide.Left, File("shared", 'A'));
        var right = Document(pair, EndpointSide.Right, File("shared", 'A'));
        var fast = Snapshot(pair, left, right, CompareMode.Fast, null);
        await PublishVerifiedAsync(store, fast, TestContext.Current.CancellationToken);
        var plan = await review.PrepareAsync(pair, "definition", left, right, null, TestContext.Current.CancellationToken);
        Assert.True(plan.TwoWayReview!.IsInitialComparison);
        Assert.Equal(fast.Metadata.Id, plan.TwoWayReview.ExpectedGeneration);

        var replacement = left with { Header = left.Header with
        {
            ObservedRoot = left.Header.ObservedRoot! with { VolumeIdentity = "different-volume" }
        } };
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            review.PrepareAsync(pair, "definition", replacement, right, null, TestContext.Current.CancellationToken));

        var remappedPair = new FolderPair
        {
            Id = pair.Id, LeftPath = Path.Combine(_dir.Root, "new-left"), RightPath = pair.RightPath,
            CompareMode = CompareMode.Checksum, SyncMode = SyncMode.TwoWay
        };
        var remappedPlan = await review.PrepareAsync(remappedPair, "definition",
            Document(remappedPair, EndpointSide.Left, File("shared", 'A')), right, null, TestContext.Current.CancellationToken);
        Assert.True(remappedPlan.TwoWayReview?.IsInitialComparison);
        Assert.Equal(fast.Metadata.Id, remappedPlan.TwoWayReview?.ExpectedGeneration);
    }

    [Fact]
    public async Task ThreeWayReviewCombinesOppositeEditsAndKeepsConflictsExplicit()
    {
        var (store, review, pair) = Fixture();
        var files = new[] { "left-edit", "right-edit", "both", "same-edit", "deleted", "rename-old", "removed", "delete-versus-edit" };
        await PublishVerifiedAsync(store, Snapshot(pair, Document(pair, EndpointSide.Left, files.Select(file => File(file, 'A')).ToArray()),
            Document(pair, EndpointSide.Right, files.Select(file => File(file, 'A')).ToArray()), CompareMode.Checksum, null),
            TestContext.Current.CancellationToken);
        var left = Document(pair, EndpointSide.Left, File("left-edit", 'B'), File("right-edit", 'A'),
            File("both", 'B'), File("same-edit", 'C'), File("rename-new", 'A'));
        var right = Document(pair, EndpointSide.Right, File("left-edit", 'A'), File("right-edit", 'B'),
            File("both", 'C'), File("same-edit", 'C'), File("deleted", 'A'), File("rename-old", 'A'), File("delete-versus-edit", 'B'));
        var plan = await review.PrepareAsync(pair, "definition", left, right, null, TestContext.Current.CancellationToken);
        Assert.False(plan.TwoWayReview?.IsInitialComparison);
        var actions = plan.Actions.ToDictionary(action => action.RelativePath.Value);
        Assert.Equal(EndpointSide.Left, actions["left-edit"].TwoWayReview?.SourceSide);
        Assert.Equal(EndpointSide.Right, actions["right-edit"].TwoWayReview?.SourceSide);
        Assert.True(actions["both"].TwoWayReview?.NeedsResolution);
        Assert.False(actions.ContainsKey("same-edit"));
        Assert.False(actions.ContainsKey("removed"));
        Assert.Equal(SyncActionType.Delete, actions["rename-old"].Type);
        Assert.Equal(SyncActionType.CopyNew, actions["rename-new"].Type);
        Assert.Equal(SyncActionType.Delete, actions["deleted"].Type);
        Assert.True(actions["delete-versus-edit"].TwoWayReview?.NeedsResolution);
        var edited = await review.ReviseAsync(plan,
            [new("deleted", false, nameof(TwoWayChoice.RightToLeft)),
             new("delete-versus-edit", false, nameof(TwoWayChoice.KeepLastModified))], TestContext.Current.CancellationToken);
        Assert.All(edited.Actions.Where(action => action.RelativePath.Value is "deleted" or "delete-versus-edit"),
            action =>
            {
                Assert.Equal(SyncActionType.CopyNew, action.Type);
                Assert.Equal(EndpointSide.Right, action.TwoWayReview?.SourceSide);
            });
        var fabricated = edited with { Actions = edited.Actions.Skip(1).ToArray() };
        await Assert.ThrowsAsync<WizardEngineValidationException>(() => review.ValidateAsync(fabricated, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReviewRemovesMissingRootAndKeepsParentsWhenAFileIsRestored()
    {
        var (store, review, pair) = Fixture();
        var files = new[] { File("sub/restore", 'A'), File("sub/remove", 'A') };
        var left = AddDirectory(Document(pair, EndpointSide.Left, files), "sub");
        var right = AddDirectory(Document(pair, EndpointSide.Right, files), "sub");
        var initial = Snapshot(pair, left, right, CompareMode.Checksum, null);
        await PublishVerifiedAsync(store, initial, TestContext.Current.CancellationToken);
        var absent = MarkAbsent(Document(pair, EndpointSide.Left));
        var plan = await review.PrepareAsync(pair, "definition", absent, right, null, TestContext.Current.CancellationToken);
        Assert.Collection(plan.Actions,
            action => Assert.Equal(RelativeFilePath.ConfiguredRoot, action.RelativePath),
            action => Assert.Equal(SyncActionType.RemoveEmptyDirectory, action.Type),
            action => Assert.Equal(SyncActionType.Delete, action.Type),
            action => Assert.Equal(SyncActionType.Delete, action.Type));
        Assert.Equal(SyncActionType.RemoveEmptyDirectory, plan.Actions[0].Type);
        var changed = await review.ReviseAsync(plan,
            [new("sub/restore", false, nameof(TwoWayChoice.RightToLeft))], TestContext.Current.CancellationToken);
        Assert.Equal(2, changed.Actions.Count(action => action.Type == SyncActionType.CreateDirectory));
        Assert.All(changed.Actions.Where(action => action.Type is SyncActionType.CreateDirectory or SyncActionType.CopyNew),
            action => Assert.Equal(EndpointSide.Right, action.TwoWayReview?.SourceSide));
        Assert.Equal("sub/remove", Assert.Single(changed.Actions, action => action.Type == SyncActionType.Delete).RelativePath.Value);
        Assert.DoesNotContain(changed.Actions, action => action.Type == SyncActionType.RemoveEmptyDirectory);

        var absentRight = MarkAbsent(Document(pair, EndpointSide.Right));
        await PublishVerifiedAsync(store, Snapshot(pair, absent, absentRight, CompareMode.Checksum, initial.Metadata.Id),
            TestContext.Current.CancellationToken);
        var reappeared = await review.PrepareAsync(pair, "definition", absent, Document(pair, EndpointSide.Right),
            null, TestContext.Current.CancellationToken);
        var creation = Assert.Single(reappeared.Actions);
        Assert.Equal(SyncActionType.CreateDirectory, creation.Type);
        Assert.Equal(RelativeFilePath.ConfiguredRoot, creation.RelativePath);
        Assert.Equal(EndpointSide.Right, creation.TwoWayReview?.SourceSide);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AmbiguousCaseOrPathKindCannotBePlanned(bool kindCollision)
    {
        var (_, review, pair) = Fixture();
        var left = Document(pair, EndpointSide.Left, File("song", 'A'));
        var right = kindCollision ? AddDirectory(Document(pair, EndpointSide.Right), "song") :
            Document(pair, EndpointSide.Right, File("SONG", 'A'));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            review.PrepareAsync(pair, "definition", left, right, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void WindowsRootObservationDistinguishesAbsenceFromAnUnavailableDrive()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var fileSystem = new SystemFileSystem();
        var root = Path.Combine(_dir.Root, "pair");
        var absent = fileSystem.ObserveSyncRoot(root);
        Assert.False(absent.Present);
        Directory.CreateDirectory(root);
        var present = fileSystem.ObserveSyncRoot(root);
        Assert.True(present.Present);
        Assert.Equal(absent.PhysicalPath, present.PhysicalPath, ignoreCase: true);
        Assert.Equal(absent.VolumeIdentity, present.VolumeIdentity, ignoreCase: true);
        var drive = Enumerable.Range('D', 'Z' - 'D' + 1).Select(letter => $"{(char)letter}:\\")
            .FirstOrDefault(path => !Directory.Exists(path));
        if (drive is not null)
            Assert.ThrowsAny<IOException>(() => fileSystem.ObserveSyncRoot(Path.Combine(drive, "pair")));
    }

    private (FileTwoWayBaselineStore Store, TwoWayReviewService Review, FolderPair Pair) Fixture()
    {
        var store = new FileTwoWayBaselineStore(_dir.Root);
        return (store, new(store, new SystemClock(), EndpointPathNamespaces.Shared,
            history: new(new FileSystemJobStore(_dir.Root, new SystemClock()), new SystemFileSystem())), new()
        {
            Id = "pair-id", LeftPath = Path.Combine(_dir.Root, "left"), RightPath = Path.Combine(_dir.Root, "right"),
            CompareMode = CompareMode.Checksum, SyncMode = SyncMode.TwoWay
        });
    }

    // The pointer can be visible before report publication. Successful Review fixtures
    // also need the corresponding terminal run, just as the real Orchestrator does.
    private async Task PublishVerifiedAsync(FileTwoWayBaselineStore store, TwoWaySnapshot snapshot, CancellationToken ct)
    {
        var clock = new SystemClock();
        var jobs = new FileSystemJobStore(_dir.Root, clock);
        var binding = snapshot.Metadata.Binding;
        var plan = new SyncPlan
        {
            SchemaVersion = SyncPlan.TwoWaySchemaVersion,
            TwoWayReview = new(Guid.NewGuid().ToString("N"), snapshot.Metadata.PreviousGeneration,
                snapshot.Metadata.PreviousGeneration is null, "fixture", []),
            RunIdCandidate = snapshot.Metadata.SettlementRunId!, JobDefinitionId = binding.JobDefinitionId,
            ReviewedFolderPairId = binding.FolderPairId, SyncMode = SyncMode.TwoWay,
            CompareMode = snapshot.Metadata.CompareMode, LeftRoot = binding.LeftPath, RightRoot = binding.RightPath,
            GeneratedAt = clock.UtcNow, Actions = []
        };
        var proof = new JobExecutionDispatchProof
        {
            ProofId = Guid.NewGuid().ToString("N"), CreatedAt = clock.UtcNow, PlanRevision = PlanRevision.Compute(plan),
            ExecutorKind = JobExecutionDispatchProof.EndpointPreconditionedExecutorKind,
            PlanSafetyProofSatisfied = true, DestinationSpaceProofSatisfied = true
        };
        var job = await jobs.CreateJobAsync(plan, cancellationToken: ct, folderPairId: binding.FolderPairId,
            dispatchProof: proof);
        var report = (await new ReportBuilder(clock).BuildAsync(job, ct)) with
        {
            CompletionRevision = Guid.NewGuid(), TerminalStatus = JobStatus.Completed,
            BaselineGeneration = snapshot.Metadata.Id
        };
        var intent = CompletionEvidence.SettlementDecision(job, report, ct);
        await jobs.WriteCompletionAsync(job, intent, null, ct);
        await store.PublishAsync(snapshot with
        {
            Metadata = snapshot.Metadata with
            {
                SnapshotRevision = intent.SnapshotRevision, SettlementEvidence = intent.EvidenceRevision,
                CompletionRevision = intent.Revision, CompletionSummary = intent.Summary
            }
        }, ct);
        await jobs.WriteReportAsync(job, "report.json", report, new JsonReportWriter(), ct);
        await jobs.WriteCompletionAsync(job, intent, JobActionFailureSummary.None, ct);
    }

    private static TwoWaySnapshot Snapshot(FolderPair pair, ManifestDocument left, ManifestDocument right, CompareMode mode,
        string? previous) => new(new(TwoWaySnapshotMetadata.CurrentVersion, Guid.NewGuid().ToString("N"), previous,
            Guid.NewGuid().ToString("N"), Binding(pair, left, right), mode, Stamp), left, right);

    private static TwoWayPairBinding Binding(FolderPair pair, ManifestDocument left, ManifestDocument right) =>
        new("definition", pair.Id, "", pair.LeftPath, pair.RightPath, left.Header.ObservedRoot!.PhysicalPath,
            right.Header.ObservedRoot!.PhysicalPath, left.Header.ObservedRoot!.VolumeIdentity, right.Header.ObservedRoot!.VolumeIdentity);

    private static ManifestDocument Document(FolderPair pair, EndpointSide side, params ManifestFileEntry[] files)
    {
        var root = side == EndpointSide.Left ? pair.LeftPath : pair.RightPath;
        return new(new ManifestHeader { FolderPairId = pair.Id, RootPath = root,
                ObservedRoot = new(root, $"volume-{side}", true, $"file-id-{side}") }, files, [],
            new ManifestFooter { TotalFiles = files.Length, TotalDirectories = 0, CompletedAt = Stamp });
    }

    private static ManifestDocument AddDirectory(ManifestDocument document, string path) =>
        document with { Directories = [RelativeFilePath.Parse(path)], Footer = document.Footer with { TotalDirectories = 1 } };

    private static ManifestDocument MarkAbsent(ManifestDocument document) => document with
    {
        Header = document.Header with
        {
            ObservedRoot = document.Header.ObservedRoot! with { Present = false, DirectoryIdentity = null }
        }
    };

    private static ManifestFileEntry File(string path, char hash) => new()
    {
        RelativePath = RelativeFilePath.Parse(path), LastModifiedUtc = Stamp, SizeBytes = 5,
        Checksum = new(hash, 64), ChecksumAlgorithm = "SHA-256"
    };
}
