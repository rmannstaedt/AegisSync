namespace AegisSync.Presentation.Tests;

// Checks editor choices, pair identity and definition persistence.
public sealed class ProfileEditorViewModelTests
{
    [Fact]
    public void Options_ExposeFriendlyLabelsForStableValues()
    {
        var vm = new ProfileEditorViewModel(new FakeOrchestratorControlClient());

        Assert.Collection(
            vm.SyncModeOptions,
            option => AssertOption(option, "OneWayLeftToRight", "Left to right"),
            option => AssertOption(option, "OneWayRightToLeft", "Right to left"),
            option => AssertOption(option, "TwoWay", "Synchronise"));
        Assert.Collection(
            vm.CompareModeOptions,
            option => AssertOption(option, "Fast", "Fast"),
            option => AssertOption(option, "Checksum", "Checksum"));
        Assert.Collection(
            vm.DeletePolicyOptions,
            option => AssertOption(option, "ReportOnly", "Keep"),
            option => AssertOption(option, "Delete", "Mirror"));

        var pair = new EditableFolderPair { DeletePolicy = "Delete" };
        Assert.Contains("right-only", pair.DeletePolicyToolTip);
        pair.SyncMode = "OneWayRightToLeft";
        Assert.Contains("left-only", pair.DeletePolicyToolTip);
        Assert.Equal("Delete", pair.ToDto().DeletePolicy);
    }

    [Fact]
    public async Task PickLeftForPair_UpdatesRequestedPairOnly()
    {
        var picker = new FakeFolderPicker(@"D:\Picked");
        var vm = new ProfileEditorViewModel(new FakeOrchestratorControlClient(), picker);
        var first = Pair("first", @"D:\First", @"H:\First");
        var second = Pair("second", @"D:\Second", @"H:\Second");
        vm.FolderPairs.Add(first);
        vm.FolderPairs.Add(second);
        vm.SelectedPair = first;

        await vm.PickLeftForPairAsync(second);

        Assert.Equal(@"D:\First", first.LeftPath);
        Assert.Equal(@"D:\Picked", second.LeftPath);
        Assert.Equal("Pick LEFT path for pair", picker.Title);
        Assert.Equal(@"D:\Second", picker.InitialPath);
    }

    [Fact]
    public void MovePair_ReordersFolderPairsAndSelectsMovedPair()
    {
        var vm = new ProfileEditorViewModel(new FakeOrchestratorControlClient());
        var first = Pair("first", @"D:\First", @"H:\First");
        var second = Pair("second", @"D:\Second", @"H:\Second");
        var third = Pair("third", @"D:\Third", @"H:\Third");
        vm.FolderPairs.Add(first);
        vm.FolderPairs.Add(second);
        vm.FolderPairs.Add(third);
        vm.IsDirty = false;

        var moved = vm.MovePair(third, 0);

        Assert.True(moved);
        Assert.Equal(["third", "first", "second"], vm.FolderPairs.Select(p => p.Id).ToArray());
        Assert.Same(third, vm.SelectedPair);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public void MovePair_ReturnsFalse_WhenPairIsAlreadyAtTarget()
    {
        var vm = new ProfileEditorViewModel(new FakeOrchestratorControlClient());
        var pair = Pair("only", @"D:\Only", @"H:\Only");
        vm.FolderPairs.Add(pair);
        vm.IsDirty = false;

        var moved = vm.MovePair(pair, 0);

        Assert.False(moved);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task Save_TreatsProfileFolderPairsAsEnabled()
    {
        var client = new FakeOrchestratorControlClient();
        client.ProfilesByName["photos"] = new ProfileDto(
            "1",
            "profile-1",
            "Photos",
            [new FolderPairDto(
                "photos", "Photos", false,
                @"D:\Photos", @"H:\Photos",
                null, null,
                "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                "ReportOnly", "LeaveUnresolved")],
            []);
        var vm = new ProfileEditorViewModel(client);

        await vm.LoadAsync("photos");
        await vm.SaveAsync();

        var saved = Assert.Single(client.SaveProfileCalls);
        Assert.True(Assert.Single(saved.Profile.FolderPairs).IsEnabled);
        Assert.Equal("ReportOnly", Assert.Single(saved.Profile.FolderPairs).DeletePolicy);
    }

    [Fact]
    public async Task Load_EditSave_TracksDirtyStateAndUsesEachCommittedRevision()
    {
        var client = new FakeOrchestratorControlClient();
        client.ProfilesByName["photos"] = new ProfileDto(
            "1",
            "profile-1",
            "Photos",
            [new FolderPairDto(
                "photos", "Photos", true,
                @"D:\Photos", @"H:\Photos",
                null, null,
                "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                "ReportOnly", "LeaveUnresolved")],
            [],
            Revision: "loaded-revision");
        var vm = new ProfileEditorViewModel(client);

        await vm.LoadAsync("photos");
        Assert.False(vm.IsDirty);
        Assert.False(vm.CanSaveChanges);

        vm.FolderPairs.Single().RightPath = @"H:\Changed";

        Assert.True(vm.IsDirty);
        Assert.True(vm.CanSaveChanges);

        await vm.SaveAsync();

        Assert.False(vm.IsDirty);
        Assert.False(vm.CanSaveChanges);
        Assert.Equal("loaded-revision", Assert.Single(client.SaveProfileCalls).ExpectedRevision);
        var savedRevision = client.ProfilesByName["photos"].Revision;

        vm.FolderPairs.Single().RightPath = @"H:\ChangedAgain";
        await vm.SaveAsync();

        Assert.Equal(savedRevision, client.SaveProfileCalls[1].ExpectedRevision);
    }

    [Fact]
    public async Task LoadCopy_SaveCreatesNewNamedJob()
    {
        var client = new FakeOrchestratorControlClient();
        client.Profiles.Add(new ProfileSummaryDto("photos", @"C:\profiles\photos.profile.json", "photos", "Photos", 1));
        client.ProfilesByName["photos"] = new ProfileDto(
            "1",
            "photos",
            "Photos",
            [new FolderPairDto(
                "photos", "Photos", true,
                @"D:\Photos", @"H:\Photos",
                null, null,
                "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                "ReportOnly", "LeaveUnresolved")],
            []);
        var vm = new ProfileEditorViewModel(client);

        var loaded = await vm.LoadCopyAsync("photos");
        await vm.SaveAsync();

        Assert.True(loaded);
        var saved = Assert.Single(client.SaveProfileCalls);
        Assert.Equal("photos-copy", saved.Name);
        Assert.Equal("Photos copy", saved.Profile.Name);
        Assert.Equal("photos-copy", vm.ProfileName);
    }

    [Fact]
    public async Task NewProfile_SaveUsesVisibleJobNameAsStorageKey()
    {
        var client = new FakeOrchestratorControlClient();
        var vm = new ProfileEditorViewModel(client);
        vm.NewProfile();
        vm.ProfileDisplayName = "Archive job";
        vm.FolderPairs.Single().Id = "archive";
        vm.FolderPairs.Single().DisplayName = "archive";
        vm.FolderPairs.Single().LeftPath = @"D:\Archive";
        vm.FolderPairs.Single().RightPath = @"H:\Archive";

        await vm.SaveAsync();

        var saved = Assert.Single(client.SaveProfileCalls);
        Assert.Equal("archive-job", saved.Name);
        Assert.Equal("Archive job", saved.Profile.Name);
        Assert.Equal("archive-job", vm.ProfileName);
        Assert.Equal("Delete", Assert.Single(saved.Profile.FolderPairs).DeletePolicy);
    }

    [Fact]
    public async Task NewProfile_SynchroniseSavesReviewPolicyAndPreservesTheOtherPairsMirrorChoice()
    {
        var client = new FakeOrchestratorControlClient();
        var vm = new ProfileEditorViewModel(client);
        vm.NewProfile();
        vm.ProfileDisplayName = "Photos";
        var synchronise = Assert.Single(vm.FolderPairs);
        synchronise.LeftPath = @"D:\Photos";
        synchronise.RightPath = @"H:\Photos";
        synchronise.SyncMode = "TwoWay";
        var mirror = Pair("backup", @"D:\Backup", @"H:\Backup");
        mirror.DeletePolicy = "Delete";
        vm.FolderPairs.Add(mirror);

        Assert.Contains("Review", synchronise.DeletePolicyToolTip);
        await vm.SaveAsync();

        Assert.Collection(Assert.Single(client.SaveProfileCalls).Profile.FolderPairs,
            pair =>
            {
                Assert.Equal("TwoWay", pair.SyncMode);
                Assert.Equal("ReportOnly", pair.DeletePolicy);
            },
            pair => Assert.Equal("Delete", pair.DeletePolicy));
    }

    [Fact]
    public void NewProfile_ExplainsWhyOkIsDisabled()
    {
        var vm = new ProfileEditorViewModel(new FakeOrchestratorControlClient());

        vm.NewProfile();

        Assert.False(vm.CanSave);
        Assert.True(vm.HasSaveRequirementMessage);
        Assert.Equal("Enter a job name to enable OK.", vm.SaveRequirementMessage);

        vm.ProfileDisplayName = "Archive job";

        Assert.False(vm.CanSave);
        Assert.Equal("Complete the left and right paths for every folder pair.", vm.SaveRequirementMessage);
    }

    private static EditableFolderPair Pair(string id, string left, string right) => new()
    {
        Id = id,
        DisplayName = id,
        LeftPath = left,
        RightPath = right
    };

    private static void AssertOption(EditorChoiceOption option, string value, string label)
    {
        Assert.Equal(value, option.Value);
        Assert.Equal(label, option.Label);
    }

    // Provides a controllable folder picker so the test can exercise its caller in isolation.
    private sealed class FakeFolderPicker(string pickedPath) : IFolderPicker
    {
        public string? Title { get; private set; }
        public string? InitialPath { get; private set; }

        public Task<string?> PickFolderAsync(string? title = null, string? initialPath = null)
        {
            Title = title;
            InitialPath = initialPath;
            return Task.FromResult<string?>(pickedPath);
        }
    }
}
