namespace AegisSync.Presentation;

public partial class DraftsViewModel : ObservableObject
{
    private readonly IJobDraftStore _draftStore;
    private readonly NewJobWizardViewModel _newJob;

    public ObservableCollection<JobDraftRowViewModel> Drafts { get; } = [];

    [ObservableProperty]
    private JobDraftRowViewModel? _selectedDraft;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _message;

    public DraftsViewModel(IJobDraftStore draftStore, NewJobWizardViewModel newJob)
    {
        _draftStore = draftStore;
        _newJob = newJob;
    }

    public event EventHandler? DraftLoaded;

    public bool CanLoadSelectedDraft => SelectedDraft is not null && !IsBusy;
    public bool CanDeleteSelectedDraft => SelectedDraft is not null && !IsBusy;

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        Message = null;
        try
        {
            var drafts = await _draftStore.ListAsync(ct);
            Drafts.Clear();
            foreach (var draft in drafts)
                Drafts.Add(new JobDraftRowViewModel(draft));
            SelectedDraft = Drafts.FirstOrDefault();
            if (Drafts.Count == 0)
                Message = "No saved drafts.";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Message = $"Could not load drafts: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            NotifyDraftCommands();
        }
    }

    [RelayCommand(CanExecute = nameof(CanLoadSelectedDraft))]
    public async Task LoadSelectedDraftAsync(CancellationToken ct = default)
    {
        if (SelectedDraft is null)
            return;

        IsBusy = true;
        Message = null;
        try
        {
            await _newJob.LoadDraftAsync(SelectedDraft.DraftId, ct);
            Message = $"Loaded draft '{SelectedDraft.DisplayName}'.";
            DraftLoaded?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Message = $"Could not load draft: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            NotifyDraftCommands();
        }
    }

    [RelayCommand(CanExecute = nameof(CanDeleteSelectedDraft))]
    public async Task DeleteSelectedDraftAsync(CancellationToken ct = default)
    {
        if (SelectedDraft is null)
            return;

        var draftId = SelectedDraft.DraftId;
        IsBusy = true;
        Message = null;
        try
        {
            await _draftStore.DeleteAsync(draftId, ct);
            Drafts.Remove(SelectedDraft);
            SelectedDraft = Drafts.FirstOrDefault();
            Message = "Draft deleted.";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Message = $"Could not delete draft: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            NotifyDraftCommands();
        }
    }

    partial void OnSelectedDraftChanged(JobDraftRowViewModel? value) => NotifyDraftCommands();
    partial void OnIsBusyChanged(bool value) => NotifyDraftCommands();

    private void NotifyDraftCommands()
    {
        LoadSelectedDraftCommand.NotifyCanExecuteChanged();
        DeleteSelectedDraftCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanLoadSelectedDraft));
        OnPropertyChanged(nameof(CanDeleteSelectedDraft));
    }
}

public sealed class JobDraftRowViewModel
{
    public JobDraftRowViewModel(JobDraftSummaryDto draft)
    {
        DraftId = draft.DraftId;
        DisplayName = draft.DisplayName;
        SavedAt = draft.SavedAt;
        PlanCount = draft.PlanCount;
        TotalActions = draft.TotalActions;
        EndpointJobsFolder = draft.EndpointJobsFolder ?? "";
    }

    public string DraftId { get; }
    public string DisplayName { get; }
    public DateTimeOffset SavedAt { get; }
    public int PlanCount { get; }
    public int TotalActions { get; }
    public string EndpointJobsFolder { get; }
}
