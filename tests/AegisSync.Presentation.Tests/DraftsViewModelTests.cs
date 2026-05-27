namespace AegisSync.Presentation.Tests;

public sealed class DraftsViewModelTests
{
    [Fact]
    public async Task Refresh_LoadsSavedDraftsNewestFirst()
    {
        var store = new MemoryJobDraftStore();
        await store.SaveAsync(Draft("old", DateTimeOffset.UtcNow.AddHours(-1)));
        await store.SaveAsync(Draft("new", DateTimeOffset.UtcNow));
        var vm = new DraftsViewModel(store, new NewJobWizardViewModel(new FakeMasterControlClient(), draftStore: store));

        await vm.RefreshAsync();

        Assert.Equal(["new", "old"], vm.Drafts.Select(d => d.DraftId).ToArray());
        Assert.Equal("new draft", vm.SelectedDraft?.DisplayName);
    }

    [Fact]
    public async Task LoadSelectedDraft_LoadsNewJobAndRaisesEvent()
    {
        var store = new MemoryJobDraftStore();
        await store.SaveAsync(Draft("draft-1", DateTimeOffset.UtcNow));
        var newJob = new NewJobWizardViewModel(new FakeMasterControlClient(), draftStore: store);
        var vm = new DraftsViewModel(store, newJob);
        var loaded = false;
        vm.DraftLoaded += (_, _) => loaded = true;
        await vm.RefreshAsync();

        await vm.LoadSelectedDraftAsync();

        Assert.True(loaded);
        Assert.Equal(WizardStep.PlanReview, newJob.CurrentStep);
        Assert.Equal("Ignore", Assert.Single(newJob.PlanReviewStep.Actions).Approval);
    }

    [Fact]
    public async Task DeleteSelectedDraft_RemovesDraft()
    {
        var store = new MemoryJobDraftStore();
        await store.SaveAsync(Draft("draft-1", DateTimeOffset.UtcNow));
        var vm = new DraftsViewModel(store, new NewJobWizardViewModel(new FakeMasterControlClient(), draftStore: store));
        await vm.RefreshAsync();

        await vm.DeleteSelectedDraftAsync();

        Assert.Empty(vm.Drafts);
        Assert.Empty(store.Saved);
    }

    private static JobDraftDto Draft(string id, DateTimeOffset savedAt) =>
        new(
            id,
            $"{id} draft",
            savedAt,
            @"H:\AegisSyncJobs",
            CurrentPairIndex: 0,
            Pairs:
            [
                new WizardPairDraftDto(
                    "pair-1", "Pair 1",
                    @"D:\Left", @"H:\Right",
                    "OneWayLeftToRight", "Checksum", null)
            ],
            Plans:
            [
                new PlanResultDto(
                    PlanPath: @"C:\scratch\plan.json",
                    LeftRoot: "L", RightRoot: "R",
                    SyncMode: "OneWayLeftToRight", CompareMode: "Checksum",
                    TotalActions: 1, CopyNew: 1, CopyOverwrite: 0, Verify: 0, Report: 0,
                    TotalCopyBytes: 100,
                    Actions: [new PlanActionDto("act-0001", "a.bin", "CopyNew", "OnlyInLeft", 100, "Ignore")])
            ]);

    private sealed class MemoryJobDraftStore : IJobDraftStore
    {
        public Dictionary<string, JobDraftDto> Saved { get; } = new(StringComparer.Ordinal);

        public Task SaveAsync(JobDraftDto draft, CancellationToken cancellationToken = default)
        {
            Saved[draft.DraftId] = draft;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<JobDraftSummaryDto>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JobDraftSummaryDto>>(Saved.Values
                .OrderByDescending(d => d.SavedAt)
                .Select(d => new JobDraftSummaryDto(
                    d.DraftId,
                    d.DisplayName,
                    d.SavedAt,
                    d.Plans.Count,
                    d.Plans.Sum(p => p.TotalActions),
                    d.EndpointJobsFolder))
                .ToArray());

        public Task<JobDraftDto?> LoadAsync(string draftId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Saved.GetValueOrDefault(draftId));

        public Task DeleteAsync(string draftId, CancellationToken cancellationToken = default)
        {
            Saved.Remove(draftId);
            return Task.CompletedTask;
        }

        public Task<int> ClearAllAsync(CancellationToken cancellationToken = default)
        {
            var count = Saved.Count;
            Saved.Clear();
            return Task.FromResult(count);
        }
    }
}
