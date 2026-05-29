namespace AegisSync.Presentation.Tests;

public sealed class SettingsViewModelTests
{
    [Fact]
    public async Task ClearAll_ClearsServiceData()
    {
        var client = new FakeMasterControlClient();
        client.Jobs.Add(new JobSummaryDto(
            "run-1",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            JobStatus.Completed,
            @"C:\jobs\run-1"));
        var vm = new SettingsViewModel(client);
        var cleared = false;
        vm.DataCleared += (_, _) => cleared = true;

        await vm.ClearAllAsync();

        Assert.Equal(1, client.ClearAllDataCalls);
        Assert.True(cleared);
        Assert.Contains("Clear complete", vm.StatusMessage);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task RefreshRuntimeDetails_LoadsHealthFields()
    {
        var client = new FakeMasterControlClient
        {
            Health = new MasterHealth(
                Status: "ok",
                Role: "master",
                Version: "0.7",
                ReadyMarkerSigningEnabled: true,
                MasterId: "local-master",
                EndpointId: "local-endpoint",
                KeyId: "local-dev",
                EndpointJobsFolder: @"C:\Tmp\AegisSync\EndpointJobs",
                ServiceConfigPath: @"C:\ProgramData\AegisSync\Config\service.json",
                ServiceCommandLine: @"AegisSync.Service --role master --pairing-key <redacted>",
                MasterHttpUrl: "http://127.0.0.1:9444",
                SubmitFolder: @"C:\Tmp\AegisSync\Submit",
                JobsRoot: @"C:\Tmp\AegisSync\Jobs",
                ProfilesFolder: @"C:\Tmp\AegisSync\Profiles",
                ScratchFolder: @"C:\Tmp\AegisSync\Scratch",
                DeepVerificationRoot: @"C:\ProgramData\AegisSync\DeepVerification")
        };
        var vm = new SettingsViewModel(
            client,
            new UiRuntimeDetails(
                "http://127.0.0.1:9444",
                @"C:\Users\Ruben\AppData\Roaming\AegisSync\ui-layout.json",
                @"AegisSync.Presentation.Wpf --master-url http://127.0.0.1:9444"));

        await vm.RefreshRuntimeDetailsAsync();

        Assert.Contains("ok", vm.RuntimeStatus);
        Assert.Equal("local-master", vm.RuntimeMasterServer);
        Assert.Equal("local-endpoint", vm.RuntimeEndpointServer);
        Assert.Equal("local-dev", vm.RuntimePairingKey);
        Assert.Equal(@"C:\Tmp\AegisSync\EndpointJobs", vm.RuntimeEndpointJobsFolder);
        Assert.Equal("http://127.0.0.1:9444", vm.RuntimeUiMasterUrl);
        Assert.EndsWith(@"ui-layout.json", vm.RuntimeUiLayoutPath);
        Assert.Contains("--master-url", vm.RuntimeUiCommandLine);
        Assert.Equal("http://127.0.0.1:9444", vm.RuntimeMasterHttpUrl);
        Assert.Equal(@"C:\ProgramData\AegisSync\Config\service.json", vm.RuntimeMasterConfigPath);
        Assert.DoesNotContain("local-dev-pairing-key", vm.RuntimeMasterCommandLine);
        Assert.Equal(@"C:\Tmp\AegisSync\Submit", vm.RuntimeSubmitFolder);
        Assert.Equal(@"C:\Tmp\AegisSync\Jobs", vm.RuntimeJobsRoot);
        Assert.Equal(@"C:\Tmp\AegisSync\Profiles", vm.RuntimeProfilesFolder);
        Assert.Equal(@"C:\Tmp\AegisSync\Scratch", vm.RuntimeScratchFolder);
        Assert.Equal(@"C:\ProgramData\AegisSync\DeepVerification", vm.RuntimeDeepVerificationRoot);
        Assert.Equal(@"C:\Tmp\AegisSync\EndpointJobs\incoming", vm.RuntimeEndpointIncomingFolder);
        Assert.Contains("--role endpoint", vm.RuntimeEndpointEquivalentCommandLine);
        Assert.Contains("--pairing-key <redacted>", vm.RuntimeEndpointEquivalentCommandLine);
        Assert.Equal(@"<destination volume>\.AegisSyncStaging", vm.RuntimeDestinationStagingRoot);
        Assert.Null(vm.RuntimeDetailsErrorMessage);
    }
}
