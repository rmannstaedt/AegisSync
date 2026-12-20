namespace AegisSync.Presentation.Tests;

// Verifies new job wizard view model behavior against its callers' expectations.
public sealed class NewJobWizardViewModelTests
{
    [Theory]
    [InlineData("Fast", "Checksum")]
    [InlineData("Checksum", "Fast")]
    public async Task TwoWayReviewRequiresResolutionAndRefreshKeepsTheRunMode(string savedMode, string runMode)
    {
        var client = new FakeOrchestratorControlClient();
        var pair = Pair("two-way", "Music", @"D:\Music", @"H:\Music") with { SyncMode = "TwoWay", CompareMode = savedMode };
        client.ProfilesByName["backup"] = new ProfileDto("1", "p1", "Backup", [pair], []);
        var conflict = new PlanActionDto("act-conflict", "song.flac", "Conflict", "SyncConflict", 10,
            ExpectedDestinationSizeBytes: 10, Message: "Both sides changed.", NeedsResolution: true);
        var initial = new PlanResultDto(@"C:\scratch\initial.plan.json", pair.LeftPath, pair.RightPath,
            "TwoWay", runMode, 1, 0, 0, 1, 0, [conflict], PlanRevision: "initial");
        var resolved = initial with
        {
            PlanPath = @"C:\scratch\resolved.plan.json",
            PlanRevision = "resolved",
            Actions = [conflict with { Type = "CopyOverwrite", NeedsResolution = false, ReviewedSourceSide = "Right" }]
        };
        client.RunPreparationResultFactory = request =>
        {
            var requested = Assert.Single(request.FolderPairs);
            var displayed = initial with { RightRoot = requested.RightPath };
            client.PlansByPath[displayed.PlanPath] = displayed;
            return PreparationResult(request, [displayed],
                pairResults: [new(pair.Id, pair.DisplayName, requested.LeftPath, requested.RightPath, "Planned", displayed)]);
        };
        client.SavePlanApprovalRevision = _ => resolved;
        var vm = new NewJobWizardViewModel(client);
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 1);
        if (runMode == "Checksum")
            await vm.StartRunFromProfileWithDeepVerifyAsync(summary);
        else
            await vm.StartRunFromProfileAsync(summary);
        Assert.Equal(runMode, Assert.Single(Assert.Single(client.RunPreparationCalls).FolderPairs).CompareMode);
        Assert.True(vm.CanChangeReviewActions);
        Assert.True(vm.ShowRunButton);
        Assert.False(vm.CanSubmit);
        await vm.SubmitAsync();
        Assert.Empty(client.Submissions);

        vm.PlanReviewStep.SelectedReviewRow = Assert.Single(vm.PlanReviewStep.ReviewRows.OfType<FileSyncRowViewModel>());
        var target = Assert.IsType<FileSyncRowViewModel>(vm.PlanReviewStep.SelectedReviewRow);
        Assert.Contains(vm.GetReviewActionOptions([target]), option => option.Choice == ReviewActionChoice.RightToLeft);
        await vm.ApplyReviewActionAsync([target], ReviewActionChoice.RightToLeft);
        Assert.Empty(client.PlanApprovalCalls);
        var approval = Assert.Single(client.DirectionChangeCalls);
        Assert.Equal("initial", approval.PlanRevision);
        Assert.Equal("song.flac", Assert.Single(approval.TwoWayChoices!).Path);
        Assert.True(Assert.Single(vm.PlanReviewStep.Actions).IsRightToLeft);
        Assert.True(vm.CanSubmit);

        const string correctedRoot = @"I:\Music";
        client.ProfilesByName["backup"] = client.ProfilesByName["backup"] with
        {
            FolderPairs = [pair with { RightPath = correctedRoot }]
        };
        await vm.RefreshReviewCommand.ExecuteAsync(null);
        var rescanned = client.RunPreparationCalls.Last();
        Assert.Empty(rescanned.PreviousTwoWayReviews!);
        var rescannedPair = Assert.Single(rescanned.FolderPairs);
        Assert.Equal(correctedRoot, rescannedPair.RightPath);
        Assert.Equal(runMode, rescannedPair.CompareMode);
        Assert.Equal(correctedRoot, Assert.Single(vm.PlanReviewStep.Review.Plans).Plan.RightRoot);
        Assert.False(vm.CanSubmit);
    }

    [Fact]
    public async Task ReviewActionAppliesToAllSelectedTwoWayFilesAndFoldersWithinTheirPairs()
    {
        var client = new FakeOrchestratorControlClient();
        var wizard = new NewJobWizardViewModel(client);
        var first = Plan("music", @"D:\Music", @"H:\Music",
            [Conflict("act-1", "album/first.flac"), Conflict("act-2", "album/second.flac"), Conflict("act-3", "outside.flac")]);
        var second = Plan("photos", @"D:\Photos", @"H:\Photos",
            [Conflict("act-1", "album/first.flac"), Conflict("act-2", "unselected.flac")]);
        client.PlansByPath[first.PlanPath] = first;
        client.PlansByPath[second.PlanPath] = second;
        client.ProfilesByName["both"] = new ProfileDto("1", "two-pairs", "Both",
            [Pair("music", "Music", first.LeftRoot, first.RightRoot) with { SyncMode = "TwoWay" },
             Pair("photos", "Photos", second.LeftRoot, second.RightRoot) with { SyncMode = "TwoWay" }], []);
        client.RunPreparationResultFactory = request => PreparationResult(request, [first, second], pairResults:
            [new("music", "Music", first.LeftRoot, first.RightRoot, "Planned", first),
             new("photos", "Photos", second.LeftRoot, second.RightRoot, "Planned", second)]);
        await wizard.StartRunFromProfileAsync(new("both", @"C:\profiles\both.profile.json", "two-pairs", "Both", 2));
        client.SavePlanApprovalRevision = plan => plan with
        {
            PlanPath = plan.PlanPath + ".revised",
            PlanRevision = "new-revision",
            Actions = plan.Actions.Select(action => client.DirectionChangeCalls.Last().TwoWayChoices!.Any(choice =>
                    choice.IsFolder ? action.RelativePath.StartsWith(choice.Path + "/", StringComparison.Ordinal) :
                    action.RelativePath == choice.Path)
                ? action with { Type = "CopyOverwrite", NeedsResolution = false, ReviewedSourceSide = "Right" }
                : action).ToArray()
        };
        var folder = Assert.Single(wizard.PlanReviewStep.ReviewRows.OfType<FolderTreeHeaderRowViewModel>(),
            row => row.PlanIndex == 0 && row.RelativeFolderPath == "album");
        var file = Assert.Single(wizard.PlanReviewStep.ReviewRows.OfType<FileSyncRowViewModel>(),
            row => row.Action.PlanIndex == 1 && row.Action.RelativePath == "album/first.flac");

        await wizard.ApplyReviewActionAsync([folder, file], ReviewActionChoice.RightToLeft);

        Assert.Empty(client.PlanApprovalCalls);
        Assert.Equal(2, client.DirectionChangeCalls.Count);
        Assert.Equal(new TwoWayChoiceDto("album", true, "RightToLeft"), Assert.Single(client.DirectionChangeCalls[0].TwoWayChoices!));
        Assert.Equal(new TwoWayChoiceDto("album/first.flac", false, "RightToLeft"),
            Assert.Single(client.DirectionChangeCalls[1].TwoWayChoices!));
        Assert.Equal(first.PlanPath, client.DirectionChangeCalls[0].PlanPath);
        Assert.Equal(second.PlanPath, client.DirectionChangeCalls[1].PlanPath);
        Assert.Equal(3, wizard.PlanReviewStep.Actions.Count(row => row.IsRightToLeft));
        Assert.True(Assert.Single(wizard.PlanReviewStep.ReviewRows.OfType<FolderTreeHeaderRowViewModel>(),
            row => row.PlanIndex == 0 && row.RelativeFolderPath == "album").IsRightToLeft);
        Assert.Equal(2, wizard.PlanReviewStep.Actions.Count(row => row.NeedsResolution));
        Assert.False(wizard.CanSubmit);
        Assert.Empty(client.Submissions);

        await wizard.ApplyReviewActionAsync([folder, file], ReviewActionChoice.LeftToRight);
        Assert.Empty(client.PlanApprovalCalls);
        Assert.Equal(2, client.DirectionChangeCalls.Count);

        static PlanActionDto Conflict(string id, string path) => new(id, path, "Conflict", "SyncConflict", 10,
            NeedsResolution: true);
        static PlanResultDto Plan(string name, string left, string right, PlanActionDto[] actions) =>
            new($@"C:\scratch\{name}.json", left, right, "TwoWay", "Checksum", actions.Length, 0, 0, actions.Length,
                0, actions, PlanRevision: name);
    }

    [Fact]
    public async Task TwoWayPreparationErrorLeavesRescanAvailable()
    {
        var client = new FakeOrchestratorControlClient();
        var pair = Pair("two-way", "Music", @"D:\Music", @"H:\Music") with { SyncMode = "TwoWay" };
        client.ProfilesByName["backup"] = new ProfileDto("1", "p1", "Backup", [pair], []);
        var plan = new PlanResultDto(@"C:\scratch\matching.plan.json", pair.LeftPath, pair.RightPath,
            "TwoWay", "Checksum", 0, 0, 0, 0, 0, []);
        client.RunPreparationResultFactory = _ => throw new IOException("The destination drive is unavailable.");
        var vm = new NewJobWizardViewModel(client);

        await vm.StartRunFromProfileAsync(new("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 1));

        Assert.False(vm.CanSubmit);
        Assert.Equal("Preparation stopped.", vm.PreparationSummaryTitle);
        Assert.True(vm.RefreshReviewCommand.CanExecute(null));

        client.RunPreparationResultFactory = request => PreparationResult(request, [plan],
            pairResults: [new(pair.Id, pair.DisplayName, pair.LeftPath, pair.RightPath, "Planned", plan)]);
        await vm.RefreshReviewCommand.ExecuteAsync(null);
        Assert.True(vm.CanSubmit);
    }

    [Fact]
    public async Task RefreshOneWayReviewKeepsFolderAndFileChoicesOnFreshRowsAndSubmitsTheirNewIds()
    {
        var client = new FakeOrchestratorControlClient();
        var music = Pair("music", "Music", @"D:\Music", @"H:\Music");
        var photos = Pair("photos", "Photos", @"D:\Photos", @"H:\Photos");
        client.ProfilesByName["backup"] = new ProfileDto("1", "p1", "Backup", [music, photos], []);
        var pass = 0;
        client.RunPreparationResultFactory = request =>
        {
            pass++;
            if (pass == 2)
                throw new IOException("The receiver is temporarily unavailable.");

            var results = request.FolderPairs.Select(pair =>
            {
                var actions = pair.Id == "music"
                    ? pass == 1
                        ? new[] { Row("old-1", "album/keep.flac"), Row("old-2", "album/skip.flac"), Row("old-3", "gone.flac") }
                        : new[] { Row("new-2", "album/skip.flac"), Row("new-1", "album/keep.flac"), Row("new-3", "album/new.flac") }
                    : [Row($"{pass}-other", "album/skip.flac")];
                var plan = new PlanResultDto($@"C:\scratch\{pair.Id}-{pass}.plan.json", pair.LeftPath, pair.RightPath,
                    pair.SyncMode, pair.CompareMode, actions.Length, actions.Length, 0, 0, actions.Length * 10,
                    actions, PlanRevision: $"revision-{pass}");
                client.PlansByPath[plan.PlanPath] = plan;
                return new RunPreparationPairResultDto(pair.Id, pair.DisplayName, pair.LeftPath, pair.RightPath, "Planned", plan);
            }).ToArray();
            return PreparationResult(request, results.Select(result => result.Plan!).ToArray(), pairResults: results);
        };
        var vm = new NewJobWizardViewModel(client);
        await vm.StartRunFromProfileAsync(new("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2));
        Assert.True(vm.ShowRefreshReviewButton);
        Assert.True(vm.RefreshReviewCommand.CanExecute(null));

        var folder = Assert.Single(vm.PlanReviewStep.ReviewRows.OfType<FolderTreeHeaderRowViewModel>(),
            row => row.PlanIndex == 0 && row.RelativeFolderPath == "album");
        Assert.Collection(vm.GetReviewActionOptions([folder]),
            option => Assert.Equal((ReviewActionChoice.LeftToRight, true), (option.Choice, option.IsEnabled)),
            option => Assert.Equal((ReviewActionChoice.RightToLeft, true), (option.Choice, option.IsEnabled)),
            option => Assert.Equal((ReviewActionChoice.TwoWay, true), (option.Choice, option.IsEnabled)));
        await vm.ApplyReviewActionAsync([folder], ReviewActionChoice.Skip);
        Assert.True(vm.PlanReviewStep.Actions.Single(action => action.ActionId == "old-2").IsSkipped);
        vm.PlanReviewStep.Actions.Single(action => action.ActionId == "old-1").Approval = "Process";
        vm.PlanReviewStep.Actions.Single(action => action.ActionId == "old-3").Approval = "Ignore";
        vm.PlanReviewStep.FilterText = "keep.flac";

        await vm.RefreshReviewCommand.ExecuteAsync(null);
        Assert.False(vm.CanSubmit);
        Assert.True(vm.ShowPlanReviewRows);
        Assert.True(vm.PlanReviewStep.Actions.Single(action => action.ActionId == "old-2").IsSkipped);
        Assert.Equal("keep.flac", vm.PlanReviewStep.FilterText);
        await vm.SubmitAsync();
        Assert.Empty(client.GroupSubmissions);
        Assert.True(vm.RefreshReviewCommand.CanExecute(null));
        client.ProfilesByName["backup"] = client.ProfilesByName["backup"] with { FolderPairs = [photos, music] };
        await vm.RefreshReviewCommand.ExecuteAsync(null);
        Assert.DoesNotContain(vm.PlanReviewStep.Actions, action => action.RelativePath == "gone.flac");
        Assert.Equal("Ignore", vm.PlanReviewStep.Actions.Single(action => action.ActionId == "new-2").Approval);
        Assert.All(vm.PlanReviewStep.Actions.Where(action => action.ActionId != "new-2"),
            action => Assert.Equal("Process", action.Approval));
        Assert.Empty(client.Submissions);
        Assert.Empty(client.GroupSubmissions);

        await vm.SubmitAsync();
        var revised = Assert.Single(client.PlanApprovalCalls, request => request.PlanPath.Contains("music-3"));
        Assert.Equal("revision-3", revised.PlanRevision);
        Assert.Contains(revised.Actions, approval => approval.ActionId == "new-2" && approval.Approval == "Ignore");
        Assert.Single(client.GroupSubmissions);
        Assert.False(vm.ShowRefreshReviewButton);

        static PlanActionDto Row(string id, string path) => new(id, path, "CopyNew", "MissingRight", 10);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshRetryKeepsLatestSkipAndUnavailablePairsReview(bool emptyIntermediatePlan)
    {
        var client = new FakeOrchestratorControlClient();
        var mirror = Pair("mirror", "Mirror", @"D:\Mirror", @"H:\Mirror") with { DeletePolicy = "Delete" };
        var twoWay = Pair("two-way", "Two way", @"D:\TwoWay", @"H:\TwoWay") with { SyncMode = "TwoWay" };
        client.ProfilesByName["backup"] = new ProfileDto("1", "p1", "Backup", [mirror, twoWay], []);
        var pass = 0;
        client.RunPreparationResultFactory = request =>
        {
            pass++;
            var results = request.FolderPairs.Select(pair =>
            {
                var isMirror = pair.Id == mirror.Id;
                if (!isMirror && pass is 2 or 3)
                    return new RunPreparationPairResultDto(pair.Id, pair.DisplayName, pair.LeftPath,
                        pair.RightPath, "SkippedFailed", null, "EndpointUnavailable", "Storage unavailable.");

                PlanActionDto[] actions = isMirror && !(emptyIntermediatePlan && pass == 3)
                    ? [new($"delete-{pass}", "keep-me.txt", "Delete", "MissingLeft", null, "Process", 10)]
                    : [];
                var plan = new PlanResultDto($@"C:\scratch\{pair.Id}-{pass}.plan.json", pair.LeftPath,
                    pair.RightPath, pair.SyncMode, pair.CompareMode, actions.Length, 0, 0, 0, 0,
                    actions, PlanRevision: $"{pair.Id}-rev-{pass}");
                return new RunPreparationPairResultDto(pair.Id, pair.DisplayName, pair.LeftPath,
                    pair.RightPath, "Planned", plan);
            }).ToArray();
            return PreparationResult(request, results.Where(result => result.Plan is not null)
                .Select(result => result.Plan!).ToArray(), pairResults: results);
        };
        var vm = new NewJobWizardViewModel(client);
        await vm.StartRunFromProfileAsync(new("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2));
        if (emptyIntermediatePlan)
            await vm.ApplyReviewActionAsync([Assert.Single(vm.PlanReviewStep.ReviewRows.OfType<FileSyncRowViewModel>())],
                ReviewActionChoice.Skip);
        await vm.RefreshReviewCommand.ExecuteAsync(null);

        Assert.False(vm.CanSubmit);
        var removal = Assert.Single(vm.PlanReviewStep.ReviewRows.OfType<FileSyncRowViewModel>());
        await vm.ApplyReviewActionAsync([removal], ReviewActionChoice.Skip);
        Assert.True(Assert.Single(vm.PlanReviewStep.Actions).IsSkipped);

        await vm.RefreshReviewCommand.ExecuteAsync(null);
        Assert.False(vm.CanSubmit);
        if (emptyIntermediatePlan)
            Assert.Empty(vm.PlanReviewStep.Actions);
        else
            Assert.True(Assert.Single(vm.PlanReviewStep.Actions).IsSkipped);

        client.ProfilesByName["backup"] = client.ProfilesByName["backup"] with { FolderPairs = [twoWay, mirror] };
        await vm.RefreshReviewCommand.ExecuteAsync(null);

        Assert.True(vm.CanSubmit);
        var restored = Assert.Single(vm.PlanReviewStep.Actions);
        Assert.Equal("delete-4", restored.ActionId);
        var approval = Assert.Single(vm.PlanReviewStep.ToApprovalRequests().Single(
            request => request.PlanRevision == "mirror-rev-4").Actions);
        Assert.Equal(("delete-4", emptyIntermediatePlan ? "Process" : "Ignore"), (approval.ActionId, approval.Approval));
        Assert.Equal("two-way-rev-1", client.RunPreparationCalls[^1].PreviousTwoWayReviews?[twoWay.Id].PlanRevision);
        Assert.Empty(client.Submissions);
        Assert.Empty(client.GroupSubmissions);
    }

    [Fact]
    public async Task RefreshDoesNotExtendAFailedFolderDirectionChangeToANewDifference()
    {
        var client = new FakeOrchestratorControlClient();
        var pair = Pair("music", "Music", @"D:\Music", @"H:\Music");
        client.ProfilesByName["backup"] = new ProfileDto("1", "p1", "Backup", [pair], []);
        var pass = 0;
        client.RunPreparationResultFactory = request =>
        {
            pass++;
            var old = new PlanActionDto($"old-{pass}", "album/keep.txt", "CopyNew", "MissingRight", 10);
            PlanActionDto[] actions = pass == 1 ? [old] :
                [old, new("new-2", "album/new.txt", "CopyNew", "MissingRight", 10)];
            var plan = new PlanResultDto($@"C:\scratch\music-{pass}.json", pair.LeftPath, pair.RightPath,
                pair.SyncMode, pair.CompareMode, actions.Length, actions.Length, 0, 0, 10 * actions.Length, actions,
                PlanRevision: $"revision-{pass}");
            client.PlansByPath[plan.PlanPath] = plan;
            return PreparationResult(request, [plan], pairResults:
                [new(pair.Id, pair.DisplayName, pair.LeftPath, pair.RightPath, "Planned", plan)]);
        };
        var vm = new NewJobWizardViewModel(client);
        await vm.StartRunFromProfileAsync(new("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 1));
        await vm.ApplyReviewActionAsync([Assert.Single(vm.PlanReviewStep.ReviewRows.OfType<FileSyncRowViewModel>())],
            ReviewActionChoice.Skip);

        var folder = Assert.Single(vm.PlanReviewStep.ReviewRows.OfType<FolderTreeHeaderRowViewModel>(),
            row => row.RelativePath == "album");
        client.SavePlanApprovalRevision = _ => throw new IOException("Storage unavailable.");
        await vm.ApplyReviewActionAsync([folder], ReviewActionChoice.RightToLeft);
        Assert.False(vm.IsPreparingPlanReview);
        Assert.True(vm.ShowPreparationReviewSurface);
        Assert.Single(client.RunPreparationCalls);
        Assert.Empty(client.PlanApprovalCalls);
        Assert.Contains(Assert.Single(client.DirectionChangeCalls).TwoWayChoices!,
            choice => choice.Path == "album" && choice.IsFolder && choice.Choice == "RightToLeft");

        await vm.RefreshReviewCommand.ExecuteAsync(null);

        Assert.Null(Assert.Single(client.RunPreparationCalls[1].FolderPairs).DirectionChoices);
        Assert.True(vm.PlanReviewStep.Actions.Single(action => action.ActionId == "old-2").IsSkipped);
        Assert.False(vm.PlanReviewStep.Actions.Single(action => action.ActionId == "new-2").IsSkipped);
        Assert.True(vm.CanSubmit);
    }

    [Theory]
    [InlineData("OneWayLeftToRight", ReviewActionChoice.LeftToRight)]
    [InlineData("OneWayRightToLeft", ReviewActionChoice.RightToLeft)]
    public async Task SelectingTheOriginalDirectionRestoresASkippedCopyInPlace(string mode, ReviewActionChoice direction)
    {
        var client = new FakeOrchestratorControlClient();
        var pair = Pair("music", "Music", @"D:\Music", @"H:\Music") with { SyncMode = mode };
        client.ProfilesByName["backup"] = new("1", "p1", "Backup", [pair], []);
        var plan = new PlanResultDto(@"C:\scratch\music.json", pair.LeftPath, pair.RightPath,
            mode, "Checksum", 1, 0, 1, 0, 10, [new("file", "song.txt", "CopyOverwrite", "HashDiffers", 10)],
            PlanRevision: "original");
        client.RunPreparationResultFactory = request => PreparationResult(request, [plan],
            pairResults: [new(pair.Id, pair.DisplayName, pair.LeftPath, pair.RightPath, "Planned", plan)]);
        var wizard = new NewJobWizardViewModel(client);
        await wizard.StartRunFromProfileAsync(new("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 1));
        wizard.PlanReviewStep.FilterText = "song";
        FileSyncRowViewModel Row() => Assert.Single(wizard.PlanReviewStep.ReviewRows.OfType<FileSyncRowViewModel>());

        await wizard.ApplyReviewActionAsync([Row()], ReviewActionChoice.Skip);
        Assert.True(Row().IsSkipped);
        await wizard.ApplyReviewActionAsync([Row()], direction);

        Assert.False(Row().IsSkipped);
        Assert.Equal("song", wizard.PlanReviewStep.FilterText);
        Assert.Single(client.RunPreparationCalls);
        Assert.Empty(client.PlanApprovalCalls);
        Assert.Empty(client.DirectionChangeCalls);
    }

    [Fact]
    public void CanGoNext_FromPairs_IsFalseUntilNameLeftAndRightProvided()
    {
        var vm = new NewJobWizardViewModel(new FakeOrchestratorControlClient());
        Assert.Equal(WizardStep.Pairs, vm.CurrentStep);
        Assert.False(vm.CanGoNext);

        vm.JobName = "Photos";
        Assert.False(vm.CanGoNext);

        vm.PairsStep.LeftPath = @"C:\Source";
        Assert.False(vm.CanGoNext);

        vm.PairsStep.RightPath = @"H:\Dest";
        Assert.True(vm.CanGoNext);
    }

    [Fact]
    public void UseFocusedRunShell_IsEnabledOnlyAfterLeavingTheJobSetupStep()
    {
        var vm = new NewJobWizardViewModel(new FakeOrchestratorControlClient());

        Assert.False(vm.UseFocusedRunShell);

        vm.CurrentStep = WizardStep.Preflight;
        Assert.True(vm.UseFocusedRunShell);

        vm.CurrentStep = WizardStep.PlanReview;
        Assert.True(vm.UseFocusedRunShell);

        vm.CurrentStep = WizardStep.Submit;
        Assert.True(vm.UseFocusedRunShell);

        vm.CurrentStep = WizardStep.Pairs;
        Assert.False(vm.UseFocusedRunShell);
    }

    [Fact]
    public void CloseFocusedSurface_IsShownAfterLeavingTheJobSetupStep()
    {
        var vm = new NewJobWizardViewModel(new FakeOrchestratorControlClient());

        Assert.False(vm.CanCloseFocusedSurface);

        vm.CurrentStep = WizardStep.PlanReview;

        Assert.True(vm.CanCloseFocusedSurface);

        vm.CurrentStep = WizardStep.Submit;

        Assert.True(vm.CanCloseFocusedSurface);
    }

    [Fact]
    public async Task NextAsync_FromPairs_WithPreflightError_UsesUnifiedPreparationSurface()
    {
        var client = new FakeOrchestratorControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto(
                [new PreflightIssueDto("Error", "TEST", "boom", null)])
        };
        var vm = new NewJobWizardViewModel(client);
        vm.JobName = "Photos";
        vm.PairsStep.LeftPath = @"C:\Source";
        vm.PairsStep.RightPath = @"H:\Dest";

        await vm.NextAsync();

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.Equal("Plan review", vm.CurrentStepLabel);
        Assert.Equal("Review: Photos", vm.PageTitle);
        Assert.Single(client.PreflightCalls);
        Assert.Single(client.RunPreparationCalls);
        Assert.Empty(client.PlanCalls);
        Assert.False(vm.CanGoNext);   // gated by Error
        Assert.False(vm.ShowRunButton);
        Assert.False(vm.CanSubmit);
        Assert.True(vm.ShowPreparationReviewSurface);
        Assert.True(vm.ShowPreparationSummaryBand);
        Assert.True(vm.ShowPreparationSummaryDetails);
        Assert.True(vm.ShowPreparationProgressArea);
        Assert.False(vm.ShowPlanReviewRows);
        Assert.False(vm.ShowNextButton);
        Assert.Equal("Preparation stopped.", vm.PreparationSummaryTitle);
        Assert.Contains("blocked", vm.PreparationSummaryText);
        Assert.Equal(1, vm.PreflightStep.ErrorCount);
        Assert.Contains(vm.PreparationSummaryIssues, issue =>
            string.Equals(issue.Severity, "Error", StringComparison.OrdinalIgnoreCase) &&
            issue.Message == "boom");
    }

    [Fact]
    public async Task NextAsync_FirstCompareStartup_ShowsIndeterminatePreparationProgress()
    {
        NewJobWizardViewModel? vm = null;
        var preparationStartObserved = false;
        var client = new FakeOrchestratorControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto([]),
            RunPreparationResultFactory = request =>
            {
                Assert.NotNull(vm);
                Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
                Assert.Equal("Review: Photos", vm.PageTitle);
                Assert.True(vm.ShowPreparationReviewSurface);
                Assert.True(vm.ShowPreparationSummaryBand);
                Assert.True(vm.ShowPreparationProgressArea);
                Assert.False(vm.ShowPlanReviewRows);
                Assert.False(vm.ShowRunButton);
                Assert.False(vm.CanSubmit);
                Assert.False(vm.ShowNextButton);
                Assert.True(vm.CompareStep.ShowLiveProgressDetails);
                Assert.True(vm.CompareStep.IsLiveProgressIndeterminate);
                Assert.Equal("Starting endpoint preparation...", vm.CompareStep.DisplayStatusText);
                Assert.Equal("Waiting for first endpoint progress...", vm.CompareStep.ActivitySummaryText);
                preparationStartObserved = true;
                return PreparationResult(request);
            }
        };
        vm = new NewJobWizardViewModel(client)
        {
            JobName = "Photos",
            PairsStep =
            {
                LeftPath = @"C:\Source",
                RightPath = @"H:\Dest"
            }
        };

        await vm.NextAsync();

        Assert.True(preparationStartObserved);
    }

    [Fact]
    public void PreflightPanel_IsHiddenDuringNormalRunningPreparation()
    {
        var vm = new NewJobWizardViewModel(new FakeOrchestratorControlClient())
        {
            CurrentStep = WizardStep.Compare
        };

        vm.PreflightStep.BeginRunPreparation();

        Assert.False(vm.ShowPreflightChecksPanel);
    }

    [Fact]
    public void BuildReviewPlanPanel_StaysVisibleWhileLiveProgressDetailsWaitUntilReady()
    {
        var vm = new NewJobWizardViewModel(new FakeOrchestratorControlClient())
        {
            CurrentStep = WizardStep.Compare
        };
        vm.CompareStep.IsRunning = true;
        vm.CompareStep.StatusMessage = "Scanning files...";

        Assert.True(vm.ShowBuildReviewPlanPanel);
        Assert.False(vm.CompareStep.ShowLiveProgressDetails);

        vm.CompareStep.StatusMessage =
            $"Read: 10 MB{Environment.NewLine}Errors: 0{Environment.NewLine}ETA: ~10 sec";

        Assert.True(vm.ShowBuildReviewPlanPanel);
        Assert.True(vm.CompareStep.ShowLiveProgressDetails);

        typeof(CompareStepViewModel)
            .GetMethod("SetHasShownLiveProgressDetails", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(vm.CompareStep, [true]);
        vm.CompareStep.StatusMessage = "Scanning files...";

        Assert.False(vm.CompareStep.ShowLiveProgressDetails);
        Assert.True(vm.ShowBuildReviewPlanPanel);
    }

    [Fact]
    public async Task NextAsync_FromPairs_NormalizesManualPathInputsBeforePreflight()
    {
        var client = new FakeOrchestratorControlClient();
        var vm = new NewJobWizardViewModel(client)
        {
            JobName = "Source Folder",
            PairsStep =
            {
                LeftPath = "\tC:\\Source Folder  ",
                RightPath = "  H:\\Destination Folder\t"
            }
        };

        await vm.NextAsync();

        Assert.Equal(@"C:\Source Folder", vm.PairsStep.LeftPath);
        Assert.Equal(@"H:\Destination Folder", vm.PairsStep.RightPath);
        var request = Assert.Single(client.PreflightCalls);
        Assert.Equal("source-folder", request.ProfilePath);
        var saved = Assert.Single(client.SaveProfileCalls);
        Assert.Equal("source-folder", saved.Name);
        Assert.Equal("Source Folder", saved.Profile.Name);
        Assert.Equal(@"C:\Source Folder", Assert.Single(saved.Profile.FolderPairs).LeftPath);
        var preparation = Assert.Single(client.RunPreparationCalls);
        Assert.Equal("source-folder", preparation.JobDefinitionName);
        Assert.Equal(@"C:\Source Folder", Assert.Single(preparation.FolderPairs).LeftPath);
    }

    [Fact]
    public async Task NextAsync_FromPairs_RaisesJobDefinitionSaved()
    {
        var client = new FakeOrchestratorControlClient();
        var vm = new NewJobWizardViewModel(client)
        {
            JobName = "Photos Backup",
            PairsStep =
            {
                LeftPath = @"C:\Source",
                RightPath = @"H:\Dest"
            }
        };
        string? savedDefinitionName = null;
        vm.JobDefinitionSaved += (_, name) => savedDefinitionName = name;

        await vm.NextAsync();

        Assert.Equal("photos-backup", savedDefinitionName);
    }

    [Fact]
    public async Task NextAsync_FromPairs_RunsPreparationAndShowsPlanReview()
    {
        var client = new FakeOrchestratorControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto([]),
            PlanResultFactory = req => new PlanResultDto(
                PlanPath: @"C:\scratch\out.plan.json",
                LeftRoot: "L", RightRoot: "R",
                SyncMode: req.SyncMode, CompareMode: req.CompareMode,
                TotalActions: 3, CopyNew: 3, CopyOverwrite: 0, Skipped: 0,
                TotalCopyBytes: 1024,
                Actions:
                [
                    new PlanActionDto("act-0001", "a.bin", "CopyNew", "MissingRight", 100),
                    new PlanActionDto("act-0002", "b.bin", "CopyNew", "MissingRight", 200),
                    new PlanActionDto("act-0003", "c.bin", "CopyNew", "MissingRight", 724)
                ])
        };
        var vm = new NewJobWizardViewModel(client);
        vm.JobName = "Photos";
        vm.PairsStep.LeftPath = @"C:\Source";
        vm.PairsStep.RightPath = @"H:\Dest";

        await vm.NextAsync();   // prepare run: preflight, compare, then show combined review
        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.Equal("Plan review", vm.CurrentStepLabel);
        Assert.False(vm.CanGoNext);
        Assert.False(vm.ShowNextButton);
        Assert.True(vm.ShowRunButton);
        Assert.True(vm.ShowPreparationReviewSurface);
        Assert.False(vm.ShowPreparationProgressArea);
        Assert.True(vm.ShowPlanReviewRows);
        Assert.True(vm.HasWizardStatus);
        Assert.Contains("Preflight complete", vm.WizardStatusText);
        Assert.Single(client.RunPreparationCalls);
        Assert.Single(client.PlanCalls);
        Assert.Equal(@"C:\scratch\out.plan.json", vm.PlanPath);
        Assert.Equal(3, vm.PlanReviewStep.Actions.Count);
        Assert.Equal(3, vm.PlanReviewStep.Review.Summary.TotalActions);
        Assert.Contains("Plan ready", vm.WizardStatusText);
        Assert.Contains("Preparation complete", vm.WizardStatusText);
        Assert.True(vm.ShowPreparationSummaryBand);
        Assert.True(vm.ShowPreparationSummaryDetails);
        Assert.Equal("Preparation complete.", vm.PreparationSummaryTitle);
        Assert.Contains("3 actions", vm.PreparationSummaryText);
        Assert.Contains("0 warnings", vm.PreparationSummaryText);
        Assert.Equal("Hide details", vm.PreparationSummaryToggleText);

        vm.TogglePreparationSummaryCommand.Execute(null);

        Assert.False(vm.ShowPreparationSummaryDetails);
        Assert.Equal("Details", vm.PreparationSummaryToggleText);
    }

    [Fact]
    public async Task NextAsync_FromPairs_ShowsPreflightAndPlanSafetyWarningsInPreparationSummary()
    {
        var client = new FakeOrchestratorControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto(
            [
                new PreflightIssueDto(
                    "Warning",
                    "PREFLIGHT_RIGHT_MISSING",
                    "Destination folder does not exist. AegisSync will create it when the run starts.",
                    @"H:\Dest")
            ]),
            PlanResultFactory = req => new PlanResultDto(
                PlanPath: @"C:\scratch\out.plan.json",
                LeftRoot: "L",
                RightRoot: "R",
                SyncMode: req.SyncMode,
                CompareMode: req.CompareMode,
                TotalActions: 50,
                CopyNew: 50,
                CopyOverwrite: 0,
                Skipped: 0,
                TotalCopyBytes: 5000,
                Actions: Enumerable.Range(1, 50)
                    .Select(i => new PlanActionDto(
                        $"act-{i:0000}",
                        $"photos/photo-{i:0000}.jpg",
                        "CopyNew",
                        "MissingRight",
                        100))
                    .ToArray())
        };
        var vm = new NewJobWizardViewModel(client)
        {
            JobName = "Photos"
        };
        vm.PairsStep.LeftPath = @"C:\Source";
        vm.PairsStep.RightPath = @"H:\Dest";

        await vm.NextAsync();

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.True(vm.ShowPreparationSummaryDetails);
        Assert.Contains(vm.PreparationSummaryIssues, issue =>
            !issue.IsSafetyWarning &&
            issue.Message.Contains("Destination folder does not exist", StringComparison.Ordinal));
        var safetyIssue = Assert.Single(vm.PreparationSummaryIssues, issue => issue.IsSafetyWarning);
        Assert.Equal("Warning", safetyIssue.Severity);
        Assert.Contains("Safety review", safetyIssue.Message);
        Assert.Contains("SUSPICIOUS_NEW_EXTENSION_WAVE", safetyIssue.Message);
    }

    [Fact]
    public void FinalPlanReview_RunIsEnabledWithoutSeparateApproval()
    {
        var vm = new NewJobWizardViewModel(new FakeOrchestratorControlClient())
        {
            CurrentStep = WizardStep.PlanReview,
            JobName = "Photos"
        };
        vm.PlanReviewStep.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 10,
            Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "MissingRight", 10)]));

        Assert.False(vm.CanGoNext);
        Assert.True(vm.CanSubmit);
        Assert.True(vm.ShowRunButton);
    }

    [Fact]
    public void FinalPlanReview_ZeroActionPlanDoesNotEnableRun()
    {
        var vm = new NewJobWizardViewModel(new FakeOrchestratorControlClient())
        {
            CurrentStep = WizardStep.PlanReview,
            JobName = "Photos"
        };
        vm.PlanReviewStep.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 0, CopyNew: 0, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 0,
            Actions: []));

        Assert.False(vm.CanGoNext);
        Assert.False(vm.CanSubmit);
        Assert.False(vm.ShowRunButton);
    }

    [Fact]
    public async Task NextAsync_FromPairs_PreparesAllPairsThenShowsCombinedReview()
    {
        NewJobWizardViewModel? vm = null;
        var client = new FakeOrchestratorControlClient();
        client.PreflightResultFactory = _ => new PreflightResultDto([]);
        client.PlanResultFactory = _ =>
        {
            var index = client.PlanCalls.Count;
            return index == 1
                ? new PlanResultDto(
                    PlanPath: @"C:\scratch\pair-1.plan.json",
                    LeftRoot: "L", RightRoot: "R",
                    SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
                    TotalActions: 0, CopyNew: 0, CopyOverwrite: 0, Skipped: 0,
                    TotalCopyBytes: 0,
                    Actions: [])
                : new PlanResultDto(
                    PlanPath: @"C:\scratch\pair-2.plan.json",
                    LeftRoot: "L", RightRoot: "R",
                    SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
                    TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Skipped: 0,
                    TotalCopyBytes: 10,
                    Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "MissingRight", 10)]);
        };
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                Pair("photos", "Photos", @"D:\Photos", @"H:\Photos"),
                Pair("docs", "Docs", @"D:\Docs", @"H:\Docs")
            ],
            Endpoints: []);

        vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(summary);

        await vm.NextAsync();

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.False(vm.CanGoNext);
        Assert.False(vm.ShowNextButton);
        Assert.True(vm.ShowRunButton);
        var preparation = Assert.Single(client.RunPreparationCalls);
        Assert.Equal(["photos", "docs"], preparation.FolderPairs.Select(pair => pair.Id).ToArray());
        Assert.Equal(2, client.PreflightCalls.Count);
        Assert.Equal(2, client.PlanCalls.Count);
        Assert.Equal("2 folder pairs prepared", vm.CurrentPairLabel);
        Assert.DoesNotContain("plan review skipped", vm.WizardStatusText);
        Assert.Contains("Preparation complete", vm.WizardStatusText);
        Assert.Equal("2 plan artifacts prepared", vm.PlanPath);
        Assert.Single(vm.PlanReviewStep.Actions);
        Assert.Equal("docs", Assert.Single(vm.PlanReviewStep.Actions).FolderPairId);
        Assert.Equal(1, vm.PlanReviewStep.Review.Summary.TotalActions);
        Assert.True(vm.ShowPreparationSummaryBand);
        Assert.Contains("2 folder pairs", vm.PreparationSummaryText);
        Assert.Contains("1 action", vm.PreparationSummaryText);
    }

    [Fact]
    public async Task NextAsync_FromPairs_WithFailedPreparedPair_AllowsReviewOfSuccessfulPlansOnly()
    {
        var client = new FakeOrchestratorControlClient();
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                Pair("photos", "Photos", @"D:\Photos", @"H:\Photos"),
                Pair("docs", "Docs", @"D:\Docs", @"H:\Docs")
            ],
            Endpoints: []);
        client.RunPreparationResultFactory = request =>
        {
            var plan = new PlanResultDto(
                PlanPath: @"C:\scratch\photos.plan.json",
                LeftRoot: @"D:\Photos",
                RightRoot: @"H:\Photos",
                SyncMode: "OneWayLeftToRight",
                CompareMode: "Checksum",
                TotalActions: 1,
                CopyNew: 1,
                CopyOverwrite: 0,
                Skipped: 0,
                TotalCopyBytes: 10,
                Actions: [new PlanActionDto("act-0001", "photo.jpg", "CopyNew", "MissingRight", 10)]);
            return PreparationResult(
                request,
                plans: [plan],
                pairResults:
                [
                    new RunPreparationPairResultDto(
                        "photos",
                        "Photos",
                        @"D:\Photos",
                        @"H:\Photos",
                        "Planned",
                        plan),
                    new RunPreparationPairResultDto(
                        "docs",
                        "Docs",
                        @"D:\Docs",
                        @"H:\Docs",
                        "SkippedFailed",
                        Plan: null,
                        FailureKind: "EndpointReturnedError",
                        FailureMessage: "Endpoint scan failed.")
                ]);
        };
        var vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(summary);

        await vm.NextAsync();

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.False(vm.CanGoNext);
        Assert.False(vm.ShowNextButton);
        Assert.True(vm.ShowRunButton);
        Assert.Single(vm.PlanReviewStep.Actions);
        Assert.Equal("photos", Assert.Single(vm.PlanReviewStep.Actions).FolderPairId);
        Assert.True(vm.PlanReviewStep.HasPreparationWarning);
        Assert.Contains("Docs", vm.PlanReviewStep.PreparationWarningText);
        Assert.Contains("skipped", vm.PlanReviewStep.PreparationWarningText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Endpoint scan failed", vm.PlanReviewStep.PreparationWarningText);
        Assert.Contains("Endpoint scan failed", vm.WizardStatusText);
        Assert.True(vm.PlanReviewStep.HasPreparationWarning);
        Assert.Contains("Docs", vm.PlanReviewStep.PreparationWarningText);
        Assert.True(vm.ShowPreparationSummaryBand);
        Assert.Contains("1 folder pair skipped", vm.PreparationSummaryText);

        await vm.SubmitAsync();

        var submission = Assert.Single(client.Submissions);
        Assert.Equal(@"C:\scratch\photos.plan.json", submission.PlanPath);
        Assert.Equal("photos", submission.FolderPairId);
        Assert.Empty(client.GroupSubmissions);
    }

    [Fact]
    public async Task NamedJob_RunButtonsSelectComparisonForEveryPairWithoutChangingTheSavedProfile()
    {
        var client = new FakeOrchestratorControlClient();
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                Pair("photos", "Photos", @"D:\Photos", @"H:\Photos") with { CompareMode = "Fast" },
                Pair("large", "Large files", @"D:\Large", @"H:\Large") with { CompareMode = "Checksum" }
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);

        await vm.StartRunFromProfileWithDeepVerifyAsync(summary);

        var preparation = Assert.Single(client.RunPreparationCalls);
        Assert.Equal(["Checksum", "Checksum"], preparation.FolderPairs.Select(pair => pair.CompareMode).ToArray());
        await vm.StartRunFromProfileAsync(summary);
        Assert.Equal(2, client.RunPreparationCalls.Count);
        Assert.Equal(["Fast", "Fast"], client.RunPreparationCalls.Last().FolderPairs.Select(pair => pair.CompareMode));
        Assert.All(vm.PairsStep.ToPairs(), pair => Assert.Equal(CompareMode.Fast, pair.CompareMode));
        Assert.Equal("Fast", client.ProfilesByName["backup"].FolderPairs[0].CompareMode);
        Assert.Equal("Checksum", client.ProfilesByName["backup"].FolderPairs[1].CompareMode);
        Assert.Empty(client.SaveProfileCalls);
        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
    }

    [Fact]
    public async Task NextAsync_FromPairs_WithOnlySkippedFailureAndZeroActionPlan_AllowsReviewButNotRun()
    {
        var client = new FakeOrchestratorControlClient();
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                Pair("photos", "Photos", @"D:\Photos", @"H:\Photos"),
                Pair("docs", "Docs", @"D:\Docs", @"H:\Docs")
            ],
            Endpoints: []);
        client.RunPreparationResultFactory = request =>
        {
            var plan = new PlanResultDto(
                PlanPath: @"C:\scratch\photos.plan.json",
                LeftRoot: @"D:\Photos",
                RightRoot: @"H:\Photos",
                SyncMode: "OneWayLeftToRight",
                CompareMode: "Checksum",
                TotalActions: 0,
                CopyNew: 0,
                CopyOverwrite: 0,
                Skipped: 0,
                TotalCopyBytes: 0,
                Actions: []);
            return PreparationResult(
                request,
                plans: [plan],
                pairResults:
                [
                    new RunPreparationPairResultDto(
                        "photos",
                        "Photos",
                        @"D:\Photos",
                        @"H:\Photos",
                        "Planned",
                        plan),
                    new RunPreparationPairResultDto(
                        "docs",
                        "Docs",
                        @"D:\Docs",
                        @"H:\Docs",
                        "SkippedFailed",
                        Plan: null,
                        FailureKind: "EndpointReturnedError",
                        FailureMessage: "Endpoint scan failed.")
                ]);
        };
        var vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(summary);

        await vm.NextAsync();

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.False(vm.CanGoNext);
        Assert.False(vm.ShowRunButton);
        Assert.True(vm.PlanReviewStep.HasPreparationWarning);
        Assert.Contains("Endpoint scan failed", vm.WizardStatusText);
        Assert.True(vm.ShowPreparationSummaryBand);
        Assert.Contains("1 folder pair skipped", vm.PreparationSummaryText);
        Assert.False(vm.ShowRunButton);
        Assert.False(vm.CanSubmit);
        Assert.True(vm.PlanReviewStep.HasNoActions);
        Assert.Contains("Docs", vm.PlanReviewStep.PreparationWarningText);
    }

    [Fact]
    public async Task NextAsync_FromPairs_RequestsRunLevelPreparationFromPresentation()
    {
        var calls = new List<string>();
        var client = new FakeOrchestratorControlClient();
        client.RunPreparationResultFactory = request =>
        {
            calls.Add($"prepare:{string.Join(",", request.FolderPairs.Select(pair => pair.Id))}");
            return PreparationResult(request);
        };
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                FastPair("photos", "Photos", @"D:\Photos", @"H:\Photos"),
                FastPair("docs", "Docs", @"D:\Docs", @"H:\Docs")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(summary);

        await vm.NextAsync();

        Assert.Equal(["prepare:photos,docs"], calls);
        var prepare = Assert.Single(client.RunPreparationCalls);
        Assert.Equal(["photos", "docs"], prepare.FolderPairs.Select(pair => pair.Id).ToArray());
    }

    [Fact]
    public async Task NextAsync_FromPairs_KeepsEarlierWarningsVisibleWhilePreparingLaterPairs()
    {
        var client = new FakeOrchestratorControlClient
        {
            RunPreparationResultFactory = request => PreparationResult(
                request,
                issues:
                [
                    new PreflightIssueDto("Warning", "PREFLIGHT_RIGHT_MISSING", "first warning", null),
                    new PreflightIssueDto("Warning", "PREFLIGHT_RIGHT_MISSING", "second warning", null)
                ])
        };
        client.PlanResultFactory = request => new PlanResultDto(
            PlanPath: $@"C:\scratch\{client.PlanCalls.Count}.plan.json",
            LeftRoot: request.LeftManifestPath,
            RightRoot: request.RightManifestPath,
            SyncMode: request.SyncMode,
            CompareMode: request.CompareMode,
            TotalActions: 0,
            CopyNew: 0,
            CopyOverwrite: 0,
            Skipped: 0,
            TotalCopyBytes: 0,
            Actions: []);
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1",
            "p1",
            "Backup",
            FolderPairs:
            [
                Pair("photos", "Photos", @"D:\Photos", @"H:\Photos"),
                Pair("docs", "Docs", @"D:\Docs", @"H:\Docs")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(summary);

        await vm.NextAsync();

        Assert.Equal(2, vm.PreflightStep.WarningCount);
        Assert.Contains(vm.PreflightStep.Issues, i => i.Message == "first warning");
        Assert.Contains(vm.PreflightStep.Issues, i => i.Message == "second warning");
    }

    [Fact]
    public async Task Submit_RequiresPlanAndJobName()
    {
        var vm = new NewJobWizardViewModel(new FakeOrchestratorControlClient())
        {
            CurrentStep = WizardStep.Submit
        };
        Assert.False(vm.CanSubmit);

        vm.PlanPath = @"C:\plan.json";
        Assert.False(vm.CanSubmit);

        vm.JobName = "Photos";
        Assert.True(vm.CanSubmit);

        await vm.SubmitAsync();
        Assert.NotNull(vm.LastSubmittedRunId);
    }

    [Fact]
    public async Task Submit_PostsSubmitDtoToClient()
    {
        var client = new FakeOrchestratorControlClient();
        var vm = new NewJobWizardViewModel(client)
        {
            CurrentStep = WizardStep.Submit,
            JobName = "Photos",
            PlanPath = @"C:\plan.json"
        };
        await vm.SubmitAsync();
        var sent = Assert.Single(client.Submissions);
        Assert.Equal(@"C:\plan.json", sent.PlanPath);
        Assert.False(sent.SafetyOverrideApproved);
        Assert.Equal("Photos", sent.JobName);
        Assert.Null(sent.JobDefinitionName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Submit_WhenServiceIsDownCanRetryRunWithoutLosingReview(bool timeout)
    {
        var client = new FakeOrchestratorControlClient();
        var vm = new NewJobWizardViewModel(client) { CurrentStep = WizardStep.PlanReview, JobName = "Photos" };
        vm.PlanReviewStep.Load(new PlanResultDto(
            PlanPath: @"C:\scratch\current.plan.json", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Fast", TotalActions: 1,
            CopyNew: 1, CopyOverwrite: 0, Skipped: 0, TotalCopyBytes: 10,
            Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "MissingRight", 10)],
            PlanRevision: "same-revision"));
        client.DestinationSpaceCheckResultFactory = _ => timeout
            ? throw new TaskCanceledException("Transport timeout")
            : throw new HttpRequestException("Service offline");

        await vm.SubmitAsync();
        Assert.True(vm.IsSubmitMessageFailure);
        Assert.Contains("Orchestrator", vm.SubmitMessage);
        Assert.Contains("Run", vm.SubmitMessage);
        Assert.Empty(client.Submissions);
        Assert.Empty(client.PlanApprovalCalls);
        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.True(vm.SubmitCommand.CanExecute(null));

        client.DestinationSpaceCheckResultFactory = null;
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.Equal(2, client.DestinationSpaceCheckCalls.Count);
        Assert.Equal("same-revision", Assert.Single(client.Submissions).PlanRevision);
        Assert.NotNull(vm.LastSubmittedRunId);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Submit_OnlyConfirmedRefusalReleasesTheReviewedRequest(bool group, bool confirmed)
    {
        var client = new FakeOrchestratorControlClient
        {
            PlanResultFactory = req => new($@"C:\scratch\{Guid.NewGuid():N}.plan.json", "L", "R",
                req.SyncMode, req.CompareMode, 1, 1, 0, 0, 100,
                [new("act", "a.bin", "CopyNew", "MissingRight", 100)], PlanRevision: "revision"),
            RefuseRun = id => new HttpRequestException("Review changed",
                new SubmissionRejection(confirmed ? id : new(Guid.NewGuid(), group), "plan-revision-changed", "Review changed"),
                System.Net.HttpStatusCode.Conflict)
        };
        var pairs = new[] { Pair("a", "A", @"D:\A", @"H:\A"), Pair("b", "B", @"D:\B", @"H:\B") }
            .Take(group ? 2 : 1).ToArray();
        client.ProfilesByName["backup"] = new("1", "p1", "Backup", pairs, []);
        var vm = new NewJobWizardViewModel(client);
        await vm.StartRunFromProfileAsync(new("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", pairs.Length));
        await vm.SubmitAsync();
        Guid LastId() => group ? client.GroupSubmissions[^1].RequestId : client.Submissions[^1].RequestId;
        var first = LastId();
        Assert.Null(vm.LastSubmittedRunId);
        Assert.Equal(confirmed, vm.RefreshReviewCommand.CanExecute(null));
        Assert.Equal(confirmed, vm.CanChangeReviewActions);
        Assert.True(vm.IsSubmitMessageFailure);
        if (confirmed)
        {
            Assert.Contains("Refresh", vm.SubmitMessage);
            await vm.RefreshReviewCommand.ExecuteAsync(null);
            Assert.Equal(2, client.RunPreparationCalls.Count);
        }
        else
        {
            Assert.Contains(first.ToString("D"), vm.SubmitMessage);
            vm.JobName = "Changed locally";
        }
        client.RefuseRun = null;
        await vm.SubmitAsync();
        Assert.Equal(confirmed, first != LastId());
        Assert.NotNull(vm.LastSubmittedRunId);
        if (!confirmed)
        {
            if (group) Assert.Same(client.GroupSubmissions[0], client.GroupSubmissions[1]);
            else Assert.Equal(client.Submissions[0], client.Submissions[1]);
            Assert.Equal(pairs.Length, client.PlanApprovalCalls.Count);
        }
    }

    [Fact]
    public async Task Submit_RetrySingleRunReusesTheReviewedRequestId()
    {
        var client = new FakeOrchestratorControlClient { DropNextSingleReply = true };
        var vm = new NewJobWizardViewModel(client)
        {
            CurrentStep = WizardStep.Submit,
            JobName = "Photos",
            PlanPath = @"C:\plan.json"
        };

        await vm.SubmitAsync();
        var first = Assert.Single(client.Submissions);
        Assert.NotEqual(Guid.Empty, first.RequestId);
        Assert.Null(vm.LastSubmittedRunId);

        await vm.SubmitAsync();

        Assert.Equal(2, client.Submissions.Count);
        Assert.Equal(first.RequestId, client.Submissions[1].RequestId);
        Assert.NotNull(vm.LastSubmittedRunId);
    }

    [Fact]
    public async Task Submit_ReviewedPlan_StaysOnReviewPlanAndAppliesLiveExecutionState()
    {
        var client = new FakeOrchestratorControlClient();
        var vm = new NewJobWizardViewModel(client)
        {
            CurrentStep = WizardStep.PlanReview,
            JobName = "Photos"
        };
        vm.PlanReviewStep.ConfigurePlanSafety(new PlanSafetyGuardOptions { MinimumActionCountForNewExtensionWave = 1 });
        vm.PlanReviewStep.Load(new PlanResultDto(
            PlanPath: @"C:\scratch\reviewed.plan.json",
            LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 10,
            Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "MissingRight", 10)],
            PlanRevision: "reviewed-revision"));
        var assessment = Assert.Single(vm.PlanReviewStep.ReviewedSafetyAssessments).Value;
        SubmittedRunEventArgs? submitted = null;
        vm.RunSubmitted += (_, run) => submitted = run;

        await vm.SubmitAsync();

        var sent = Assert.Single(client.Submissions);
        Assert.Equal(@"C:\scratch\reviewed.plan.json", sent.PlanPath);
        Assert.True(sent.SafetyOverrideApproved);
        Assert.Equal(assessment, sent.SafetyAssessmentRevision);
        Assert.Equal("reviewed-revision", sent.PlanRevision);
        Assert.Equal("reviewed-revision", Assert.Single(client.PlanApprovalCalls).PlanRevision);
        Assert.Empty(client.DirectionChangeCalls);
        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.False(vm.ShowRunButton);
        Assert.False(vm.CanSubmit);
        Assert.NotNull(submitted);
        Assert.False(submitted.IsGroup);
        Assert.Equal(vm.LastSubmittedRunId, submitted.RunId);

        var action = Assert.Single(vm.PlanReviewStep.Actions);
        Assert.Equal("Copy left to right", action.OperationLabel);
        Assert.Equal("Missing: right", action.StateLabel);

        client.EventsByRun[vm.LastSubmittedRunId!] =
        [
            new ActionEventDto(
                0,
                "act-0001",
                DateTimeOffset.UtcNow,
                ActionState.Approved,
                ActionState.Finalized,
                "done",
                "a.bin")
        ];

        await vm.RefreshReviewedRunExecutionAsync();

        Assert.Equal("Copy left to right", action.OperationLabel);
        Assert.Equal("Done", action.StateLabel);
        Assert.Equal("Done", action.ExecutionStateText);
    }

    [Fact]
    public async Task RefreshReviewedRunExecution_ReplacesStartedMessageWhenSingleRunCompletes()
    {
        var now = DateTimeOffset.UtcNow;
        var client = new FakeOrchestratorControlClient();
        var vm = new NewJobWizardViewModel(client)
        {
            CurrentStep = WizardStep.PlanReview,
            JobName = "Photos"
        };
        vm.PlanReviewStep.Load(new PlanResultDto(
            PlanPath: @"C:\scratch\reviewed.plan.json",
            LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 10,
            Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "MissingRight", 10)]));

        await vm.SubmitAsync();
        var runId = vm.LastSubmittedRunId!;
        client.JobStatuses[runId] = new JobStatusDto(
            runId,
            JobStatus.Completed,
            now,
            now,
            TotalActions: 1,
            Approved: 0,
            CopyingToStaging: 0,
            DestinationVerifying: 0,
            Finalized: 1,
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false);

        await vm.RefreshReviewedRunExecutionAsync();

        Assert.Equal("Run succeeded.", vm.SubmitMessage);
        Assert.True(vm.IsSubmitMessageProminent);
        Assert.True(vm.IsSubmitMessageSuccess);
        Assert.False(vm.IsSubmitMessageFailure);
    }

    [Fact]
    public async Task RefreshReviewedRunExecution_ReplacesStartedMessageWhenGroupFails()
    {
        var now = DateTimeOffset.UtcNow;
        var client = new FakeOrchestratorControlClient();
        client.ReviewPlans["group-1"] = new JobReviewPlansDto(
            "group-1",
            "Photos",
            "photos",
            [
                new JobReviewPlanDto(
                0,
                "pair-1",
                "Pair 1",
                new PlanResultDto(
                    PlanPath: @"C:\scratch\pair-1.plan.json",
                    LeftRoot: "L1", RightRoot: "R1",
                    SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
                    TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Skipped: 0,
                    TotalCopyBytes: 10,
                    Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "MissingRight", 10)])),
                new JobReviewPlanDto(
                1,
                "pair-2",
                "Pair 2",
                new PlanResultDto(
                    PlanPath: @"C:\scratch\pair-2.plan.json",
                    LeftRoot: "L2", RightRoot: "R2",
                    SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
                    TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Skipped: 0,
                    TotalCopyBytes: 10,
                    Actions: [new PlanActionDto("act-0002", "b.bin", "CopyNew", "MissingRight", 10)]))
            ]);
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            now,
            now,
            JobStatus.Failed,
            @"C:\jobs\_groups\group-1",
            [
                new JobGroupChildDto("child-1", @"C:\scratch\pair-1.plan.json", "pair-1", "Pair 1", JobStatus.Failed, @"C:\jobs\child-1", now),
                new JobGroupChildDto("child-2", @"C:\scratch\pair-2.plan.json", "pair-2", "Pair 2", JobStatus.Completed, @"C:\jobs\child-2", now)
            ],
            DisplayName: "Photos"));
        var vm = new NewJobWizardViewModel(client);

        await vm.LoadReviewedRunAsync("group-1");
        await vm.RefreshReviewedRunExecutionAsync();

        Assert.Equal("Run failed. Review the State column for failed actions.", vm.SubmitMessage);
    }

    [Fact]
    public async Task RefreshReviewedRunExecution_ForRunningRecoveredGroup_DoesNotShowFailedMessage()
    {
        var now = DateTimeOffset.UtcNow;
        var client = new FakeOrchestratorControlClient();
        client.ReviewPlans["group-1"] = new JobReviewPlansDto(
            "group-1",
            "Photos",
            "photos",
            [
                new JobReviewPlanDto(
                    0,
                    "pair-1",
                    "Pair 1",
                    new PlanResultDto(
                        PlanPath: @"C:\scratch\pair-1.plan.json",
                        LeftRoot: "L1", RightRoot: "R1",
                        SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
                        TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Skipped: 0,
                        TotalCopyBytes: 10,
                        Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "MissingRight", 10)]))
            ]);
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            now,
            now,
            JobStatus.Running,
            @"C:\jobs\_groups\group-1",
            [
                new JobGroupChildDto("child-1", @"C:\scratch\pair-1.plan.json", "pair-1", "Pair 1", JobStatus.Running, @"C:\jobs\child-1", now)
            ],
            DisplayName: "Photos"));
        client.EventsByRun["child-1"] =
        [
            new ActionEventDto(
                0,
                "act-0001",
                now,
                ActionState.CopiedToStaging,
                ActionState.DestinationVerifying,
                "Reconciled destination endpoint verification progress.",
                "a.bin")
        ];
        var vm = new NewJobWizardViewModel(client);

        await vm.LoadReviewedRunAsync("group-1");
        await vm.RefreshReviewedRunExecutionAsync();

        Assert.Contains("reconstructed live execution state", vm.SubmitMessage);
        Assert.DoesNotContain("Run failed", vm.SubmitMessage);
        Assert.Equal(ActionState.DestinationVerifying, Assert.Single(vm.PlanReviewStep.Actions).ExecutionState);
    }

    [Fact]
    public async Task LoadReviewedRun_GroupChildEventsNotReadyStillAppliesSiblingEvents()
    {
        var now = DateTimeOffset.UtcNow;
        var client = new FakeOrchestratorControlClient();
        client.ReviewPlans["group-1"] = new JobReviewPlansDto(
            "group-1",
            "Backup",
            "backup",
            [
                new JobReviewPlanDto(
                    0,
                    "photos",
                    "Photos",
                    new PlanResultDto(
                        PlanPath: @"C:\Jobs\child-1\plan.json",
                        LeftRoot: @"D:\Photos",
                        RightRoot: @"H:\Photos",
                        SyncMode: "OneWayLeftToRight",
                        CompareMode: "Checksum",
                        TotalActions: 1,
                        CopyNew: 1,
                        CopyOverwrite: 0,
                        Skipped: 0,
                        TotalCopyBytes: 10,
                        Actions:
                        [
                            new PlanActionDto("act-0001", "photo.jpg", "CopyNew", "MissingRight", 10)
                        ])),
                new JobReviewPlanDto(
                    1,
                    "docs",
                    "Docs",
                    new PlanResultDto(
                        PlanPath: @"C:\Jobs\child-2\plan.json",
                        LeftRoot: @"D:\Docs",
                        RightRoot: @"H:\Docs",
                        SyncMode: "OneWayLeftToRight",
                        CompareMode: "Checksum",
                        TotalActions: 1,
                        CopyNew: 1,
                        CopyOverwrite: 0,
                        Skipped: 0,
                        TotalCopyBytes: 10,
                        Actions:
                        [
                            new PlanActionDto("act-0001", "doc.txt", "CopyNew", "MissingRight", 10)
                        ]))
            ]);
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            now,
            now,
            JobStatus.Running,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto("child-1", @"C:\Jobs\child-1\plan.json", "photos", "Photos", JobStatus.Created, null, null),
                new JobGroupChildDto("child-2", @"C:\Jobs\child-2\plan.json", "docs", "Docs", JobStatus.Running, @"C:\Jobs\child-2", now)
            ],
            DisplayName: "Backup",
            JobDefinitionName: "backup"));
        client.EventRunsThatThrow.Add("child-1");
        client.EventsByRun["child-2"] =
        [
            new ActionEventDto(
                0,
                "act-0001",
                now,
                ActionState.Approved,
                ActionState.CopyingToStaging,
                "copying",
                "doc.txt")
        ];

        var vm = new NewJobWizardViewModel(client);

        await vm.LoadReviewedRunAsync("group-1");

        var photosAction = vm.PlanReviewStep.Actions.Single(a => a.PlanIndex == 0);
        var docsAction = vm.PlanReviewStep.Actions.Single(a => a.PlanIndex == 1);
        Assert.Null(photosAction.ExecutionState);
        Assert.Equal(ActionState.CopyingToStaging, docsAction.ExecutionState);
        Assert.Equal("Copying", docsAction.StateLabel);
        Assert.Contains(client.EventRequests, r => r.RunId == "child-1" && r.Since == 0);
        Assert.Contains(client.EventRequests, r => r.RunId == "child-2" && r.Since == 0);
    }

    [Fact]
    public async Task Submit_ReviewedPlan_DoesNotFailWhenNewRunEventsAreNotReadyYet()
    {
        var client = new FakeOrchestratorControlClient
        {
            ThrowOnAnyEventRequest = true
        };
        var vm = new NewJobWizardViewModel(client)
        {
            CurrentStep = WizardStep.PlanReview,
            JobName = "Photos"
        };
        vm.PlanReviewStep.Load(new PlanResultDto(
            PlanPath: @"C:\scratch\reviewed.plan.json",
            LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 10,
            Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "MissingRight", 10)]));

        await vm.SubmitAsync();

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.False(vm.ShowRunButton);
        Assert.Contains("Run started", vm.SubmitMessage);
        Assert.DoesNotContain("Run failed", vm.SubmitMessage);
        Assert.False(vm.IsSubmitMessageProminent);
        Assert.Empty(client.EventRequests);
        Assert.Equal("Missing: right", Assert.Single(vm.PlanReviewStep.Actions).StateLabel);
    }

    [Fact]
    public async Task Submit_NormalizesManualSubmitPaths()
    {
        var client = new FakeOrchestratorControlClient();
        var vm = new NewJobWizardViewModel(client)
        {
            CurrentStep = WizardStep.Submit,
            JobName = "\tPhotos  ",
            PlanPath = "\tC:\\plan.json  "
        };

        await vm.SubmitAsync();

        Assert.Equal("Photos", vm.JobName);
        Assert.Equal(@"C:\plan.json", vm.PlanPath);
        var sent = Assert.Single(client.Submissions);
        Assert.Equal(@"C:\plan.json", sent.PlanPath);
    }

    [Fact]
    public async Task RefreshProfiles_PopulatesAvailableProfiles()
    {
        var client = new FakeOrchestratorControlClient();
        client.Profiles.Add(new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2));
        client.Profiles.Add(new ProfileSummaryDto("photos", @"C:\profiles\photos.profile.json", "p2", "Photos", 1));

        var vm = new NewJobWizardViewModel(client);
        await vm.RefreshProfilesAsync();

        Assert.Equal(2, vm.PairsStep.AvailableProfiles.Count);
        Assert.Equal(0, client.ClearCompletedWizardTaskCalls);
    }

    [Fact]
    public async Task RefreshProfiles_DoesNotRequireSingularEndpointJobRoot()
    {
        var client = new FakeOrchestratorControlClient
        {
            Health = new OrchestratorHealth(
                "ok",
                "orchestrator",
                "0.94 beta")
        };

        var vm = new NewJobWizardViewModel(client);
        await vm.RefreshProfilesAsync();

        Assert.True(vm.CanSubmit is false);
    }

    [Fact]
    public async Task RefreshProfiles_AppliesPlanSafetyConfigurationFromOrchestratorHealth()
    {
        var client = new FakeOrchestratorControlClient
        {
            Health = new OrchestratorHealth(
                "ok",
                "orchestrator",
                "0.94 beta",
                Configuration: new RuntimeConfigurationDto
                {
                    PlanSafety = new PlanSafetyGuardOptions
                    {
                        MinimumActionCountForNewExtensionWave = 100
                    },
                    UserInterface = new UserInterfaceOptions
                    {
                        PlayCompletionSounds = false
                    }
                })
        };

        var vm = new NewJobWizardViewModel(client);
        await vm.RefreshProfilesAsync();
        vm.PlanReviewStep.Load(new PlanResultDto(
            PlanPath: "p", LeftRoot: "L", RightRoot: "R",
            SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
            TotalActions: 50, CopyNew: 50, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 5000,
            Actions: Enumerable.Range(1, 50)
                .Select(i => new PlanActionDto(
                    $"act-{i:0000}",
                    $"photos/photo-{i:0000}.jpg",
                    "CopyNew",
                    "MissingRight",
                    100))
                .ToArray()));

        Assert.False(vm.PlanReviewStep.HasSafetyWarning);
        Assert.False(vm.PlayCompletionSounds);
        Assert.False(vm.RunDetails.PlayCompletionSounds);
    }

    [Fact]
    public async Task InitializeFreshDefinition_ResetsOnlyThisWindowAndPreservesOtherPreparations()
    {
        var client = new FakeOrchestratorControlClient();
        client.WizardTasks.Add(new WizardTaskDto(
            "old-completed", "RunPreparation", "Succeeded",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            new WizardTaskProgressDto("Preparation complete.", 1, 0, 1, null),
            null, null, null));
        client.WizardTasks.Add(new WizardTaskDto(
            "still-running", "RunPreparation", "Running",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null,
            new WizardTaskProgressDto("Preparing...", 0, 0, 0, null),
            null, null, null));

        var vm = new NewJobWizardViewModel(client);
        vm.JobName = "Photos";
        vm.PairsStep.LeftPath = @"C:\Source";
        vm.PairsStep.RightPath = @"H:\Dest";
        Assert.True(vm.IsDefinitionInProgress);

        await vm.InitializeFreshDefinitionAsync();

        Assert.Equal(0, client.ClearWizardTaskCalls);
        Assert.Equal(["old-completed", "still-running"], client.WizardTasks.Select(task => task.TaskId));
        Assert.Equal(WizardStep.Pairs, vm.CurrentStep);
        Assert.Null(vm.JobName);
        Assert.Null(vm.PairsStep.LeftPath);
        Assert.Null(vm.PairsStep.RightPath);
        Assert.False(vm.IsDefinitionInProgress);
        Assert.Equal("Run job", vm.NavigationLabel);
    }

    [Fact]
    public void DefinitionNavigationLabel_SwitchesBetweenNewAndCurrentDefinition()
    {
        var vm = new NewJobWizardViewModel(new FakeOrchestratorControlClient());

        Assert.Equal("Run job", vm.NavigationLabel);
        vm.PairsStep.LeftPath = @"C:\Source";
        vm.JobName = "Photos";

        Assert.True(vm.IsDefinitionInProgress);
        Assert.Equal("Run", vm.NavigationLabel);

        vm.BeginFreshDefinition();

        Assert.False(vm.IsDefinitionInProgress);
        Assert.Equal("Run job", vm.NavigationLabel);
    }

    [Fact]
    public async Task ApplyProfile_LoadsFirstPairIntoPairsStep()
    {
        var client = new FakeOrchestratorControlClient();
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "First", true,
                    @"D:\Photos", @"H:\Backup\Photos",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "Ignore", "LeaveUnresolved")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(new ProfileSummaryDto("backup", "p", "p1", "Backup", 1));

        Assert.Equal(@"D:\Photos", vm.PairsStep.LeftPath);
        Assert.Equal(@"H:\Backup\Photos", vm.PairsStep.RightPath);
        Assert.Equal(SyncMode.OneWayLeftToRight, vm.PairsStep.SyncMode);
        Assert.Equal(CompareMode.Checksum, vm.PairsStep.CompareMode);
        Assert.Equal("Backup", vm.JobName);
        Assert.True(vm.CanGoNext);
    }

    [Fact]
    public async Task StartRunFromProfile_PreparesRunWithoutSavingDuplicateDefinition()
    {
        var client = new FakeOrchestratorControlClient();
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 1);
        client.Profiles.Add(summary);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "First", true,
                    @"D:\Photos", @"H:\Backup\Photos",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "Ignore", "LeaveUnresolved")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        await vm.StartRunFromProfileAsync(summary);

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.Single(client.PreflightCalls);
        Assert.Single(client.RunPreparationCalls);
        Assert.Single(client.PlanCalls);
        Assert.Equal(0, client.ClearCompletedWizardTaskCalls);
        Assert.Empty(client.SaveProfileCalls);
        Assert.Equal("Backup", vm.JobName);
        Assert.Equal("Review: Backup", vm.PageTitle);
        Assert.Equal("Review: Backup", vm.PlanReviewTitle);
        Assert.Contains("Preflight complete", vm.WizardStatusText);
        Assert.Contains("Plan ready", vm.WizardStatusText);
        Assert.True(vm.ShowPreparationReviewSurface);
        Assert.True(vm.ShowPreparationSummaryBand);
        Assert.False(vm.ShowPreparationProgressArea);
        Assert.False(vm.ShowPlanReviewRows);
        Assert.Contains("no changes found", vm.PreparationSummaryText);
    }

    [Fact]
    public async Task StartRunFromProfile_DoesNotClearTerminalWizardTasksBeforePreparingRun()
    {
        var now = DateTimeOffset.UtcNow;
        var client = new FakeOrchestratorControlClient();
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 1);
        client.Profiles.Add(summary);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "First", true,
                    @"D:\Photos", @"H:\Backup\Photos",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "Ignore", "LeaveUnresolved")
            ],
            Endpoints: []);
        client.WizardTasks.Add(new WizardTaskDto(
            "completed-preparation",
            "RunPreparation",
            "Succeeded",
            now,
            now,
            now,
            new WizardTaskProgressDto("Preparation complete.", 0, 0, 0, null),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null));

        var vm = new NewJobWizardViewModel(client);

        await vm.StartRunFromProfileAsync(summary);

        Assert.Contains(client.WizardTasks, task => task.TaskId == "completed-preparation");
        Assert.Equal(0, client.ClearCompletedWizardTaskCalls);
    }

    [Fact]
    public async Task StartRunFromProfile_ShowsPrepareScreenBeforeProfileLoadCompletes()
    {
        var client = new FakeOrchestratorControlClient
        {
            GetProfileDelayGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            GetProfileRequestedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 1);
        client.Profiles.Add(summary);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "First", true,
                    @"D:\Photos", @"H:\Backup\Photos",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "Ignore", "LeaveUnresolved")
            ],
            Endpoints: []);
        var vm = new NewJobWizardViewModel(client);

        var startTask = vm.StartRunFromProfileAsync(summary);
        await client.GetProfileRequestedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.Equal("Backup", vm.JobName);
        Assert.Equal("Review: Backup", vm.PageTitle);
        Assert.False(vm.ShowBuildReviewPlanPanel);
        Assert.True(vm.ShowPreparationProgressArea);
        Assert.False(vm.ShowPlanReviewRows);
        Assert.True(vm.CompareStep.IsRunning);
        Assert.True(vm.CompareStep.IsLiveProgressIndeterminate);
        Assert.Equal("Running preflight checks...", vm.PreflightStep.PreflightStatusText);
        Assert.Equal("AegisSync is checking paths and safety rules before building the review plan.", vm.PreflightStep.PreflightGuidanceText);
        Assert.Equal("Starting endpoint preparation...", vm.CompareStep.DisplayStatusText);
        Assert.Equal("Waiting for first endpoint progress...", vm.CompareStep.ActivitySummaryText);
        Assert.Contains("Loading job 'Backup'", vm.WizardStatusText);
        Assert.False(startTask.IsCompleted);

        client.GetProfileDelayGate.SetResult();
        await startTask;
    }

    [Fact]
    public async Task NextAfterApplyProfile_PreparesRunWithoutSavingDuplicateDefinition()
    {
        var client = new FakeOrchestratorControlClient();
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 1);
        client.Profiles.Add(summary);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "First", true,
                    @"D:\Photos", @"H:\Backup\Photos",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "Ignore", "LeaveUnresolved")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(summary);
        await vm.NextAsync();

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.Single(client.PreflightCalls);
        Assert.Single(client.RunPreparationCalls);
        Assert.Single(client.PlanCalls);
        Assert.Empty(client.SaveProfileCalls);
        Assert.Contains("Preflight complete", vm.WizardStatusText);
        Assert.Contains("Plan ready", vm.WizardStatusText);
        Assert.True(vm.ShowPreparationReviewSurface);
        Assert.True(vm.ShowPreparationSummaryBand);
        Assert.False(vm.ShowPreparationProgressArea);
        Assert.False(vm.ShowPlanReviewRows);
        Assert.Contains("no changes found", vm.PreparationSummaryText);
    }

    [Fact]
    public async Task CloseFocusedSurface_FromProfileRunReview_ReturnsToJobsInsteadOfPairsForm()
    {
        var client = new FakeOrchestratorControlClient();
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 1);
        client.Profiles.Add(summary);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "First", true,
                    @"D:\Photos", @"H:\Backup\Photos",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "Ignore", "LeaveUnresolved")
            ],
            Endpoints: []);
        client.PlanResultFactory = req => new PlanResultDto(
            PlanPath: @"C:\scratch\backup.plan.json",
            LeftRoot: "L",
            RightRoot: "R",
            SyncMode: req.SyncMode,
            CompareMode: req.CompareMode,
            TotalActions: 1,
            CopyNew: 1,
            CopyOverwrite: 0,
            Skipped: 0,
            TotalCopyBytes: 10,
            Actions: [new PlanActionDto("act-0001", "photo.jpg", "CopyNew", "MissingRight", 10)]);
        var returnedToJobs = false;
        var vm = new NewJobWizardViewModel(client);
        vm.ReturnToJobsRequested += (_, _) => returnedToJobs = true;
        await vm.StartRunFromProfileAsync(summary);

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.True(vm.ShowPlanReviewRows);

        await vm.CloseFocusedSurfaceAsync();

        Assert.True(returnedToJobs);
        Assert.Equal(WizardStep.Pairs, vm.CurrentStep);
        Assert.Null(vm.JobName);
        Assert.Null(vm.WizardStatusText);
    }

    [Fact]
    public async Task CloseFocusedSurface_StopsLocalPollingWhenRemoteCancellationIsStillPending()
    {
        var client = new FakeOrchestratorControlClient
        {
            CancelWizardTaskLeavesTaskCancelling = true,
            RunPreparationTaskStartedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            StartRunPreparationTaskFactory = _ => Task.FromResult(new WizardTaskDto(
                TaskId: "prep-still-cancelling",
                Kind: "RunPreparation",
                Status: "Running",
                CreatedAt: DateTimeOffset.UtcNow,
                StartedAt: DateTimeOffset.UtcNow,
                CompletedAt: null,
                Progress: new WizardTaskProgressDto("Preparing run...", 0, 0, 0, null),
                PlanResult: null,
                PreflightResult: null,
                ErrorMessage: null,
                PreparationSnapshot: null))
        };
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 1);
        client.Profiles.Add(summary);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "First", true,
                    @"D:\Photos", @"H:\Backup\Photos",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "Ignore", "LeaveUnresolved")
            ],
            Endpoints: []);
        var returnedToJobs = false;
        var vm = new NewJobWizardViewModel(client);
        vm.ReturnToJobsRequested += (_, _) => returnedToJobs = true;

        var startTask = vm.StartRunFromProfileAsync(summary);
        await client.RunPreparationTaskStartedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(vm.IsPreparingPlanReview);
        client.CancelWizardFailure = new TaskCanceledException("Cancellation timed out");
        await vm.CloseFocusedSurfaceAsync();
        Assert.False(returnedToJobs);
        Assert.Contains("Cancellation timed out", vm.SubmitMessage);
        Assert.Equal(0, client.DiscardReviewCalls);
        Assert.True(vm.CanCloseFocusedSurface);

        client.CancelWizardFailure = null;
        await vm.CloseFocusedSurfaceAsync();
        await startTask.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.True(returnedToJobs);
        Assert.Equal(["prep-still-cancelling", "prep-still-cancelling"], client.WizardTaskCancelCalls);
        Assert.Equal(WizardStep.Pairs, vm.CurrentStep);
    }

    [Fact]
    public async Task SelectingProfile_LoadsItsFirstPairIntoPairsStep()
    {
        var client = new FakeOrchestratorControlClient();
        var summary = new ProfileSummaryDto("backup", "p", "p1", "Backup", 1);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                new FolderPairDto(
                    "pair-1", "First", true,
                    @"D:\Photos", @"H:\Backup\Photos",
                    null, null,
                    "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
                    "Ignore", "LeaveUnresolved")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        vm.PairsStep.SelectedProfile = summary;
        await Task.Delay(50);

        Assert.Equal(@"D:\Photos", vm.PairsStep.LeftPath);
        Assert.Equal(@"H:\Backup\Photos", vm.PairsStep.RightPath);
        Assert.True(vm.CanGoNext);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MultiPairProfile_ReviewsCombinedPlan_AndSubmitsAllPlans(bool dropFirstReply)
    {
        var client = new FakeOrchestratorControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto([])
        };
        client.PlanResultFactory = req =>
        {
            var index = client.PlanCalls.Count;
            return new PlanResultDto(
                PlanPath: $@"C:\scratch\pair-{index}.plan.json",
                LeftRoot: "L", RightRoot: "R",
                SyncMode: req.SyncMode, CompareMode: req.CompareMode,
                TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Skipped: 0,
                TotalCopyBytes: 100,
                Actions:
                [
                    new PlanActionDto($"act-{index:0000}", "a.bin", "CopyNew", "MissingRight", 100)
                ]);
        };
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                Pair("photos", "Photos", @"D:\Photos", @"H:\Photos"),
                Pair("docs", "Docs", @"D:\Docs", @"H:\Docs")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(summary);

        Assert.Equal(2, vm.PairsStep.JobPairs.Count);

        await vm.NextAsync(); // prepare both pairs, then show the combined review

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.False(vm.ShowNextButton);
        Assert.True(vm.ShowRunButton);
        Assert.Equal("2 folder pairs prepared", vm.CurrentPairLabel);
        Assert.True(vm.ShowPreparationSummaryBand);
        Assert.Equal(2, vm.PlanReviewStep.Actions.Count);
        Assert.Equal(2, client.PreflightCalls.Count);
        Assert.Single(client.RunPreparationCalls);
        Assert.Equal(2, client.PlanCalls.Count);
        Assert.Equal("2 folder pairs prepared", vm.CurrentPairLabel);
        Assert.Contains("2 action", vm.PlanReviewStep.Summary);

        var firstAction = vm.PlanReviewStep.Actions.First(a => a.FolderPairId == "photos");
        firstAction.Approval = "Ignore";
        SubmittedRunEventArgs? submitted = null;
        vm.RunSubmitted += (_, run) => submitted = run;

        client.DropNextGroupReply = dropFirstReply;
        if (dropFirstReply)
        {
            client.SavePlanApprovalRevision = plan => plan with
            {
                PlanPath = plan.PlanPath.Replace(".plan.json", ".approved.plan.json", StringComparison.Ordinal),
                PlanRevision = "new-approved-revision"
            };
        }

        await vm.SubmitAsync();
        if (dropFirstReply)
        {
            Assert.Null(vm.LastSubmittedRunId);
            Assert.Contains("Could not confirm group submission", vm.SubmitMessage);
            var originalRequest = Assert.Single(client.GroupSubmissions);
            Assert.All(originalRequest.Plans, plan => Assert.EndsWith(".approved.plan.json", plan.PlanPath));
            await vm.SubmitAsync();
            Assert.Equal(2, client.GroupSubmissions.Count);
            Assert.Same(originalRequest, client.GroupSubmissions[1]);
        }

        Assert.Empty(client.DirectionChangeCalls);
        Assert.Equal(2, client.PlanApprovalCalls.Count);
        Assert.Equal("Ignore", client.PlanApprovalCalls[0].Actions.Single().Approval);
        Assert.Empty(client.Submissions);
        var group = client.GroupSubmissions[^1];
        Assert.Equal(2, group.Plans.Count);
        Assert.Equal("photos", group.Plans[0].FolderPairId);
        Assert.Equal("Docs", group.Plans[1].DisplayName);
        Assert.All(group.Plans, plan => Assert.False(plan.SafetyOverrideApproved));
        Assert.All(group.Plans, plan => Assert.Equal("backup", plan.JobDefinitionName));
        Assert.All(group.Plans, plan => Assert.Equal("Backup", plan.JobName));
        Assert.StartsWith("group-", vm.LastSubmittedRunId);
        Assert.Equal("Run started for 2 folder pairs.", vm.SubmitMessage);
        Assert.NotNull(submitted);
        Assert.True(submitted.IsGroup);
        Assert.Equal("backup", submitted.JobDefinitionName);
        Assert.Equal("Backup", submitted.DisplayName);
    }

    [Fact]
    public async Task MultiPairProfile_DestinationSpaceBlockDisablesRun()
    {
        var client = new FakeOrchestratorControlClient
        {
            PreflightResultFactory = _ => new PreflightResultDto([]),
            DestinationSpaceCheckResultFactory = _ => new PreflightResultDto(
            [
                new PreflightIssueDto(
                    "Error",
                    "PREFLIGHT_INSUFFICIENT_FREE_SPACE",
                    "Destination-space safety could not be proved for this grouped run.",
                    @"G:\")
            ])
        };
        client.PlanResultFactory = req =>
        {
            var index = client.PlanCalls.Count;
            return new PlanResultDto(
                PlanPath: $@"C:\scratch\pair-{index}.plan.json",
                LeftRoot: "L",
                RightRoot: @"G:\Dest",
                SyncMode: req.SyncMode,
                CompareMode: req.CompareMode,
                TotalActions: 1,
                CopyNew: 1,
                CopyOverwrite: 0,
                Skipped: 0,
                TotalCopyBytes: 100,
                Actions:
                [
                    new PlanActionDto($"act-{index:0000}", "a.bin", "CopyNew", "MissingRight", 100)
                ]);
        };
        var summary = new ProfileSummaryDto("backup", @"C:\profiles\backup.profile.json", "p1", "Backup", 2);
        client.ProfilesByName["backup"] = new ProfileDto(
            "1", "p1", "Backup",
            FolderPairs:
            [
                Pair("photos", "Photos", @"D:\Photos", @"G:\Photos"),
                Pair("docs", "Docs", @"D:\Docs", @"G:\Docs")
            ],
            Endpoints: []);

        var vm = new NewJobWizardViewModel(client);
        await vm.ApplyProfileAsync(summary);
        await vm.NextAsync();

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.True(vm.PlanReviewStep.HasExecutionBlock);
        Assert.Contains("Cannot run yet", vm.PlanReviewStep.ExecutionBlockText);
        Assert.False(vm.CanSubmit);
        Assert.Single(client.DestinationSpaceCheckCalls);
        Assert.Equal(2, client.DestinationSpaceCheckCalls[0].Plans.Count);

        await vm.SubmitAsync();

        Assert.Empty(client.Submissions);
        Assert.Empty(client.GroupSubmissions);
        Assert.Contains("Cannot run yet", vm.SubmitMessage);
    }

    [Fact]
    public async Task LoadJobDefinition_PreparesPreviousRunWithoutShowingPairsForm()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobDefinitions["run-1"] = new JobRunDefinitionDto(
            "run-1",
            "Photos",
            "photos",
            [
                Pair("old", "Old", @"D:\Old", @"H:\Old")
            ], "stable-id");
        client.Profiles.Add(new ProfileSummaryDto("renamed", "renamed.profile.json", "stable-id", "Photos", 1));
        client.ProfilesByName["renamed"] = new ProfileDto("1", "stable-id", "Photos",
            [Pair("photos", "Photos", @"D:\Photos", @"H:\Photos")], []);

        var vm = new NewJobWizardViewModel(client);

        await vm.LoadJobDefinitionAsync("run-1");
        Assert.Equal("photos", Assert.Single(Assert.Single(client.RunPreparationCalls).FolderPairs).Id);

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.Equal("Photos", vm.JobName);
        Assert.Equal("Review: Photos", vm.PageTitle);
        Assert.Single(vm.PairsStep.JobPairs);
        Assert.Single(client.PreflightCalls);
        Assert.Single(client.RunPreparationCalls);
        Assert.Single(client.PlanCalls);
        Assert.Contains("Preflight complete", vm.WizardStatusText);
        Assert.Contains("Plan ready", vm.WizardStatusText);
    }

    [Fact]
    public async Task RunAgainRejectsAReplacementDefinitionWithTheSameName()
    {
        var client = new FakeOrchestratorControlClient();
        client.JobDefinitions["run-1"] = new JobRunDefinitionDto("run-1", "Photos", "photos", [], "original");
        client.Profiles.Add(new ProfileSummaryDto("photos", "photos.profile.json", "replacement", "Photos", 1));
        var vm = new NewJobWizardViewModel(client);
        await vm.LoadJobDefinitionAsync("run-1");
        Assert.Empty(client.RunPreparationCalls);
        Assert.False(vm.CanSubmit);
        Assert.Contains("missing", vm.WizardStatusText);
    }

    [Fact]
    public async Task LoadReviewedRun_LoadsRetainedPlanReviewWithoutEnablingSubmit()
    {
        var client = new FakeOrchestratorControlClient();
        client.ReviewPlans["group-1"] = new JobReviewPlansDto(
            "group-1",
            "Backup",
            "backup",
            [
                new JobReviewPlanDto(
                    0,
                    "photos",
                    "Photos",
                    new PlanResultDto(
                        PlanPath: @"C:\Jobs\child-1\plan.json",
                        LeftRoot: @"D:\Photos",
                        RightRoot: @"H:\Photos",
                        SyncMode: "OneWayLeftToRight",
                        CompareMode: "Checksum",
                        TotalActions: 1,
                        CopyNew: 1,
                        CopyOverwrite: 0,
                        Skipped: 0,
                        TotalCopyBytes: 10,
                        Actions:
                        [
                            new PlanActionDto("act-0001", "photo.jpg", "CopyNew", "MissingRight", 10)
                        ]))
            ]);

        var vm = new NewJobWizardViewModel(client);

        await vm.LoadReviewedRunAsync("group-1");

        Assert.Equal(WizardStep.PlanReview, vm.CurrentStep);
        Assert.Equal("Backup", vm.JobName);
        Assert.Equal("Review: Backup", vm.PlanReviewTitle);
        Assert.True(vm.PlanReviewStep.HasPlan);
        Assert.Single(vm.PlanReviewStep.Actions);
        Assert.Equal("Photos", vm.CurrentPairLabel);
        Assert.False(vm.ShowRunButton);
        Assert.False(vm.CanSubmit);
        Assert.True(vm.ShowPreparationSummaryBand);
        Assert.True(vm.ShowPreparationSummaryDetails);
        Assert.Equal("Preparation complete.", vm.PreparationSummaryTitle);
        Assert.Contains("1 action", vm.PreparationSummaryText);
        Assert.Contains("data", vm.PreparationSummaryText);
        Assert.Contains("Retained review plan", vm.WizardStatusText);
        Assert.Contains("reconstructed live execution state", vm.WizardStatusText);
        Assert.Contains("durable endpoint progress", vm.WizardStatusText);
        Assert.Contains("reconstructed live execution state", vm.SubmitMessage);
        Assert.Contains("will not submit another run", vm.SubmitMessage);
    }

    [Fact]
    public async Task RetainedReviewReadsFailureEventPublishedDuringTerminalStatusRequest()
    {
        var client = new FakeOrchestratorControlClient();
        const string runId = "retained-failure";
        SeedReviewPlan(client, runId);
        var now = DateTimeOffset.UtcNow;
        var running = new JobStatusDto(runId, JobStatus.Running, now, now, 1, 0, 1, 0, 0, 0, 0, 0, false, false);
        client.JobStatuses[runId] = running;
        var vm = new NewJobWizardViewModel(client);
        await vm.LoadReviewedRunAsync(runId);

        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.JobStatusRequestedSignals[runId] = requested;
        client.JobStatusDelayGates[runId] = gate;
        var refreshing = vm.RefreshReviewedRunExecutionAsync();
        await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));

        client.EventsByRun[runId] =
        [
            new(0, "act-0001", now, ActionState.CopyingToStaging, ActionState.Failed, "Failed copy.", "photo.jpg")
        ];
        client.JobStatuses[runId] = running with { Status = JobStatus.Failed, CopyingToStaging = 0, Failed = 1 };
        gate.SetResult();
        await refreshing;

        Assert.Contains("Run failed", vm.SubmitMessage);
        Assert.Equal(ActionState.Failed, Assert.Single(vm.PlanReviewStep.Actions).ExecutionState);
        Assert.False(vm.CanRefreshReviewedRunExecution);
    }

    [Fact]
    public async Task OldRetainedPollCannotPaintANewDraftOrChangeAnotherObserversCursor()
    {
        var client = new FakeOrchestratorControlClient();
        const string runId = "retained-1";
        SeedReviewPlan(client, runId);
        var now = DateTimeOffset.UtcNow;
        var running = new JobStatusDto(runId, JobStatus.Running, now, now, 1, 0, 1, 0, 0, 0, 0, 0, false, false);
        client.JobStatuses[runId] = running;
        var first = new NewJobWizardViewModel(client);
        var second = new NewJobWizardViewModel(client);
        await first.LoadReviewedRunAsync(runId);
        await second.LoadReviewedRunAsync(runId);

        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.JobStatusRequestedSignals[runId] = requested;
        client.JobStatusDelayGates[runId] = gate;
        client.JobStatusRequestsIgnoringCancellation.Add(runId);
        client.EventsByRun[runId] =
        [
            new(0, "act-0001", now, ActionState.CopyingToStaging, ActionState.Finalized, "done", "photo.jpg")
        ];
        var stale = first.RefreshReviewedRunExecutionAsync();
        await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));

        first.BeginFreshDefinition();
        first.JobName = "New draft";
        client.JobStatuses[runId] = running with { Status = JobStatus.Completed, Finalized = 1 };
        gate.SetResult();
        await stale;

        Assert.Equal("New draft", first.JobName);
        Assert.Equal(WizardStep.Pairs, first.CurrentStep);
        Assert.Null(first.SubmitMessage);
        Assert.Empty(first.PlanReviewStep.Actions);
        await second.RefreshReviewedRunExecutionAsync();
        Assert.Equal("Run succeeded.", second.SubmitMessage);
        Assert.Equal(ActionState.Finalized, Assert.Single(second.PlanReviewStep.Actions).ExecutionState);
        Assert.False(second.CanSubmit);
    }

    [Fact]
    public async Task LoadReviewedRun_ForRunningSingleRun_ShowsOverallExecutionProgress()
    {
        var now = DateTimeOffset.UtcNow;
        var client = new FakeOrchestratorControlClient();
        SeedReviewPlan(client, "run-1");
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1",
            JobStatus.Running,
            now,
            now,
            TotalActions: 1,
            Approved: 0,
            CopyingToStaging: 1,
            DestinationVerifying: 0,
            Finalized: 0,
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false,
            ExecutionProgress: new JobExecutionProgressDto(
                TotalCopyBytes: 100 * 1024 * 1024,
                CopiedBytes: 50 * 1024 * 1024,
                RemainingCopyBytes: 50 * 1024 * 1024,
                CurrentMegabytesPerSecond: 10,
                OneMinuteAverageMegabytesPerSecond: 8,
                CautiousEtaSeconds: 20,
                LastSampleAt: now,
                AverageWindowSeconds: 45,
                TotalVerifyBytes: 100 * 1024 * 1024,
                VerifiedBytes: 0,
                RemainingVerifyBytes: 100 * 1024 * 1024,
                CurrentVerifyMegabytesPerSecond: null,
                OneMinuteVerifyMegabytesPerSecond: null,
                EtaConfidence: EstimateConfidence.Low,
                CautiousEtaLowerBoundSeconds: 10,
                CautiousEtaUpperBoundSeconds: 40));
        var vm = new NewJobWizardViewModel(client);

        await vm.LoadReviewedRunAsync("run-1");

        Assert.True(vm.PlanReviewStep.HasRunExecutionProgress);
        Assert.Equal(25.0, vm.PlanReviewStep.RunExecutionProgressPercent);
        Assert.Equal("Overall 25%", vm.PlanReviewStep.RunExecutionProgressText);
        var sample = Assert.IsType<JobExecutionProgressDto>(vm.PlanReviewStep.RunExecutionProgress);
        const string waiting = "1 temporarily locked. Waiting for access to example.bin";
        vm.PlanReviewStep.SetRunExecutionProgress(sample with { FileWait = waiting });
        Assert.Equal(waiting, vm.PlanReviewStep.RunExecutionProgressText);
        Assert.Equal(25.0, vm.PlanReviewStep.RunExecutionProgressPercent);
        vm.PlanReviewStep.SetRunExecutionProgress(new(0, 0, 0, null, null, null, null,
            FileWait: waiting, IsTelemetryUnavailable: true));
        Assert.Equal(waiting, vm.PlanReviewStep.RunExecutionProgressText);
        Assert.True(vm.PlanReviewStep.IsRunProgressIndeterminate);
        Assert.Contains("unavailable", vm.PlanReviewStep.RunExecutionCopyProgressText);
        Assert.Contains("unavailable", vm.PlanReviewStep.RunExecutionVerifyProgressText);
        vm.PlanReviewStep.SetRunExecutionProgress(null);
        Assert.False(vm.PlanReviewStep.IsRunProgressIndeterminate);
        Assert.Equal("Overall 25% · Last reported", vm.PlanReviewStep.RunExecutionProgressText);
        vm.PlanReviewStep.SetRunExecutionProgress(sample);
        Assert.Equal("Overall 25%", vm.PlanReviewStep.RunExecutionProgressText);
        Assert.Contains("Copy 50 MB of 100 MB", vm.PlanReviewStep.RunExecutionCopyProgressText);
        Assert.Contains("ETA about", vm.PlanReviewStep.RunExecutionCopyProgressText);
        Assert.Contains("Verify 0 bytes of 100 MB", vm.PlanReviewStep.RunExecutionVerifyProgressText);
        Assert.Contains("Awaiting copy...", vm.PlanReviewStep.RunExecutionVerifyProgressText);
        Assert.DoesNotContain("ETA", vm.PlanReviewStep.RunExecutionVerifyProgressText);
        Assert.True(vm.PlanReviewStep.IsRunExecutionProgressDetailsExpanded);
        Assert.Equal("v", vm.PlanReviewStep.RunExecutionProgressDetailsGlyph);

        vm.PlanReviewStep.ToggleRunExecutionProgressDetailsCommand.Execute(null);

        Assert.False(vm.PlanReviewStep.IsRunExecutionProgressDetailsExpanded);
        Assert.Equal(">", vm.PlanReviewStep.RunExecutionProgressDetailsGlyph);

        vm.PlanReviewStep.ToggleRunExecutionProgressDetailsCommand.Execute(null);

        Assert.True(vm.PlanReviewStep.IsRunExecutionProgressDetailsExpanded);
        Assert.Equal("v", vm.PlanReviewStep.RunExecutionProgressDetailsGlyph);
    }

    [Fact]
    public async Task LoadReviewedRun_ForRunningSingleRunWithoutRate_ShowsEtaMeasuring()
    {
        var now = DateTimeOffset.UtcNow;
        var client = new FakeOrchestratorControlClient();
        SeedReviewPlan(client, "run-1");
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1",
            JobStatus.Running,
            now,
            now,
            TotalActions: 1,
            Approved: 0,
            CopyingToStaging: 1,
            DestinationVerifying: 0,
            Finalized: 0,
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false,
            ExecutionProgress: new JobExecutionProgressDto(
                TotalCopyBytes: 100 * 1024 * 1024,
                CopiedBytes: 10 * 1024 * 1024,
                RemainingCopyBytes: 90 * 1024 * 1024,
                CurrentMegabytesPerSecond: null,
                OneMinuteAverageMegabytesPerSecond: null,
                CautiousEtaSeconds: null,
                LastSampleAt: now,
                TotalVerifyBytes: 100 * 1024 * 1024,
                VerifiedBytes: 0,
                RemainingVerifyBytes: 100 * 1024 * 1024));
        var vm = new NewJobWizardViewModel(client);

        await vm.LoadReviewedRunAsync("run-1");

        Assert.True(vm.PlanReviewStep.HasRunExecutionProgress);
        Assert.Contains("ETA measuring copy speed...", vm.PlanReviewStep.RunExecutionCopyProgressText);
        Assert.Contains("Awaiting copy...", vm.PlanReviewStep.RunExecutionVerifyProgressText);
        Assert.DoesNotContain("ETA estimating", vm.PlanReviewStep.RunExecutionCopyProgressText);
        Assert.DoesNotContain("ETA", vm.PlanReviewStep.RunExecutionVerifyProgressText);
    }

    [Fact]
    public async Task LoadReviewedRun_ForRunningSingleRunWithCopyRateButNoVerifyRate_ShowsEtaWaitingForVerificationSpeed()
    {
        var now = DateTimeOffset.UtcNow;
        var client = new FakeOrchestratorControlClient();
        SeedReviewPlan(client, "run-1");
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1",
            JobStatus.Running,
            now,
            now,
            TotalActions: 1,
            Approved: 0,
            CopyingToStaging: 1,
            DestinationVerifying: 0,
            Finalized: 0,
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false,
            ExecutionProgress: new JobExecutionProgressDto(
                TotalCopyBytes: 100 * 1024 * 1024,
                CopiedBytes: 50 * 1024 * 1024,
                RemainingCopyBytes: 50 * 1024 * 1024,
                CurrentMegabytesPerSecond: 10,
                OneMinuteAverageMegabytesPerSecond: 8,
                CautiousEtaSeconds: null,
                LastSampleAt: now,
                TotalVerifyBytes: 100 * 1024 * 1024,
                VerifiedBytes: 0,
                RemainingVerifyBytes: 100 * 1024 * 1024,
                CurrentVerifyMegabytesPerSecond: null,
                OneMinuteVerifyMegabytesPerSecond: null));
        var vm = new NewJobWizardViewModel(client);

        await vm.LoadReviewedRunAsync("run-1");

        Assert.True(vm.PlanReviewStep.HasRunExecutionProgress);
        Assert.Contains("Copy", vm.PlanReviewStep.RunExecutionCopyProgressText);
        Assert.Contains("MB/s now", vm.PlanReviewStep.RunExecutionCopyProgressText);
        Assert.Contains("ETA about", vm.PlanReviewStep.RunExecutionCopyProgressText);
        Assert.Contains("Verify", vm.PlanReviewStep.RunExecutionVerifyProgressText);
        Assert.Contains("Awaiting copy...", vm.PlanReviewStep.RunExecutionVerifyProgressText);
        Assert.DoesNotContain("ETA", vm.PlanReviewStep.RunExecutionVerifyProgressText);
    }

    [Fact]
    public async Task LoadReviewedRun_WhenVerifyIsFasterThanRemainingCopy_DoesNotShowVerifyEtaBeforeCopyEta()
    {
        var now = DateTimeOffset.UtcNow;
        var client = new FakeOrchestratorControlClient();
        SeedReviewPlan(client, "run-1");
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1",
            JobStatus.Running,
            now,
            now,
            TotalActions: 2,
            Approved: 0,
            CopyingToStaging: 1,
            DestinationVerifying: 1,
            Finalized: 0,
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false,
            ExecutionProgress: new JobExecutionProgressDto(
                TotalCopyBytes: 100 * 1024 * 1024,
                CopiedBytes: 50 * 1024 * 1024,
                RemainingCopyBytes: 50 * 1024 * 1024,
                CurrentMegabytesPerSecond: 10,
                OneMinuteAverageMegabytesPerSecond: 8,
                CautiousEtaSeconds: null,
                LastSampleAt: now,
                TotalVerifyBytes: 100 * 1024 * 1024,
                VerifiedBytes: 25 * 1024 * 1024,
                RemainingVerifyBytes: 75 * 1024 * 1024,
                CurrentVerifyMegabytesPerSecond: 100,
                OneMinuteVerifyMegabytesPerSecond: 80,
                CautiousCopyEtaSeconds: 120,
                CautiousVerifyEtaSeconds: 23));
        var vm = new NewJobWizardViewModel(client);

        await vm.LoadReviewedRunAsync("run-1");

        Assert.Contains("ETA about 2 min", vm.PlanReviewStep.RunExecutionCopyProgressText);
        Assert.Contains("Verify 25 MB of 100 MB", vm.PlanReviewStep.RunExecutionVerifyProgressText);
        Assert.Contains("ETA about 2 min", vm.PlanReviewStep.RunExecutionVerifyProgressText);
        Assert.DoesNotContain("ETA about 23 sec", vm.PlanReviewStep.RunExecutionVerifyProgressText);
    }

    [Fact]
    public async Task LoadReviewedRun_ForRunningSingleRunWithHistoricalEta_LabelsHistorySeed()
    {
        var now = DateTimeOffset.UtcNow;
        var client = new FakeOrchestratorControlClient();
        SeedReviewPlan(client, "run-1");
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1",
            JobStatus.Running,
            now,
            now,
            TotalActions: 1,
            Approved: 0,
            CopyingToStaging: 1,
            DestinationVerifying: 0,
            Finalized: 0,
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false,
            ExecutionProgress: new JobExecutionProgressDto(
                TotalCopyBytes: 100 * 1024 * 1024,
                CopiedBytes: 0,
                RemainingCopyBytes: 100 * 1024 * 1024,
                CurrentMegabytesPerSecond: null,
                OneMinuteAverageMegabytesPerSecond: null,
                CautiousEtaSeconds: 12 * 60,
                LastSampleAt: null,
                TotalVerifyBytes: 100 * 1024 * 1024,
                VerifiedBytes: 0,
                RemainingVerifyBytes: 100 * 1024 * 1024,
                EtaConfidence: EstimateConfidence.Medium,
                EtaEstimateSource: ProgressEstimateSource.Historical,
                HistoricalSampleCount: 3));
        var vm = new NewJobWizardViewModel(client);

        await vm.LoadReviewedRunAsync("run-1");

        Assert.True(vm.PlanReviewStep.HasRunExecutionProgress);
        Assert.Contains("ETA about 6 min", vm.PlanReviewStep.RunExecutionCopyProgressText);
        Assert.DoesNotContain("previous runs", vm.PlanReviewStep.RunExecutionCopyProgressText);
        Assert.Contains("Awaiting copy...", vm.PlanReviewStep.RunExecutionVerifyProgressText);
        Assert.DoesNotContain("ETA", vm.PlanReviewStep.RunExecutionVerifyProgressText);
        Assert.DoesNotContain("previous runs", vm.PlanReviewStep.RunExecutionVerifyProgressText);
    }

    [Fact]
    public async Task LoadReviewedRun_ForRunningSingleRunWithoutMeaningfulProgress_HidesOverallExecutionProgress()
    {
        var now = DateTimeOffset.UtcNow;
        var client = new FakeOrchestratorControlClient();
        SeedReviewPlan(client, "run-1");
        client.JobStatuses["run-1"] = new JobStatusDto(
            "run-1",
            JobStatus.Running,
            now,
            now,
            TotalActions: 1,
            Approved: 1,
            CopyingToStaging: 0,
            DestinationVerifying: 0,
            Finalized: 0,
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false,
            ExecutionProgress: new JobExecutionProgressDto(
                TotalCopyBytes: 0,
                CopiedBytes: 0,
                RemainingCopyBytes: 0,
                CurrentMegabytesPerSecond: null,
                OneMinuteAverageMegabytesPerSecond: null,
                CautiousEtaSeconds: null,
                LastSampleAt: null));
        var vm = new NewJobWizardViewModel(client);

        await vm.LoadReviewedRunAsync("run-1");

        Assert.False(vm.PlanReviewStep.HasRunExecutionProgress);
        Assert.Equal(0, vm.PlanReviewStep.RunExecutionProgressPercent);
        Assert.Equal("", vm.PlanReviewStep.RunExecutionProgressText);
        Assert.Equal("", vm.PlanReviewStep.RunExecutionCopyProgressText);
        Assert.Equal("", vm.PlanReviewStep.RunExecutionVerifyProgressText);
    }

    [Fact]
    public async Task CloseFocusedSurface_FromReviewedPlan_ReturnsToJobs()
    {
        var client = new FakeOrchestratorControlClient();
        SeedReviewPlan(client, "group-1");
        var vm = new NewJobWizardViewModel(client);
        var returned = false;
        vm.ReturnToJobsRequested += (_, _) => returned = true;

        await vm.LoadReviewedRunAsync("group-1");
        await vm.CloseFocusedSurfaceAsync();

        Assert.True(returned);
        Assert.Equal(WizardStep.Pairs, vm.CurrentStep);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshReviewedRunExecution_KeepsGroupProgressVisibleDuringProgressGaps(bool returnsEmptyProgress)
    {
        const long mebibyte = 1024L * 1024;
        var client = new FakeOrchestratorControlClient();
        client.ReviewPlans["group-1"] = new JobReviewPlansDto(
            "group-1",
            "Backup",
            "backup",
            [
                new JobReviewPlanDto(
                    0,
                    "photos",
                    "Photos",
                    new PlanResultDto(
                        PlanPath: @"C:\Jobs\child-1\plan.json",
                        LeftRoot: @"D:\Photos",
                        RightRoot: @"H:\Photos",
                        SyncMode: "OneWayLeftToRight",
                        CompareMode: "Checksum",
                        TotalActions: 1,
                        CopyNew: 1,
                        CopyOverwrite: 0,
                        Skipped: 0,
                        TotalCopyBytes: 100 * mebibyte,
                        Actions:
                        [
                            new PlanActionDto("act-0001", "photo.jpg", "CopyNew", "MissingRight", 100 * mebibyte)
                        ])),
                new JobReviewPlanDto(
                    1,
                    "docs",
                    "Docs",
                    new PlanResultDto(
                        PlanPath: @"C:\Jobs\child-2\plan.json",
                        LeftRoot: @"D:\Docs",
                        RightRoot: @"H:\Docs",
                        SyncMode: "OneWayLeftToRight",
                        CompareMode: "Checksum",
                        TotalActions: 1,
                        CopyNew: 1,
                        CopyOverwrite: 0,
                        Skipped: 0,
                        TotalCopyBytes: 100 * mebibyte,
                        Actions:
                        [
                            new PlanActionDto("act-0001", "doc.txt", "CopyNew", "MissingRight", 100 * mebibyte)
                        ]))
            ]);
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            JobStatus.Running,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto("child-1", @"C:\Jobs\child-1\plan.json", "photos", "Photos", JobStatus.Running, @"C:\Jobs\child-1", DateTimeOffset.UtcNow),
                new JobGroupChildDto("child-2", @"C:\Jobs\child-2\plan.json", "docs", "Docs", JobStatus.Running, @"C:\Jobs\child-2", DateTimeOffset.UtcNow)
            ],
            DisplayName: "Backup",
            JobDefinitionName: "backup",
            ExecutionProgress: new JobExecutionProgressDto(
                TotalCopyBytes: 200 * mebibyte,
                CopiedBytes: 100 * mebibyte,
                RemainingCopyBytes: 100 * mebibyte,
                CurrentMegabytesPerSecond: 12,
                OneMinuteAverageMegabytesPerSecond: 10,
                CautiousEtaSeconds: 15,
                LastSampleAt: DateTimeOffset.UtcNow,
                AverageWindowSeconds: 30,
                TotalVerifyBytes: 200 * mebibyte,
                VerifiedBytes: 0,
                RemainingVerifyBytes: 200 * mebibyte,
                CurrentVerifyMegabytesPerSecond: null,
                OneMinuteVerifyMegabytesPerSecond: null,
                EtaConfidence: EstimateConfidence.Low,
                CautiousEtaLowerBoundSeconds: 8,
                CautiousEtaUpperBoundSeconds: 30)));
        client.EventsByRun["child-1"] =
        [
            new ActionEventDto(0, "act-0001", DateTimeOffset.UtcNow, ActionState.Approved, ActionState.CopyingToStaging, "copying", "photo.jpg")
        ];
        client.EventsByRun["child-2"] =
        [
            new ActionEventDto(0, "act-0001", DateTimeOffset.UtcNow, ActionState.DestinationVerifying, ActionState.Finalized, "done", "doc.txt")
        ];

        var vm = new NewJobWizardViewModel(client);

        await vm.LoadReviewedRunAsync("group-1");

        var photoAction = vm.PlanReviewStep.Actions.Single(a => a.PlanIndex == 0);
        var docsAction = vm.PlanReviewStep.Actions.Single(a => a.PlanIndex == 1);
        Assert.Equal(ActionState.CopyingToStaging, photoAction.ExecutionState);
        Assert.Equal("Copying", photoAction.ExecutionStateText);
        Assert.Equal(ActionState.Finalized, docsAction.ExecutionState);
        Assert.Equal("Done", docsAction.ExecutionStateText);
        Assert.Contains(client.JobGroupRequests, r => r.GroupId == "group-1" && r.IncludeExecutionProgress);
        Assert.True(vm.PlanReviewStep.HasRunExecutionProgress);
        Assert.Equal(25.0, vm.PlanReviewStep.RunExecutionProgressPercent);
        Assert.Contains(client.EventRequests, r => r.RunId == "child-1" && r.Since == 0);
        Assert.Contains(client.EventRequests, r => r.RunId == "child-2" && r.Since == 0);

        var runningGroup = Assert.Single(client.JobGroups);
        var missingProgress = returnsEmptyProgress ? new JobExecutionProgressDto(0, 0, 0, null, null, null, null) : null;
        client.JobGroups[0] = runningGroup with { ExecutionProgress = missingProgress };
        client.EventsByRun["child-1"].Add(
            new ActionEventDto(1, "act-0001", DateTimeOffset.UtcNow, ActionState.CopyingToStaging, ActionState.Finalized, "done", "photo.jpg"));

        await vm.RefreshReviewedRunExecutionAsync();

        Assert.Equal(ActionState.Finalized, photoAction.ExecutionState);
        Assert.Equal("Done", photoAction.ExecutionStateText);
        var firstPage = FakeOrchestratorControlClient.NextPosition(client.EventsByRun["child-1"][0]);
        Assert.True(firstPage > 1);
        Assert.Contains(client.EventRequests, r => r.RunId == "child-1" && r.Since == firstPage);
        Assert.NotEqual("Run succeeded.", vm.SubmitMessage);
        Assert.True(vm.PlanReviewStep.HasRunExecutionProgress);
        Assert.Equal(25.0, vm.PlanReviewStep.RunExecutionProgressPercent);
        Assert.Equal("Overall 25% · Last reported", vm.PlanReviewStep.RunExecutionProgressText);
        Assert.Equal("Copy 100 MB of 200 MB", vm.PlanReviewStep.RunExecutionCopyProgressText);
        Assert.Equal("Verify 0 bytes of 200 MB", vm.PlanReviewStep.RunExecutionVerifyProgressText);

        client.JobGroups[0] = runningGroup;
        await vm.RefreshReviewedRunExecutionAsync();

        Assert.Equal("Overall 25%", vm.PlanReviewStep.RunExecutionProgressText);
        Assert.Contains("MB/s", vm.PlanReviewStep.RunExecutionCopyProgressText);

        client.JobGroups[0] = runningGroup with
        {
            Status = JobStatus.Completed,
            Children = runningGroup.Children.Select(child => child with { Status = JobStatus.Completed }).ToArray(),
            ExecutionProgress = missingProgress
        };

        await vm.RefreshReviewedRunExecutionAsync();

        Assert.Equal("Run succeeded.", vm.SubmitMessage);
        Assert.Equal("Overall 25% · Last reported", vm.PlanReviewStep.RunExecutionProgressText);

        SeedReviewPlan(client, "another-run");
        await vm.LoadReviewedRunAsync("another-run");

        Assert.False(vm.PlanReviewStep.HasRunExecutionProgress);
        Assert.Empty(vm.PlanReviewStep.RunExecutionProgressText);
    }

    [Fact]
    public async Task LoadReviewedRun_ForCompletedGroup_ReconcilesActiveRowsToDone()
    {
        var client = new FakeOrchestratorControlClient();
        client.ReviewPlans["group-1"] = new JobReviewPlansDto(
            "group-1",
            "Backup",
            "backup",
            [
                new JobReviewPlanDto(
                    0,
                    "photos",
                    "Photos",
                    new PlanResultDto(
                        PlanPath: @"C:\Jobs\child-1\plan.json",
                        LeftRoot: @"D:\Photos",
                        RightRoot: @"H:\Photos",
                        SyncMode: "OneWayLeftToRight",
                        CompareMode: "Checksum",
                        TotalActions: 1,
                        CopyNew: 1,
                        CopyOverwrite: 0,
                        Skipped: 0,
                        TotalCopyBytes: 10,
                        Actions:
                        [
                            new PlanActionDto("act-0001", "photo.jpg", "CopyNew", "MissingRight", 10)
                        ]))
            ]);
        client.JobGroups.Add(new JobGroupSummaryDto(
            "group-1",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            JobStatus.Completed,
            @"C:\Jobs\_groups\group-1",
            [
                new JobGroupChildDto("child-1", @"C:\Jobs\child-1\plan.json", "photos", "Photos", JobStatus.Completed, @"C:\Jobs\child-1", DateTimeOffset.UtcNow)
            ],
            DisplayName: "Backup",
            JobDefinitionName: "backup"));
        client.EventsByRun["child-1"] =
        [
            new ActionEventDto(0, "act-0001", DateTimeOffset.UtcNow, ActionState.CopiedToStaging, ActionState.DestinationVerifying, "verifying", "photo.jpg")
        ];
        var vm = new NewJobWizardViewModel(client);

        await vm.LoadReviewedRunAsync("group-1");

        var action = Assert.Single(vm.PlanReviewStep.Actions);
        Assert.Equal(ActionState.Finalized, action.ExecutionState);
        Assert.Equal("Done", action.ExecutionStateText);
        Assert.Equal("Run succeeded.", vm.SubmitMessage);
    }

    [Fact]
    public async Task LoadDeepVerificationDetails_LoadsFocusedDeepVerificationSurface()
    {
        var now = DateTimeOffset.UtcNow;
        var client = new FakeOrchestratorControlClient();
        client.WizardTasks.Add(new WizardTaskDto(
            TaskId: "verify-1",
            Kind: "DeepVerification",
            Status: "Running",
            CreatedAt: now,
            StartedAt: now,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(
                "Deep verifying firebird endpoint left side...",
                FilesProcessed: 1,
                ErrorCount: 0,
                BytesProcessed: 1024,
                CurrentPath: @"Brugge\photo.jpg",
                TotalBytesExpected: 4096),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            DeepVerificationResult: null,
            JobDefinitionName: "photos",
            Activity:
            [
                new WizardTaskActivityDto(
                    Index: 0,
                    Timestamp: now,
                    RelativePath: @"Brugge\photo.jpg",
                    State: "Hashing",
                    Message: "[firebird left] Endpoint-local deep verification hashing.")
            ]));
        var vm = new NewJobWizardViewModel(client);

        await vm.LoadDeepVerificationDetailsAsync("verify-1", "Photos backup");

        Assert.Equal(WizardStep.Submit, vm.CurrentStep);
        Assert.Equal("Photos backup", vm.JobName);
        Assert.Equal("Step 3 - Deep verify: Photos backup", vm.RunProgressTitle);
        Assert.True(vm.RunDetails.IsDeepVerification);
        Assert.Equal("verify-1", vm.RunDetails.RunId);
        Assert.Equal(25.0, vm.RunDetails.ProgressPercent);
        Assert.Single(vm.RunDetails.LiveFileEvents);
    }

    private static void SeedReviewPlan(FakeOrchestratorControlClient client, string runId)
    {
        client.ReviewPlans[runId] = new JobReviewPlansDto(
            runId,
            "Backup",
            "backup",
            [
                new JobReviewPlanDto(
                    0,
                    "photos",
                    "Photos",
                    new PlanResultDto(
                        PlanPath: @"C:\Jobs\child-1\plan.json",
                        LeftRoot: @"D:\Photos",
                        RightRoot: @"H:\Photos",
                        SyncMode: "OneWayLeftToRight",
                        CompareMode: "Checksum",
                        TotalActions: 1,
                        CopyNew: 1,
                        CopyOverwrite: 0,
                        Skipped: 0,
                        TotalCopyBytes: 10,
                        Actions:
                        [
                            new PlanActionDto("act-0001", "photo.jpg", "CopyNew", "MissingRight", 10)
                        ]))
            ]);
    }

    private static FolderPairDto Pair(string id, string display, string left, string right) =>
        new(
            id, display, true,
            left, right,
            null, null,
            "OneWayLeftToRight", "Checksum", "ModifiedAndNewFilesOnly",
            "Ignore", "LeaveUnresolved");

    private static RunPreparationResultDto PreparationResult(
        RunPreparationRequestDto request,
        IReadOnlyList<PlanResultDto>? plans = null,
        IReadOnlyList<PreflightIssueDto>? issues = null,
        IReadOnlyList<RunPreparationPairResultDto>? pairResults = null)
    {
        var enabledPairCount = request.FolderPairs.Count(pair => pair.IsEnabled);
        return new RunPreparationResultDto(
            plans ?? [],
            new PreflightResultDto(issues ?? []),
            new RunPreparationSnapshotDto(
                $"prep-{Guid.NewGuid():N}",
                issues?.Any(issue => string.Equals(issue.Severity, "Error", StringComparison.OrdinalIgnoreCase)) == true
                    ? "PreflightBlocked"
                    : "Succeeded",
                enabledPairCount,
                plans?.Count ?? 0,
                FilesHashed: 0,
                BytesHashed: plans?.Sum(plan => plan.TotalCopyBytes) ?? 0,
                Endpoints: []),
            pairResults ?? []);
    }

    private static FolderPairDto FastPair(string id, string display, string left, string right) =>
        new(
            id, display, true,
            left, right,
            null, null,
            "OneWayLeftToRight", "Fast", "ModifiedAndNewFilesOnly",
            "Ignore", "LeaveUnresolved");

}
