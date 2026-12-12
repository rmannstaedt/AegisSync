namespace AegisSync.Presentation.Tests;

// Verifies profiles view model behavior against its callers' expectations.
public sealed class ProfilesViewModelTests
{
    [Fact]
    public async Task CopySelectedForNewJob_CreatesCopyAndLoadsEditor()
    {
        var client = new FakeOrchestratorControlClient();
        var original = new ProfileDto(
            "1",
            "profile-1",
            "Nightly",
            [new FolderPairDto(
                "photos", "Photos", true,
                @"D:\Photos", @"H:\Photos",
                null, null,
                "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                "ReportOnly", "LeaveUnresolved")],
            []);
        client.Profiles.Add(new ProfileSummaryDto("nightly", @"C:\profiles\nightly.profile.json", "profile-1", "Nightly", 1));
        client.ProfilesByName["nightly"] = original;
        var editor = new ProfileEditorViewModel(client);
        var vm = new ProfilesViewModel(client, editor);

        await vm.RefreshAsync();
        vm.SelectedProfile = vm.Profiles.Single();

        await vm.CopySelectedForNewJobAsync();

        var saved = Assert.Single(client.SaveProfileCalls);
        Assert.Equal("nightly-copy", saved.Name);
        Assert.Equal("profile-1-copy", saved.Profile.Id);
        Assert.Equal("Nightly Copy", saved.Profile.Name);
        Assert.Equal("nightly-copy", editor.ProfileName);
    }

    [Fact]
    public async Task RunWithDeepVerify_RaisesSelectedProfileWithoutQueuingDeepVerificationTask()
    {
        var client = new FakeOrchestratorControlClient();
        client.Profiles.Add(new ProfileSummaryDto("nightly", @"C:\profiles\nightly.profile.json", "profile-1", "Nightly", 1));
        var editor = new ProfileEditorViewModel(client);
        var tasks = new WizardTasksViewModel(client);
        var vm = new ProfilesViewModel(client, editor, tasks);
        ProfileSummaryDto? requested = null;
        vm.RunWithDeepVerifyRequested += (_, profile) => requested = profile;

        await vm.RefreshAsync();
        vm.SelectedProfile = vm.Profiles.Single();

        vm.RunWithDeepVerify();

        Assert.Equal("nightly", requested?.Name);
        Assert.Empty(client.DeepVerificationCalls);
        Assert.Empty(tasks.Tasks);
        Assert.Contains("checksum compare", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }
}
