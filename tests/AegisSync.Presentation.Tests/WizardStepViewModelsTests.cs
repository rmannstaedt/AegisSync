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
    public void PlanReviewStep_LoadCombined_AggregatesActionsAndPreservesPlanIdentity()
    {
        var vm = new PlanReviewStepViewModel();
        var first = new PlanResultDto(
            PlanPath: @"C:\scratch\photos.plan.json",
            LeftRoot: @"D:\Photos",
            RightRoot: @"H:\Photos",
            SyncMode: "OneWayLeftToRight",
            CompareMode: "Checksum",
            TotalActions: 1,
            CopyNew: 1,
            CopyOverwrite: 0,
            Verify: 0,
            Report: 0,
            TotalCopyBytes: 100,
            Actions: [new PlanActionDto("act-0001", "same-name.bin", "CopyNew", "OnlyInLeft", 100)]);
        var second = new PlanResultDto(
            PlanPath: @"C:\scratch\docs.plan.json",
            LeftRoot: @"D:\Docs",
            RightRoot: @"H:\Docs",
            SyncMode: "OneWayLeftToRight",
            CompareMode: "Checksum",
            TotalActions: 1,
            CopyNew: 0,
            CopyOverwrite: 1,
            Verify: 0,
            Report: 0,
            TotalCopyBytes: 200,
            Actions: [new PlanActionDto("act-0001", "same-name.bin", "CopyOverwrite", "Different", 200)]);

        vm.LoadCombined(
        [
            new SyncPlanReviewSource(0, "photos", "Photos", first),
            new SyncPlanReviewSource(1, "docs", "Docs", second)
        ]);

        Assert.True(vm.HasPlan);
        Assert.Null(vm.Plan);
        Assert.Equal(2, vm.Actions.Count);
        Assert.Equal(2, vm.Review.Summary.TotalActions);
        Assert.Equal(300, vm.Review.Summary.TotalCopyBytes);
        Assert.Contains("2 action", vm.Summary);
        Assert.Equal("2 plan artifacts prepared", vm.PlanPath);
        Assert.Equal("photos", vm.Actions[0].FolderPairId);
        Assert.Equal("docs", vm.Actions[1].FolderPairId);
        Assert.Equal(@"C:\scratch\photos.plan.json", vm.Actions[0].PlanPath);
        Assert.Equal(@"C:\scratch\docs.plan.json", vm.Actions[1].PlanPath);

        vm.Actions[0].Approval = "Ignore";

        var approvals = vm.ToApprovalRequests();
        Assert.Equal(2, approvals.Count);
        Assert.Equal(@"C:\scratch\photos.plan.json", approvals[0].PlanPath);
        Assert.Equal("Ignore", approvals[0].Actions.Single().Approval);
        Assert.Equal(@"C:\scratch\docs.plan.json", approvals[1].PlanPath);
        Assert.Equal("Process", approvals[1].Actions.Single().Approval);
    }

    [Fact]
    public void PlanReviewStep_Load_BuildsGroupedFolderReviewRows()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Source", RightRoot: @"H:\Target",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 600,
            Actions:
            [
                new PlanActionDto("act-0001", "root.txt", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "docs/a.bin", "CopyNew", "OnlyInLeft", 200),
                new PlanActionDto("act-0003", "docs/b.bin", "CopyNew", "OnlyInLeft", 300)
            ]));

        Assert.Equal(5, vm.ReviewRows.Count);

        var rootGroup = Assert.IsType<FolderGroupRowViewModel>(vm.ReviewRows[0]);
        Assert.Equal("Root folder", rootGroup.FolderDisplayName);
        Assert.Equal(1, rootGroup.TotalFiles);
        Assert.Contains(@"D:\Source", rootGroup.FolderContextText);
        Assert.Contains(@"H:\Target", rootGroup.FolderContextText);

        var rootFile = Assert.IsType<FileSyncRowViewModel>(vm.ReviewRows[1]);
        Assert.Equal("root.txt", rootFile.RelativePath);

        var docsGroup = Assert.IsType<FolderGroupRowViewModel>(vm.ReviewRows[2]);
        Assert.Equal("docs", docsGroup.FolderDisplayName);
        Assert.Equal(2, docsGroup.TotalFiles);
        Assert.Equal(2, docsGroup.IncludedFiles);
        Assert.Equal(0, docsGroup.SkippedFiles);
        Assert.Contains("<1 KB", docsGroup.GroupSummaryText);
    }

    [Fact]
    public void PlanReviewStep_ApprovalChanges_RebuildGroupedFolderRows()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 100,
            Actions: [new PlanActionDto("act-0001", "docs/a.bin", "CopyNew", "OnlyInLeft", 100)]));

        var fileRow = Assert.IsType<FileSyncRowViewModel>(vm.ReviewRows[1]);
        fileRow.IsSkipped = true;

        var group = Assert.IsType<FolderGroupRowViewModel>(vm.ReviewRows[0]);
        Assert.Equal(0, group.IncludedFiles);
        Assert.Equal(1, group.SkippedFiles);
        Assert.Equal("Ignore", Assert.Single(vm.Actions).Approval);
    }

    [Fact]
    public void PlanReviewStep_TreeMode_BuildsIndentedFolderHeadersAndFileRows()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Photos", RightRoot: @"H:\Photos",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 600,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/root.jpg", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "Brugge/upload/direct.jpg", "CopyNew", "OnlyInLeft", 200),
                new PlanActionDto("act-0003", "Brugge/upload/org/nested.jpg", "CopyNew", "OnlyInLeft", 300)
            ]));

        vm.SelectedViewMode = SyncPlanViewMode.TreeWithFilesInline;

        Assert.Contains(vm.ViewModeOptions, option => option.Value == SyncPlanViewMode.TreeWithFilesInline);
        Assert.Equal(SyncPlanViewMode.TreeWithFilesInline, vm.Review.ViewMode);

        var headers = vm.ReviewRows.OfType<FolderTreeHeaderRowViewModel>().ToArray();
        Assert.Contains(headers, row => row.FolderDisplayName == "Photos" && row.Depth == 0);
        Assert.Contains(headers, row => row.FolderDisplayName == "Brugge" && row.Depth == 1);
        Assert.Contains(headers, row => row.FolderDisplayName == "upload" && row.Depth == 2);
        Assert.Contains(headers, row => row.FolderDisplayName == "org" && row.Depth == 3);

        var brugesHeader = headers.Single(row => row.FolderDisplayName == "Brugge");
        Assert.True(brugesHeader.IsFolderMissingOnRight);
        Assert.Equal("<not present>", brugesHeader.RightFolderPresenceText);
        Assert.Contains("No matching folder or files were found", brugesHeader.RightFolderHoverInfoText);
        Assert.Contains(Path.Combine("Photos", "Brugge"), brugesHeader.RightFolderHoverInfoText);

        Assert.DoesNotContain(vm.ReviewRows, row => row is DirectChildrenLabelRowViewModel);

        var rootFile = vm.ReviewRows
            .OfType<FileSyncRowViewModel>()
            .Single(row => row.RelativePath == "Brugge/root.jpg");
        Assert.Equal("Brugge", rootFile.ContainingFolderDisplayName);
        Assert.Equal(2, rootFile.Depth);
        Assert.True(rootFile.IndentWidth > headers.Single(row => row.FolderDisplayName == "Brugge").IndentWidth);
        Assert.Contains("Containing folder: Brugge", rootFile.HoverInfoText);
        Assert.Contains("Decision: Included", rootFile.HoverInfoText);
        Assert.Contains("Source: D:", rootFile.HoverInfoText);
    }

    [Fact]
    public void PlanReviewStep_TreeWithFilePathMode_TracksViewportFolderPath()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Pictures\!TEST! 2016 Fantastiske Billeder 2016", RightRoot: @"H:\Backup",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 2, CopyNew: 2, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 300,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/a.jpg", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "Brugge/upload/b.jpg", "CopyNew", "OnlyInLeft", 200)
            ]));

        vm.SelectedViewMode = SyncPlanViewMode.TreeWithFilePath;

        Assert.Contains(vm.ViewModeOptions, option => option.Value == SyncPlanViewMode.TreeWithFilePath);
        Assert.Equal(SyncPlanViewMode.TreeWithFilePath, vm.Review.ViewMode);

        var firstFile = vm.ReviewRows
            .OfType<FileSyncRowViewModel>()
            .Single(row => row.RelativePath == "Brugge/a.jpg");

        vm.SetViewportReviewRow(firstFile);

        Assert.Equal(
            Path.Combine("!TEST! 2016 Fantastiske Billeder 2016", "Brugge"),
            vm.CurrentReviewContextText);
        Assert.Equal(
            Path.Combine("!TEST! 2016 Fantastiske Billeder 2016", "Brugge"),
            vm.LeftReviewHeaderText);
        Assert.Equal(Path.Combine("Backup", "Brugge"), vm.RightReviewHeaderText);
        Assert.True(firstFile.UseCompactPathRow);
    }

    [Fact]
    public void PlanReviewStep_TreeWithFilePathMode_ListsDirectFilesBeforeChildFolders()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Photos", RightRoot: @"H:\Photos",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 600,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/root.jpg", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "Brugge/upload/direct.jpg", "CopyNew", "OnlyInLeft", 200),
                new PlanActionDto("act-0003", "Brugge/upload/org/nested.jpg", "CopyNew", "OnlyInLeft", 300)
            ]));

        vm.SelectedViewMode = SyncPlanViewMode.TreeWithFilePath;

        var rows = vm.ReviewRows.Select((row, index) => (row, index)).ToArray();
        int HeaderIndex(string folderName) => rows
            .Single(item => item.row is FolderTreeHeaderRowViewModel header &&
                            header.FolderDisplayName == folderName)
            .index;
        int FileIndex(string relativePath) => rows
            .Single(item => item.row is FileSyncRowViewModel file &&
                            file.RelativePath == relativePath)
            .index;

        Assert.True(HeaderIndex("Brugge") < FileIndex("Brugge/root.jpg"));
        Assert.True(FileIndex("Brugge/root.jpg") < HeaderIndex("upload"));
        Assert.True(HeaderIndex("upload") < FileIndex("Brugge/upload/direct.jpg"));
        Assert.True(FileIndex("Brugge/upload/direct.jpg") < HeaderIndex("org"));
        Assert.True(HeaderIndex("org") < FileIndex("Brugge/upload/org/nested.jpg"));
    }

    [Fact]
    public void FolderSummary_FormatsFileAndFolderCountsWithProperPluralWords()
    {
        static PlanActionReviewViewModel Action(string id, string path) =>
            new(new PlanActionDto(id, path, "CopyNew", "OnlyInLeft", 100));

        var zero = new FolderSummary([], [], childFolderCount: 0);
        Assert.Contains("0 files", zero.ToDisplayText());
        Assert.Contains("0 folders", zero.ToDisplayText());

        var one = new FolderSummary([Action("act-0001", "one.txt")], [Action("act-0001", "one.txt")], childFolderCount: 1);
        Assert.Contains("1 file", one.ToDisplayText());
        Assert.Contains("1 folder", one.ToDisplayText());

        var twoActions = new[]
        {
            Action("act-0001", "one.txt"),
            Action("act-0002", "two.txt")
        };
        var two = new FolderSummary(twoActions, twoActions, childFolderCount: 2);
        var twoText = two.ToDisplayText();
        Assert.Contains("2 files", twoText);
        Assert.Contains("2 folders", twoText);
        Assert.True(twoText.IndexOf("2 files", StringComparison.Ordinal) < twoText.IndexOf("2 folders", StringComparison.Ordinal));
        Assert.True(twoText.IndexOf("2 folders", StringComparison.Ordinal) < twoText.IndexOf("<1 KB", StringComparison.Ordinal));
        Assert.True(twoText.IndexOf("<1 KB", StringComparison.Ordinal) < twoText.IndexOf("2 included", StringComparison.Ordinal));
    }

    [Fact]
    public void PlanReviewStep_TreeMode_CollapsesFolderRowsWithoutLosingApprovals()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Photos", RightRoot: @"H:\Photos",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 2, CopyNew: 2, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 200,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/a.jpg", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "Brugge/b.jpg", "CopyNew", "OnlyInLeft", 100)
            ]));

        vm.SelectedViewMode = SyncPlanViewMode.TreeWithFilesInline;
        var bruges = vm.ReviewRows
            .OfType<FolderTreeHeaderRowViewModel>()
            .Single(row => row.FolderDisplayName == "Brugge");

        bruges.ToggleExpandedCommand.Execute(null);

        Assert.DoesNotContain(vm.ReviewRows.OfType<FileSyncRowViewModel>(), row => row.RelativePath.StartsWith("Brugge/", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, vm.FilteredActions.Count);

        var approvals = vm.ToApprovalRequests();
        Assert.Equal(2, Assert.Single(approvals).Actions.Count);
    }

    [Fact]
    public void PlanReviewStep_TreeMode_CollapsesAndExpandsSelectedFolder()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Photos", RightRoot: @"H:\Photos",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 300,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/root.jpg", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0002", "Brugge/upload/direct.jpg", "CopyNew", "OnlyInLeft", 100),
                new PlanActionDto("act-0003", "Brugge/upload/org/nested.jpg", "CopyNew", "OnlyInLeft", 100)
            ]));

        vm.SelectedViewMode = SyncPlanViewMode.TreeWithFilePath;
        var upload = vm.ReviewRows
            .OfType<FolderTreeHeaderRowViewModel>()
            .Single(row => row.FolderDisplayName == "upload");

        vm.SelectedReviewRow = upload;
        Assert.True(vm.CollapseSelectedFolder());
        Assert.DoesNotContain(vm.ReviewRows.OfType<FileSyncRowViewModel>(), row => row.RelativePath == "Brugge/upload/direct.jpg");

        vm.SelectedReviewRow = vm.ReviewRows
            .OfType<FolderTreeHeaderRowViewModel>()
            .Single(row => row.FolderDisplayName == "Brugge");
        Assert.True(vm.CollapseSelectedFolder());
        Assert.DoesNotContain(vm.ReviewRows.OfType<FileSyncRowViewModel>(), row => row.RelativePath == "Brugge/root.jpg");

        Assert.True(vm.ExpandSelectedFolderAndDescendants());
        Assert.Contains(vm.ReviewRows.OfType<FileSyncRowViewModel>(), row => row.RelativePath == "Brugge/root.jpg");
        Assert.Contains(vm.ReviewRows.OfType<FileSyncRowViewModel>(), row => row.RelativePath == "Brugge/upload/direct.jpg");
        Assert.Contains(vm.ReviewRows.OfType<FileSyncRowViewModel>(), row => row.RelativePath == "Brugge/upload/org/nested.jpg");
    }

    [Fact]
    public void PlanReviewStep_FolderSummaryMode_BuildsFolderAggregateRows()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Photos", RightRoot: @"H:\Photos",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 4, CopyNew: 2, CopyOverwrite: 1, Verify: 1, Report: 0,
            TotalCopyBytes: 6_291_456,
            Actions:
            [
                new PlanActionDto("act-0001", "Brugge/root.jpg", "CopyNew", "OnlyInLeft", 1_048_576),
                new PlanActionDto("act-0002", "Brugge/upload/direct.jpg", "CopyOverwrite", "Different", 2_097_152),
                new PlanActionDto("act-0003", "Brugge/upload/org/nested.jpg", "CopyNew", "OnlyInLeft", 3_145_728),
                new PlanActionDto("act-0004", "Notes/readme.txt", "Verify", "Same", 100)
            ]));

        vm.SelectedViewMode = SyncPlanViewMode.FolderSummary;

        Assert.Contains(vm.ViewModeOptions, option => option.Value == SyncPlanViewMode.FolderSummary);
        Assert.Equal(SyncPlanViewMode.FolderSummary, vm.Review.ViewMode);

        var summaries = vm.ReviewRows.OfType<FolderSummaryRowViewModel>().ToArray();
        Assert.Contains(summaries, row => row.FolderDisplayName == "Photos" && row.Summary.TotalFiles == 4);
        Assert.Contains(summaries, row => row.FolderDisplayName == "Brugge" && row.Summary.TotalFiles == 3);
        Assert.Contains(summaries, row => row.FolderDisplayName == "upload" && row.Summary.TotalFiles == 2);
        Assert.Contains(summaries, row => row.FolderDisplayName == "org" && row.Summary.TotalFiles == 1);

        var bruges = summaries.Single(row => row.FolderDisplayName == "Brugge");
        Assert.Equal(1, bruges.Summary.DirectFiles);
        Assert.Equal(1, bruges.Summary.ChildFolders);
        Assert.Equal(2, bruges.Summary.CopyNew);
        Assert.Equal(1, bruges.Summary.CopyOverwrite);
        Assert.Contains("6 MB", bruges.GroupSummaryText);
        Assert.False(bruges.IsFolderMissingOnRight);

        var org = summaries.Single(row => row.FolderDisplayName == "org");
        Assert.True(org.IsFolderMissingOnRight);
        Assert.Equal("<not present>", org.RightFolderPresenceText);
        Assert.Contains(Path.Combine("Photos", "Brugge", "upload", "org"), org.RightFolderHoverInfoText);
    }

    [Fact]
    public void PlanReviewStep_SelectedFileRow_BuildsStableDecisionDetails()
    {
        var vm = new PlanReviewStepViewModel();

        vm.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: @"D:\Source", RightRoot: @"H:\Target",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
            TotalCopyBytes: 1_048_576,
            Actions: [new PlanActionDto("act-0001", "docs/manual.pdf", "CopyNew", "OnlyInLeft", 1_048_576)]));

        var file = vm.ReviewRows.OfType<FileSyncRowViewModel>().Single();
        vm.SelectedReviewRow = file;

        Assert.NotNull(vm.SelectedDetails);
        Assert.Equal("manual.pdf", vm.SelectedDetails.Title);
        Assert.Equal(vm.SelectedDetails.ContextText, vm.CurrentReviewContextText);
        Assert.Equal("Included in this run", vm.SelectedDetails.DecisionText);
        Assert.Equal("Copy left to right", vm.SelectedDetails.PlannedActionText);
        Assert.Equal("Only on left", vm.SelectedDetails.ReasonText);
        Assert.Contains(@"D:\Source", vm.SelectedDetails.SourceText);
        Assert.Equal("<not present>", vm.SelectedDetails.TargetText);

        file.IsSkipped = true;

        Assert.Same(vm.ReviewRows.OfType<FileSyncRowViewModel>().Single(), vm.SelectedReviewRow);
        Assert.Equal("Skipped for this run", vm.SelectedDetails!.DecisionText);
        Assert.Contains("0 included action", vm.ExecutionSummary);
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
        Assert.Contains("exists on the left/source side", row.ReasonHoverInfoText);
        Assert.Contains("no matching file was found on the right/destination side", row.ReasonHoverInfoText);
        Assert.Contains("Planned action: Copy left to right.", row.ReasonHoverInfoText);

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
        Assert.Contains("does not delete destination-only files by default", row.ReasonHoverInfoText);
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
        Assert.Contains("exists on both sides", row.ReasonHoverInfoText);
        Assert.Contains("two versions are different", row.ReasonHoverInfoText);
    }

    [Fact]
    public void PlanReviewStep_FiltersActionsByPathTypeReasonAndApproval()
    {
        var vm = new PlanReviewStepViewModel();
        Assert.Equal(
            ["All", "Copy new", "Overwrite", "Verify", "Report only"],
            vm.TypeFilters.Select(f => f.Label).ToArray());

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
        Assert.Equal(2, vm.ReviewRows.Count);
        Assert.IsType<FolderGroupRowViewModel>(vm.ReviewRows[0]);
        Assert.IsType<FileSyncRowViewModel>(vm.ReviewRows[1]);

        vm.ClearFilterCommand.Execute(null);
        Assert.Null(vm.FilterText);
        Assert.Equal(2, vm.FilteredActions.Count);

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
