namespace AegisSync.Presentation;

public partial class SettingsViewModel : ObservableObject
{
    private readonly IMasterControlClient _client;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private string? _errorMessage;

    public SettingsViewModel(IMasterControlClient client)
    {
        _client = client;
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
            var serviceEntries = serviceResult.Paths.Sum(p => p.DeletedEntries);
            StatusMessage = $"Clear complete. Removed {FormatCount(serviceEntries, "service item", "service items")}.";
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

    private static string FormatCount(long count, string singular, string plural) =>
        $"{count:N0} {(count == 1 ? singular : plural)}";
}
