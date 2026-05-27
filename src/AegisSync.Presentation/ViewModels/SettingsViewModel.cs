namespace AegisSync.Presentation;

public partial class SettingsViewModel : ObservableObject
{
    private readonly IMasterControlClient _client;
    private readonly IJobDraftStore _draftStore;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private string? _errorMessage;

    public SettingsViewModel(IMasterControlClient client, IJobDraftStore draftStore)
    {
        _client = client;
        _draftStore = draftStore;
    }

    public event EventHandler? DataCleared;

    public bool CanClearAll => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanClearAll))]
    public async Task ClearAllAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        StatusMessage = "Clearing setup data...";
        ErrorMessage = null;

        try
        {
            var serviceResult = await _client.ClearAllDataAsync(ct);
            var localDrafts = await _draftStore.ClearAllAsync(ct);
            var serviceEntries = serviceResult.Paths.Sum(p => p.DeletedEntries);
            StatusMessage = $"Clear complete. Removed {serviceEntries} service item(s) and {localDrafts} draft(s).";
            DataCleared?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            StatusMessage = null;
            ErrorMessage = $"Clear failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            ClearAllCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanClearAll));
        }
    }

    partial void OnIsBusyChanged(bool value)
    {
        ClearAllCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanClearAll));
    }
}
