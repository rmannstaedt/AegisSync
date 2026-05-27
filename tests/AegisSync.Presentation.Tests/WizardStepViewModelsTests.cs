namespace AegisSync.Presentation.Tests;

public sealed class WizardStepViewModelsTests
{
    [Fact]
    public async Task PreflightStep_RunWithErrors_BlocksAdvance()
    {
        var client = new FakeMasterControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto(
                [new PreflightIssueDto("Error", "MISSING", "left path missing", "L")])
        };
        var vm = new PreflightStepViewModel(client);
        await vm.RunAsync(new WizardPair { LeftPath = "L", RightPath = "R" });

        Assert.Single(vm.Issues);
        Assert.Equal(1, vm.ErrorCount);
        Assert.True(vm.HasRun);
        Assert.False(vm.CanAdvance);
        Assert.True(vm.HasIssues);
        Assert.Contains("error to fix", vm.PreflightStatusText);
        Assert.Contains("Fix the item below", vm.PreflightGuidanceText);
    }

    [Fact]
    public async Task PreflightStep_RunWithoutErrors_AllowsAdvance()
    {
        var client = new FakeMasterControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto(
                [new PreflightIssueDto("Info", "INFO", "informational", null)])
        };
        var vm = new PreflightStepViewModel(client);
        await vm.RunAsync(new WizardPair { LeftPath = "L", RightPath = "R" });

        Assert.True(vm.CanAdvance);
        Assert.Equal(0, vm.ErrorCount);
        Assert.Equal(1, vm.InfoCount);
        Assert.True(vm.HasIssues);
        Assert.Equal("OK to proceed.", vm.PreflightStatusText);
        Assert.Equal("No blocking problems were found.", vm.PreflightGuidanceText);
    }

    [Fact]
    public async Task CompareStep_Run_ChainsScanLeftScanRightPlan()
    {
        var client = new FakeMasterControlClient
        {
            PlanResultFactory = req => new PlanResultDto(
                PlanPath: "/tmp/out.plan.json",
                LeftRoot: "L", RightRoot: "R",
                SyncMode: req.SyncMode, CompareMode: req.CompareMode,
                TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
                TotalCopyBytes: 10,
                Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "OnlyInLeft", 10)])
        };
        var vm = new CompareStepViewModel(client);
        await vm.RunAsync(new WizardPair
        {
            LeftPath = @"C:\L", RightPath = @"C:\R",
            SyncMode = SyncMode.OneWayLeftToRight, CompareMode = CompareMode.Checksum
        });

        Assert.Equal(2, client.ScanCalls.Count);
        Assert.True(client.ScanCalls[0].Hash);
        Assert.Equal(@"C:\L", client.ScanCalls[0].Folder);
        Assert.Equal(@"C:\R", client.ScanCalls[1].Folder);
        Assert.False(client.ScanCalls[0].AllowMissingAsEmpty);
        Assert.True(client.ScanCalls[1].AllowMissingAsEmpty);
        Assert.Single(client.PlanCalls);
        Assert.Equal("OneWayLeftToRight", client.PlanCalls[0].SyncMode);
        Assert.True(vm.HasResult);
        Assert.Equal("/tmp/out.plan.json", vm.PlanResult!.PlanPath);
        Assert.True(vm.HasPlannedActions);
        Assert.False(vm.HasNoActions);
        Assert.Contains("1 action", vm.PlanStatusText);
    }

    [Fact]
    public async Task CompareStep_Run_ZeroActionPlan_ShowsNoChangesMessage()
    {
        var client = new FakeMasterControlClient();
        var vm = new CompareStepViewModel(client);

        await vm.RunAsync(new WizardPair
        {
            LeftPath = @"C:\L", RightPath = @"C:\R",
            SyncMode = SyncMode.OneWayLeftToRight, CompareMode = CompareMode.Checksum
        });

        Assert.True(vm.HasResult);
        Assert.True(vm.HasNoActions);
        Assert.False(vm.HasPlannedActions);
        Assert.Equal("No changes found.", vm.PlanStatusText);
        Assert.Contains("no plan review needed", vm.PlanGuidanceText);
    }

    [Fact]
    public async Task CompareStep_FastCompareMode_RunsScansWithoutHash()
    {
        var client = new FakeMasterControlClient();
        var vm = new CompareStepViewModel(client);
        await vm.RunAsync(new WizardPair
        {
            LeftPath = "L", RightPath = "R",
            SyncMode = SyncMode.OneWayLeftToRight, CompareMode = CompareMode.Fast
        });
        Assert.All(client.ScanCalls, c => Assert.False(c.Hash));
    }

    [Fact]
    public void PlanReviewStep_Load_PopulatesActionsAndSummary()
    {
        var vm = new PlanReviewStepViewModel();
        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 2, CopyNew: 1, CopyOverwrite: 1, Verify: 0, Report: 0,
            TotalCopyBytes: 12345,
            Actions:
            [
                new PlanActionDto("act-0001", "a.bin", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "b.bin", "CopyOverwrite", "Different", 12245)
            ]));

        Assert.True(vm.HasPlan);
        Assert.Equal(2, vm.Actions.Count);
        Assert.Equal(2, vm.FilteredActions.Count);
        Assert.Contains("Copy new=1", vm.Summary);
        Assert.Contains("Overwrite=1", vm.Summary);
        Assert.Equal(2, vm.AllCount);
        Assert.Equal(1, vm.CopyNewCount);
        Assert.Equal(1, vm.CopyOverwriteCount);
        Assert.Contains("Showing 2", vm.Statistics);
        Assert.Contains("include=2", vm.Statistics);
        Assert.Contains(vm.DecisionFilters, d => d.Value == "Process" && d.Label.Contains("Include"));
        Assert.False(vm.HasSafetyWarning);
        Assert.False(vm.IsApproved);
        Assert.True(vm.HasActions);
        Assert.False(vm.HasNoActions);
        Assert.False(vm.CanAdvance);
        Assert.Contains("left to right", vm.RunDirectionText);
        Assert.Contains("not a two-way", vm.RunDirectionText);

        vm.IsApproved = true;

        Assert.True(vm.IsApproved);
        Assert.True(vm.CanAdvance);
    }

    [Fact]
    public void PlanReviewStep_Load_ZeroActionPlan_AllowsAdvanceWithoutApproval()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 0, CopyNew: 0, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 0,
            Actions: []));

        Assert.True(vm.HasPlan);
        Assert.False(vm.HasActions);
        Assert.True(vm.HasNoActions);
        Assert.True(vm.CanAdvance);
        Assert.False(vm.IsApproved);
        Assert.Equal("No changes found.", vm.ReviewStatusText);
        Assert.Contains("nothing to approve", vm.ReviewGuidanceText);
        Assert.Equal("No approval needed", vm.ApprovalHeading);
    }

    [Fact]
    public void PlanReviewStep_Load_SurfacesSuspiciousBatchWarning()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 50, CopyNew: 50, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 5000,
            Actions: Enumerable.Range(1, 50)
                .Select(i => new PlanActionDto(
                    $"act-{i:0000}",
                    $"photos/photo-{i:0000}.jpg",
                    "CopyNew",
                    "OnlyInLeft",
                    100))
                .ToArray()));

        Assert.True(vm.HasSafetyWarning);
        Assert.Contains("SUSPICIOUS_NEW_EXTENSION_WAVE", vm.SafetyWarningText);
    }

    [Fact]
    public void PlanActionReview_OperationButtons_UpdatePersistedApproval()
    {
        var row = new PlanActionReviewViewModel(
            new PlanActionDto("act-0001", "photos/a.bin", "CopyNew", "OnlyInLeft", 100));

        Assert.True(row.IsIncluded);
        Assert.False(row.IsSkipped);
        Assert.Equal("Process", row.Approval);
        Assert.True(row.LeftFileExists);
        Assert.False(row.RightFileExists);
        Assert.Equal("a.bin", row.LeftFileName);
        Assert.Equal("", row.RightFileName);
        Assert.Equal("photos", row.LeftDetail);
        Assert.Equal("<not present>", row.RightDetail);
        Assert.Equal("photos - <1 KB", row.LeftSubtext);
        Assert.Equal("<not present>", row.RightSubtext);
        Assert.Equal("BIN", row.FileKindLabel);
        Assert.Equal("->", row.OperationGlyph);
        Assert.Equal("Only on left", row.ReasonLabel);

        row.IsSkipped = true;

        Assert.False(row.IsIncluded);
        Assert.True(row.IsSkipped);
        Assert.Equal("Ignore", row.Approval);

        row.IsIncluded = true;

        Assert.True(row.IsIncluded);
        Assert.False(row.IsSkipped);
        Assert.Equal("Process", row.Approval);
    }

    [Fact]
    public void PlanActionReview_RightOnlyReport_ShowsMissingLeftSide()
    {
        var row = new PlanActionReviewViewModel(
            new PlanActionDto("act-0001", "orphan.txt", "Report", "OnlyInRight", 100));

        Assert.False(row.LeftFileExists);
        Assert.True(row.RightFileExists);
        Assert.Equal("", row.LeftFileName);
        Assert.Equal("orphan.txt", row.RightFileName);
        Assert.Equal("<not present>", row.LeftDetail);
        Assert.Equal("", row.RightDetail);
        Assert.Equal("<not present>", row.LeftSubtext);
        Assert.Equal("<1 KB", row.RightSubtext);
        Assert.Equal("TXT", row.FileKindLabel);
        Assert.Equal("!", row.OperationGlyph);
        Assert.Equal("Report only", row.OperationLabel);
        Assert.Equal("Only on right", row.ReasonLabel);
    }

    [Fact]
    public void PlanActionReview_FormatsLargeSizesOnOwningSide()
    {
        var row = new PlanActionReviewViewModel(
            new PlanActionDto(
                "act-0001",
                "docs/manual.pdf",
                "CopyOverwrite",
                "Different",
                ExpectedSizeBytes: 15_728_640,
                ExpectedDestinationSizeBytes: 10_485_760));

        Assert.Equal("docs - 15 MB", row.LeftSubtext);
        Assert.Equal("docs - 10 MB", row.RightSubtext);
        Assert.Equal("Files differ", row.ReasonLabel);
    }

    [Fact]
    public void PlanReviewStep_FiltersActionsByPathTypeReasonAndApproval()
    {
        var vm = new PlanReviewStepViewModel();
        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 2, CopyNew: 1, CopyOverwrite: 1, Verify: 0, Report: 0,
            TotalCopyBytes: 12345,
            Actions:
            [
                new PlanActionDto("act-0001", "photos/a.bin", "CopyNew", "OnlyInLeft", 100, "Process"),
                new PlanActionDto("act-0002", "docs/b.bin", "CopyOverwrite", "Different", 12245, "Ignore")
            ]));

        vm.FilterText = "docs";
        Assert.Equal("act-0002", Assert.Single(vm.FilteredActions).ActionId);

        vm.FilterText = null;
        vm.TypeFilter = "CopyNew";
        Assert.Equal("act-0001", Assert.Single(vm.FilteredActions).ActionId);

        vm.TypeFilter = "All";
        vm.ReasonFilter = "Different";
        Assert.Equal("act-0002", Assert.Single(vm.FilteredActions).ActionId);

        vm.ReasonFilter = "All";
        vm.ApprovalFilter = "Ignore";
        Assert.Equal("act-0002", Assert.Single(vm.FilteredActions).ActionId);
    }

    [Fact]
    public void PlanReviewStep_SetTypeFilterCommand_UpdatesFilteredActions()
    {
        var vm = new PlanReviewStepViewModel();
        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 2, CopyNew: 1, CopyOverwrite: 1, Verify: 0, Report: 0,
            TotalCopyBytes: 12345,
            Actions:
            [
                new PlanActionDto("act-0001", "photos/a.bin", "CopyNew", "OnlyInLeft", 100, "Process"),
                new PlanActionDto("act-0002", "docs/b.bin", "CopyOverwrite", "Different", 12245, "Process")
            ]));

        vm.SetTypeFilterCommand.Execute("CopyOverwrite");

        Assert.Equal("CopyOverwrite", vm.TypeFilter);
        Assert.Equal("act-0002", Assert.Single(vm.FilteredActions).ActionId);
        Assert.Contains("Showing 1", vm.Statistics);
    }

    [Fact]
    public void FolderPairsStep_IsReady_RequiresBothPaths()
    {
        var vm = new FolderPairsStepViewModel();
        Assert.False(vm.IsReady);
        vm.LeftPath = "L";
        Assert.False(vm.IsReady);
        vm.RightPath = "R";
        Assert.True(vm.IsReady);
        Assert.NotNull(vm.ToPair());
    }

    [Fact]
    public void FolderPairsStep_ToPair_TrimsOuterWhitespaceFromManualPaths()
    {
        var vm = new FolderPairsStepViewModel
        {
            LeftPath = "\tC:\\Source Folder  ",
            RightPath = "  D:\\Target Folder\t"
        };

        var pair = Assert.IsType<WizardPair>(vm.ToPair());

        Assert.Equal(@"C:\Source Folder", pair.LeftPath);
        Assert.Equal(@"D:\Target Folder", pair.RightPath);
    }

    [Fact]
    public void FolderPairsStep_WhitespaceOnlyPath_IsNotReady()
    {
        var vm = new FolderPairsStepViewModel
        {
            LeftPath = "\t  ",
            RightPath = @"D:\Target"
        };

        Assert.False(vm.IsReady);
        Assert.Null(vm.ToPair());
    }

    [Fact]
    public void FolderPairsStep_ApplyProfilePair_PopulatesFields()
    {
        var vm = new FolderPairsStepViewModel();
        var summary = new ProfileSummaryDto("backup", "p", "p1", "Backup", 1);
        var pair = new FolderPairDto(
            "pair-1", "First", true,
            @"D:\Photos", @"H:\Backup\Photos",
            null, null,
            "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
            "ReportOnly", "LeaveUnresolved");
        vm.ApplyProfilePair(summary, pair);

        Assert.Equal(@"D:\Photos", vm.LeftPath);
        Assert.Equal(@"H:\Backup\Photos", vm.RightPath);
        Assert.Equal(SyncMode.OneWayLeftToRight, vm.SyncMode);
        Assert.Equal(CompareMode.Checksum, vm.CompareMode);
        Assert.NotNull(vm.SelectedProfile);
    }

    [Fact]
    public void FolderPairsStep_ApplyProfilePair_TrimsOuterWhitespaceFromProfilePaths()
    {
        var vm = new FolderPairsStepViewModel();
        var summary = new ProfileSummaryDto("backup", "p", "p1", "Backup", 1);
        var pair = new FolderPairDto(
            "pair-1", "First", true,
            "  D:\\Photos\t", "\tH:\\Backup\\Photos  ",
            null, null,
            "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
            "ReportOnly", "LeaveUnresolved");

        vm.ApplyProfilePair(summary, pair);

        Assert.Equal(@"D:\Photos", vm.LeftPath);
        Assert.Equal(@"H:\Backup\Photos", vm.RightPath);
        Assert.Equal(@"D:\Photos", Assert.Single(vm.JobPairs).LeftPath);
    }

    [Fact]
    public async Task FolderPairsStep_PickRightParent_UsesLeftFolderNameAsNewDestination()
    {
        var picker = new FakeFolderPicker(@"D:\Backups");
        var vm = new FolderPairsStepViewModel(picker)
        {
            LeftPath = @"C:\Photos\Holiday 2026"
        };

        await vm.PickRightParentAsync();

        Assert.Equal(@"D:\Backups\Holiday 2026", vm.RightPath);
        Assert.Equal("Pick the parent folder where the RIGHT destination folder should be created", picker.LastTitle);
    }

    [Fact]
    public async Task FolderPairsStep_PickRightParent_TrimsPickedParentAndLeftPath()
    {
        var picker = new FakeFolderPicker("\tD:\\Backups  ");
        var vm = new FolderPairsStepViewModel(picker)
        {
            LeftPath = "  C:\\Photos\\Holiday 2026\t"
        };

        await vm.PickRightParentAsync();

        Assert.Equal(@"D:\Backups\Holiday 2026", vm.RightPath);
    }

    private sealed class FakeFolderPicker(string? pickedPath) : IFolderPicker
    {
        public string? LastTitle { get; private set; }

        public Task<string?> PickFolderAsync(string? title = null, string? initialPath = null)
        {
            LastTitle = title;
            return Task.FromResult(pickedPath);
        }
    }
}
