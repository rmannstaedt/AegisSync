namespace AegisSync.Presentation.Tests;

public sealed class SettingsViewModelTests
{
    [Fact]
    public async Task ClearAll_ClearsServiceDataAndLocalDrafts()
    {
        var client = new FakeMasterControlClient();
        client.Jobs.Add(new JobSummaryDto(
            "run-1",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            JobStatus.Completed,
            @"C:\jobs\run-1"));
        var drafts = new MemoryJobDraftStore();
        await drafts.SaveAsync(new JobDraftDto(
            "draft-1",
            "Draft",
            DateTimeOffset.UtcNow,
            @"C:\endpoint",
            CurrentPairIndex: 0,
            Pairs: [],
            Plans: []));
        var vm = new SettingsViewModel(client, drafts);
        var cleared = false;
        vm.DataCleared += (_, _) => cleared = true;

        await vm.ClearAllAsync();

        Assert.Equal(1, client.ClearAllDataCalls);
        Assert.Empty(drafts.Saved);
        Assert.True(cleared);
        Assert.Contains("Clear complete", vm.StatusMessage);
        Assert.Null(vm.ErrorMessage);
    }

    private sealed class MemoryJobDraftStore : IJobDraftStore
    {
        public Dictionary<string, JobDraftDto> Saved { get; } = new(StringComparer.Ordinal);

        public Task SaveAsync(JobDraftDto draft, CancellationToken cancellationToken = default)
        {
            Saved[draft.DraftId] = draft;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<JobDraftSummaryDto>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<JobDraftSummaryDto>>([]);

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
