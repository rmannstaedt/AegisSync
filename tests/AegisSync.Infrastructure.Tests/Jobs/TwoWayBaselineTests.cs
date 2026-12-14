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
        await store.PublishAsync(Snapshot(pair, left, right, mode, null), ct);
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
    public async Task UpgradeToChecksumRestartsComparisonAndReplacedVolumeBlocks()
    {
        var (store, review, pair) = Fixture();
        var left = Document(pair, EndpointSide.Left, File("shared", 'A'));
        var right = Document(pair, EndpointSide.Right, File("shared", 'A'));
        var fast = Snapshot(pair, left, right, CompareMode.Fast, null);
        await store.PublishAsync(fast, TestContext.Current.CancellationToken);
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
        await store.PublishAsync(Snapshot(pair, Document(pair, EndpointSide.Left, files.Select(file => File(file, 'A')).ToArray()),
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
        await store.PublishAsync(initial, TestContext.Current.CancellationToken);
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
        await store.PublishAsync(Snapshot(pair, absent, absentRight, CompareMode.Checksum, initial.Metadata.Id),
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
        return (store, new(store, new SystemClock(), EndpointPathNamespaces.Shared), new()
        {
            Id = "pair-id", LeftPath = Path.Combine(_dir.Root, "left"), RightPath = Path.Combine(_dir.Root, "right"),
            CompareMode = CompareMode.Checksum, SyncMode = SyncMode.TwoWay
        });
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
