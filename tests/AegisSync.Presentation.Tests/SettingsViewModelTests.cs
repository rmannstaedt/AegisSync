namespace AegisSync.Presentation.Tests;

// Checks configuration edits and cleanup preview selection.
public sealed class SettingsViewModelTests
{
    [Fact]
    public async Task RefreshClearAllPreview_LoadsExactPreviewRows()
    {
        var client = new FakeOrchestratorControlClient
        {
            ClearAllDataPreview = new ClearAllDataPreviewDto(
            [
                new ClearDataPathPreviewDto(
                    "Submit queue",
                    @"C:\submit",
                    "SubmitQueue",
                    "OwnedArtifactsOnly",
                    "WouldDelete",
                    WasPresent: true,
                    [
                        new ClearDataPreviewEntryDto(@"C:\submit\queued.submit.json", "File"),
                        new ClearDataPreviewEntryDto(@"C:\submit\failed-submissions", "Directory")
                    ])
            ], "reviewed-preview")
        };
        var vm = new SettingsViewModel(client);

        await vm.RefreshClearAllPreviewAsync();

        Assert.Equal(1, client.PreviewClearAllDataCalls);
        Assert.Equal("Submit queue", Assert.Single(vm.ClearAllPreviewTargets).Name);
        Assert.Equal(2, vm.ClearAllPreviewEntryCount);
        Assert.Contains("2 files/folders", vm.ClearAllPreviewSummary);
        Assert.Contains(vm.ClearAllPreviewEntries, e => e.Path == @"C:\submit\queued.submit.json" && e.Kind == "File");
        Assert.Contains(vm.ClearAllPreviewEntries, e =>
            e.Path == @"C:\submit\failed-submissions" &&
            e.Kind == "Folder" &&
            e.TargetKind == "SubmitQueue");
    }

    [Fact]
    public async Task RefreshSelectedClearPreview_FiltersToSelectedTargetKinds()
    {
        var client = new FakeOrchestratorControlClient
        {
            ClearAllDataPreview = new ClearAllDataPreviewDto(
            [
                new ClearDataPathPreviewDto(
                    "Jobs",
                    @"C:\jobs",
                    "JobsRoot",
                    "OwnedArtifactsOnly",
                    "WouldDelete",
                    WasPresent: true,
                    [new ClearDataPreviewEntryDto(@"C:\jobs\run-1", "Directory")]),
                new ClearDataPathPreviewDto(
                    "Profiles",
                    @"C:\profiles",
                    "Profiles",
                    "OwnedArtifactsOnly",
                    "WouldDelete",
                    WasPresent: true,
                    [new ClearDataPreviewEntryDto(@"C:\profiles\photos.profile.json", "File")])
            ], "reviewed-preview")
        };
        var vm = new SettingsViewModel(client);

        await vm.RefreshSelectedClearPreviewAsync(["JobsRoot"]);

        var target = Assert.Single(vm.ClearAllPreviewTargets);
        Assert.Equal("Jobs", target.Name);
        Assert.Equal("JobsRoot", target.Kind);
        Assert.True(target.IsSelected);
        Assert.Equal(@"C:\jobs\run-1", Assert.Single(vm.ClearAllPreviewEntries).Path);
        Assert.Equal(["JobsRoot"], Assert.Single(client.PreviewClearAllDataTargetKindCalls));
    }

    [Fact]
    public async Task ClearSelected_ClearsOnlySelectedTargetKinds()
    {
        var client = new FakeOrchestratorControlClient
        {
            ClearAllDataPreview = new ClearAllDataPreviewDto(
            [
                new ClearDataPathPreviewDto(
                    "Jobs",
                    @"C:\jobs",
                    "JobsRoot",
                    "OwnedArtifactsOnly",
                    "WouldDelete",
                    WasPresent: true,
                    [new ClearDataPreviewEntryDto(@"C:\jobs\run-1", "Directory")]),
                new ClearDataPathPreviewDto(
                    "Profiles",
                    @"C:\profiles",
                    "Profiles",
                    "OwnedArtifactsOnly",
                    "WouldDelete",
                    WasPresent: true,
                    [new ClearDataPreviewEntryDto(@"C:\profiles\photos.profile.json", "File")])
            ], "reviewed-preview")
        };
        var vm = new SettingsViewModel(client);

        await vm.RefreshSelectedClearPreviewAsync(["Profiles"]);
        await vm.ClearConfirmedAsync(["Profiles"], vm.ClearPreviewRevision);

        Assert.Equal(1, client.ClearAllDataCalls);
        Assert.Equal(["Profiles"], Assert.Single(client.ClearAllDataTargetKindCalls));
        Assert.Equal(2, client.PreviewClearAllDataCalls);
        Assert.Equal(["Profiles"], Assert.Single(client.PreviewClearAllDataTargetKindCalls));
        Assert.Equal("reviewed-preview", Assert.Single(client.ClearPreviewRevisions));
        Assert.Contains("Removed 1 setup-data item", vm.StatusMessage);
    }

    [Fact]
    public async Task Confirmation_UsesTheShownRevisionWhenAPreviewRefreshes()
    {
        var client = new FakeOrchestratorControlClient();
        var vm = new SettingsViewModel(client);
        await vm.RefreshClearAllPreviewAsync();
        var displayedRevision = vm.ClearPreviewRevision;
        client.ClearAllDataPreview = client.ClearAllDataPreview with { Revision = "new-revision" };
        await vm.RefreshClearAllPreviewAsync();

        await vm.ClearConfirmedAsync([], displayedRevision);

        Assert.Equal(0, client.ClearAllDataCalls);
        Assert.Contains("Refresh the preview", vm.ErrorMessage);
    }

    [Fact]
    public async Task ClearAll_SummarizesSkippedRejectedAndReasonedTargets()
    {
        var client = new FakeOrchestratorControlClient
        {
            ClearAllDataResult = new ClearAllDataResultDto(
            [
                new ClearDataPathResultDto(
                    "Scratch",
                    @"C:\scratch",
                    WasPresent: true,
                    DeletedEntries: 2,
                    Status: "Cleared",
                    Reason: "Owned root contains unrecognized entries; the root folder will be kept."),
                new ClearDataPathResultDto(
                    "Submit queue",
                    @"C:\submit",
                    WasPresent: true,
                    DeletedEntries: 0,
                    Status: "Skipped",
                    Reason: "No owned AegisSync artifacts were found."),
                new ClearDataPathResultDto(
                    "Profiles",
                    @"C:\profiles",
                    WasPresent: false,
                    DeletedEntries: 0,
                    Status: "Rejected",
                    Reason: "Broad system or user roots are not reset targets.")
            ])
        };
        var vm = new SettingsViewModel(client);

        await vm.RefreshClearAllPreviewAsync();
        await vm.ClearAllAsync();

        Assert.Contains("Removed 2 setup-data items", vm.StatusMessage);
        Assert.Contains("Skipped 1 reset area: Submit queue", vm.StatusMessage);
        Assert.Contains("Rejected 1 reset area: Profiles", vm.StatusMessage);
        Assert.Contains("Scratch: Owned root contains unrecognized entries", vm.StatusMessage);
        Assert.Contains("Profiles: Broad system or user roots are not reset targets", vm.StatusMessage);
    }

    [Fact]
    public void ClearDataPreviewTarget_ScratchHelpText_ExplainsScope()
    {
        var target = new ClearDataPreviewTargetRowViewModel(new ClearDataPathPreviewDto(
            "Scratch",
            @"C:\scratch",
            "WizardScratch",
            "OwnedArtifactsOnly",
            "WouldDelete",
            WasPresent: true,
            [new ClearDataPreviewEntryDto(@"C:\scratch\run.manifest.jsonl", "File")]));

        Assert.Contains("manifest", target.HelpText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("plan", target.HelpText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("previous scan inventories disappear", target.HelpText);
        Assert.Contains("prepared review plans disappear", target.HelpText);
        Assert.Contains("task history and task result artifacts disappear", target.HelpText);
        Assert.Contains("Does not remove: unrelated scratch files.", target.HelpText);
    }

    [Fact]
    public void ClearDataPreviewTarget_SubmitQueueHelpText_ExplainsApplicationEffect()
    {
        var target = new ClearDataPreviewTargetRowViewModel(new ClearDataPathPreviewDto(
            "Submit queue",
            @"C:\submit",
            "SubmitQueue",
            "OwnedArtifactsOnly",
            "WouldDelete",
            WasPresent: true,
            [new ClearDataPreviewEntryDto(@"C:\submit\queued.submit.json", "File")]));

        Assert.Contains("Pending submissions disappear", target.HelpText);
        Assert.Contains("not resumed from those files", target.HelpText);
        Assert.Contains("failure details are no longer available", target.HelpText);
        Assert.Contains("Does not remove: saved job definitions", target.HelpText);
    }

    [Fact]
    public void ClearDataPreviewTarget_JobsHelpText_ExplainsApplicationEffect()
    {
        var target = new ClearDataPreviewTargetRowViewModel(new ClearDataPathPreviewDto(
            "Jobs",
            @"C:\jobs",
            "JobsRoot",
            "OwnedArtifactsOnly",
            "WouldDelete",
            WasPresent: true,
            [new ClearDataPreviewEntryDto(@"C:\jobs\run-1\job.json", "File")]));

        Assert.Contains("orchestrator run history folders", target.HelpText);
        Assert.Contains("run history disappears from the Runs pane", target.HelpText);
        Assert.Contains("job totals/latest-run summaries", target.HelpText);
        Assert.Contains("fresh baseline comparison", target.HelpText);
        Assert.Contains("Saved named jobs remain on the Jobs page", target.HelpText);
        Assert.Contains("Does not remove: saved job definitions", target.HelpText);
    }

    [Fact]
    public void ClearDataPreviewTarget_EndpointJobsHelpText_ExplainsApplicationEffect()
    {
        var target = new ClearDataPreviewTargetRowViewModel(new ClearDataPathPreviewDto(
            "Endpoint work",
            @"C:\endpoint-jobs",
            "EndpointJobsRoot",
            "OwnedArtifactsOnly",
            "WouldDelete",
            WasPresent: true,
            [new ClearDataPreviewEntryDto(@"C:\endpoint-jobs\incoming\job.endpoint-work.json", "File")]));

        Assert.Contains("will not be processed from those files", target.HelpText);
        Assert.Contains("orchestrator/UI can no longer inspect", target.HelpText);
        Assert.Contains("no longer available for troubleshooting", target.HelpText);
        Assert.Contains("Does not run endpoint commands", target.HelpText);
    }

    [Fact]
    public void ClearDataPreviewTarget_ProfilesHelpText_ExplainsApplicationEffect()
    {
        var target = new ClearDataPreviewTargetRowViewModel(new ClearDataPathPreviewDto(
            "Profiles",
            @"C:\profiles",
            "Profiles",
            "OwnedArtifactsOnly",
            "WouldDelete",
            WasPresent: true,
            [new ClearDataPreviewEntryDto(@"C:\profiles\photos.profile.json", "File")]));

        Assert.Contains("Named jobs disappear from the Jobs page", target.HelpText);
        Assert.Contains("run, edited, copied, or deep-verified", target.HelpText);
        Assert.Contains("Existing run history and reports are not deleted", target.HelpText);
        Assert.Contains("Does not remove: source/destination folders", target.HelpText);
    }

    [Fact]
    public void ClearDataPreviewTarget_DeepVerificationReportsHelpText_ExplainsApplicationEffect()
    {
        var target = new ClearDataPreviewTargetRowViewModel(new ClearDataPathPreviewDto(
            "Deep verification reports",
            @"C:\deep-verification",
            "DeepVerificationReports",
            "OwnedRootContents",
            "WouldDelete",
            WasPresent: true,
            [new ClearDataPreviewEntryDto(@"C:\deep-verification\run-1", "Directory")]));

        Assert.Contains("report files disappear", target.HelpText);
        Assert.Contains("can no longer be opened from the UI", target.HelpText);
        Assert.Contains("report links can point to removed files", target.HelpText);
        Assert.Contains("regenerate fresh reports", target.HelpText);
        Assert.Contains("Does not remove: saved job definitions", target.HelpText);
        Assert.Contains("root folder may also be removed", target.HelpText);
    }

    [Fact]
    public async Task ClearAll_ClearsServiceData()
    {
        var client = new FakeOrchestratorControlClient();
        client.Jobs.Add(new JobSummaryDto(
            "run-1",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            JobStatus.Completed,
            @"C:\jobs\run-1"));
        var vm = new SettingsViewModel(client);
        var cleared = false;
        vm.DataCleared += (_, _) => cleared = true;

        await vm.RefreshClearAllPreviewAsync();
        await vm.ClearAllAsync();

        Assert.Equal(1, client.ClearAllDataCalls);
        Assert.Equal(2, client.PreviewClearAllDataCalls);
        Assert.True(cleared);
        Assert.Contains("Clear complete", vm.StatusMessage);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task RefreshRuntimeDetails_LoadsHealthFields()
    {
        var client = new FakeOrchestratorControlClient
        {
            Health = new OrchestratorHealth(
                Status: "ok",
                Role: "orchestrator",
                Version: "0.94 beta",
                OrchestratorId: "local-orchestrator",
                EndpointId: "local-endpoint",
                KeyId: "local-dev",
                ServiceConfigPath: @"C:\ProgramData\AegisSync\Config\service.json",
                ServiceCommandLine: @"AegisSync.Service --role orchestrator --pairing-key <redacted>",
                SubmitFolder: @"C:\Tmp\AegisSync\Submit",
                JobsRoot: @"C:\Tmp\AegisSync\Jobs",
                ProfilesFolder: @"C:\Tmp\AegisSync\Profiles",
                ScratchFolder: @"C:\Tmp\AegisSync\Scratch",
                DeepVerificationRoot: @"C:\ProgramData\AegisSync\DeepVerification",
                EndpointJobRoots: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["firebird"] = @"C:\Tmp\AegisSync\FirebirdEndpointJobs",
                    ["aegis"] = @"C:\Tmp\AegisSync\AegisEndpointJobs"
                },
                ExecutionMode: "EndpointWork")
        };
        var vm = new SettingsViewModel(
            client,
            new UiRuntimeDetails(
                "http://127.0.0.1:9444",
                @"C:\Users\Ruben\AppData\Roaming\AegisSync\ui-layout.json",
                @"C:\Users\Ruben\AppData\Roaming\AegisSync\crash.log",
                @"C:\Users\Ruben\AppData\Local\AegisSync\logs\aegissync-ui.log",
                @"AegisSync.Presentation.Wpf --orchestrator-url http://127.0.0.1:9444"));

        await vm.RefreshRuntimeDetailsAsync();

        Assert.Contains("ok", vm.RuntimeStatus);
        Assert.Equal("Endpoint work", vm.RuntimeExecutionMode);
        Assert.Equal("local-orchestrator", vm.RuntimeOrchestratorServer);
        Assert.Equal("local-endpoint", vm.RuntimeEndpointServer);
        Assert.Equal("local-dev", vm.RuntimePairingKey);
        Assert.Contains(@"firebird: C:\Tmp\AegisSync\FirebirdEndpointJobs", vm.RuntimeEndpointJobRoots);
        Assert.Contains(@"aegis: C:\Tmp\AegisSync\AegisEndpointJobs", vm.RuntimeEndpointJobRoots);
        Assert.Equal("http://127.0.0.1:9444", vm.RuntimeUiOrchestratorUrl);
        Assert.EndsWith(@"ui-layout.json", vm.RuntimeUiLayoutPath);
        Assert.EndsWith(@"crash.log", vm.RuntimeUiCrashLogPath);
        Assert.EndsWith(@"aegissync-ui.log", vm.RuntimeUiRuntimeLogPath);
        Assert.Contains("--orchestrator-url", vm.RuntimeUiCommandLine);
        Assert.Equal("http://127.0.0.1:9444", vm.RuntimeOrchestratorHttpUrl);
        Assert.Equal(@"C:\ProgramData\AegisSync\Config\service.json", vm.RuntimeOrchestratorConfigPath);
        Assert.DoesNotContain("local-dev-pairing-key", vm.RuntimeOrchestratorCommandLine);
        Assert.Equal(@"C:\Tmp\AegisSync\Submit", vm.RuntimeSubmitFolder);
        Assert.Equal(@"C:\Tmp\AegisSync\Jobs", vm.RuntimeJobsRoot);
        Assert.Equal(@"C:\Tmp\AegisSync\Profiles", vm.RuntimeProfilesFolder);
        Assert.Equal(@"C:\Tmp\AegisSync\Scratch", vm.RuntimeScratchFolder);
        Assert.Equal(@"C:\ProgramData\AegisSync\DeepVerification", vm.RuntimeDeepVerificationRoot);
        Assert.Contains("--role endpoint", vm.RuntimeEndpointEquivalentCommandLine);
        Assert.Contains("--endpoint-id firebird", vm.RuntimeEndpointEquivalentCommandLine);
        Assert.Contains("--endpoint-id aegis", vm.RuntimeEndpointEquivalentCommandLine);
        Assert.Contains("--orchestrator-id local-orchestrator", vm.RuntimeEndpointEquivalentCommandLine);
        Assert.Contains("--pairing-key <redacted>", vm.RuntimeEndpointEquivalentCommandLine);
        Assert.Equal(@"<destination volume>\.AegisSyncStaging", vm.RuntimeDestinationStagingRoot);
        Assert.Null(vm.RuntimeDetailsErrorMessage);
    }

    [Fact]
    public async Task LoadConfiguration_PopulatesEditableFields()
    {
        var client = new FakeOrchestratorControlClient
        {
            Configuration = new RuntimeConfigurationDto
            {
                PlanSafety = new PlanSafetyGuardOptions
                {
                    MinimumActionCountForNewExtensionWave = 125,
                    MaximumSingleExtensionNewFileRatio = 0.60
                },
                DestinationSpace = new DestinationSpaceSchedulerOptions
                {
                    MinimumFreeBytes = 64L * 1024 * 1024
                },
                UserInterface = new UserInterfaceOptions
                {
                    PlayCompletionSounds = false
                }
            }
        };
        var vm = new SettingsViewModel(client);
        RuntimeConfigurationDto? changed = null;
        vm.ConfigurationChanged += (_, config) => changed = config;

        await vm.LoadConfigurationAsync();

        Assert.Equal(1, client.GetConfigurationCalls);
        Assert.Equal(125, vm.MinimumActionCountForNewExtensionWave);
        Assert.Equal(60, vm.MaximumSingleExtensionNewFileRatioPercent);
        Assert.Equal(64, vm.DestinationMinimumFreeMiB);
        Assert.False(vm.PlayCompletionSounds);
        Assert.NotNull(changed);
        Assert.False(vm.HasConfigurationStatusMessage);
    }

    [Fact]
    public async Task WaitSettingsKeepIndependentValuesAndAllowZeroMinutes()
    {
        var client = new FakeOrchestratorControlClient();
        var vm = new SettingsViewModel(client);
        await vm.LoadConfigurationAsync();
        Assert.Equal("10", vm.FileLockMinutes);
        Assert.Equal("2", vm.TransferRecordMinutes);
        Assert.Equal("2", vm.JobRecordMinutes);
        Assert.Equal("5", vm.PreparationPickupMinutes);
        Assert.Equal("2", vm.StalledEndpointMinutes);
        foreach (var invalid in new[] { "-1", "3.5", "2,5", "unknown", "" })
        {
            vm.FileLockMinutes = invalid;
            await vm.SaveConfigurationAsync();
            Assert.NotNull(vm.ConfigurationErrorMessage);
            Assert.Empty(client.UpdateConfigurationCalls);
        }
        vm.FileLockMinutes = "0";
        vm.TransferRecordMinutes = "1";
        vm.JobRecordMinutes = "2";
        vm.PreparationPickupMinutes = "3";
        vm.StalledEndpointMinutes = "4";
        await vm.SaveConfigurationAsync();
        Assert.Equal(new WaitLimits(0, 1, 2, 3, 4), Assert.Single(client.UpdateConfigurationCalls).Waits);
    }

    [Fact]
    public async Task RecoverySettingDefaultsTo24AllowsZeroAndRejectsFractionalOrNegativeHours()
    {
        var client = new FakeOrchestratorControlClient();
        var vm = new SettingsViewModel(client);
        await vm.LoadConfigurationAsync();
        Assert.Equal("24", vm.RecoveryHours);
        foreach (var invalid in new[] { "-1", "1.5", "1,5", "abc", "" })
        {
            vm.RecoveryHours = invalid;
            await vm.SaveConfigurationAsync();
            Assert.NotNull(vm.ConfigurationErrorMessage);
            Assert.Empty(client.UpdateConfigurationCalls);
        }
        vm.RecoveryHours = "0";
        await vm.SaveConfigurationAsync();
        Assert.Equal(0, Assert.Single(client.UpdateConfigurationCalls).RecoveryHours);
        vm.ResetConfigurationDefaults();
        Assert.Equal("24", vm.RecoveryHours);
    }

    [Fact]
    public async Task SaveConfiguration_SendsValidatedConfiguration()
    {
        var client = new FakeOrchestratorControlClient();
        var vm = new SettingsViewModel(client)
        {
            MinimumActionCountForOverwriteWave = 30,
            MaximumOverwriteRatioPercent = 75,
            MaximumOverwriteBytesGiB = 512,
            MinimumActionCountForNewExtensionWave = 200,
            MaximumSingleExtensionNewFileRatioPercent = 95,
            MinimumActionCountForSameSizeOverwriteWave = 75,
            MaximumSameSizeOverwriteRatioPercent = 70,
            DestinationMinimumFreeMiB = 128,
            PlayCompletionSounds = false
        };

        await vm.SaveConfigurationAsync();

        var saved = Assert.Single(client.UpdateConfigurationCalls);
        Assert.Equal(200, saved.PlanSafety.MinimumActionCountForNewExtensionWave);
        Assert.Equal(0.95, saved.PlanSafety.MaximumSingleExtensionNewFileRatio);
        Assert.Equal(512L * 1024 * 1024 * 1024, saved.PlanSafety.MaximumOverwriteBytes);
        Assert.Equal(128L * 1024 * 1024, saved.DestinationSpace.MinimumFreeBytes);
        Assert.False(saved.UserInterface.PlayCompletionSounds);
        Assert.Contains("active", vm.ConfigurationStatusMessage);
        Assert.Null(vm.ConfigurationErrorMessage);
    }

    [Fact]
    public async Task SaveConfiguration_AllowsZeroDisabledGuardValues()
    {
        var client = new FakeOrchestratorControlClient();
        var vm = new SettingsViewModel(client)
        {
            MinimumActionCountForOverwriteWave = 0,
            MaximumOverwriteRatioPercent = 0,
            MaximumOverwriteBytesGiB = 0,
            MinimumActionCountForNewExtensionWave = 0,
            MaximumSingleExtensionNewFileRatioPercent = 0,
            MinimumActionCountForSameSizeOverwriteWave = 0,
            MaximumSameSizeOverwriteRatioPercent = 0,
            DestinationMinimumFreeMiB = 0
        };

        await vm.SaveConfigurationAsync();

        var saved = Assert.Single(client.UpdateConfigurationCalls);
        Assert.Equal(0, saved.PlanSafety.MinimumActionCountForOverwriteWave);
        Assert.Equal(0, saved.PlanSafety.MaximumOverwriteRatio);
        Assert.Equal(0, saved.PlanSafety.MaximumOverwriteBytes);
        Assert.Equal(0, saved.PlanSafety.MinimumActionCountForNewExtensionWave);
        Assert.Equal(0, saved.PlanSafety.MaximumSingleExtensionNewFileRatio);
        Assert.Equal(0, saved.PlanSafety.MinimumActionCountForSameSizeOverwriteWave);
        Assert.Equal(0, saved.PlanSafety.MaximumSameSizeOverwriteRatio);
        Assert.Equal(0, saved.DestinationSpace.MinimumFreeBytes);
        Assert.Null(vm.ConfigurationErrorMessage);
    }

    [Fact]
    public void ResetConfigurationDefaults_PopulatesDefaultsWithoutSaving()
    {
        var client = new FakeOrchestratorControlClient();
        var vm = new SettingsViewModel(client)
        {
            MinimumActionCountForNewExtensionWave = 200,
            MaximumSingleExtensionNewFileRatioPercent = 95,
            DestinationMinimumFreeMiB = 128,
            PlayCompletionSounds = false
        };
        var notified = false;
        vm.ConfigurationChanged += (_, _) => notified = true;

        vm.ResetConfigurationDefaults();

        Assert.Equal(50, vm.MinimumActionCountForNewExtensionWave);
        Assert.Equal(80, vm.MaximumSingleExtensionNewFileRatioPercent);
        Assert.Equal(1, vm.DestinationMinimumFreeMiB);
        Assert.True(vm.PlayCompletionSounds);
        Assert.Empty(client.UpdateConfigurationCalls);
        Assert.False(notified);
        Assert.Contains("Press Save", vm.ConfigurationStatusMessage);
    }
}
