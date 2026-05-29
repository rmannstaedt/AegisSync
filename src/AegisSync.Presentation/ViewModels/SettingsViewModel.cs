namespace AegisSync.Presentation;

public partial class SettingsViewModel : ObservableObject
{
    private readonly IMasterControlClient _client;
    private readonly UiRuntimeDetails _uiRuntimeDetails;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isLoadingRuntimeDetails;

    [ObservableProperty]
    private string _runtimeStatus = "Not loaded.";

    [ObservableProperty]
    private string _runtimeMasterServer = "Unknown";

    [ObservableProperty]
    private string _runtimeEndpointServer = "Unknown";

    [ObservableProperty]
    private string _runtimePairingKey = "Unknown";

    [ObservableProperty]
    private string _runtimeEndpointJobsFolder = "Unknown";

    [ObservableProperty]
    private string _runtimeUiMasterUrl = "Unknown";

    [ObservableProperty]
    private string _runtimeUiLayoutPath = "Unknown";

    [ObservableProperty]
    private string _runtimeUiCommandLine = "Unknown";

    [ObservableProperty]
    private string _runtimeMasterHttpUrl = "Unknown";

    [ObservableProperty]
    private string _runtimeMasterConfigPath = "Unknown";

    [ObservableProperty]
    private string _runtimeMasterCommandLine = "Unknown";

    [ObservableProperty]
    private string _runtimeSubmitFolder = "Unknown";

    [ObservableProperty]
    private string _runtimeJobsRoot = "Unknown";

    [ObservableProperty]
    private string _runtimeProfilesFolder = "Unknown";

    [ObservableProperty]
    private string _runtimeScratchFolder = "Unknown";

    [ObservableProperty]
    private string _runtimeDeepVerificationRoot = "Unknown";

    [ObservableProperty]
    private string _runtimeEndpointIncomingFolder = "Unknown";

    [ObservableProperty]
    private string _runtimeEndpointWorkingFolder = "Unknown";

    [ObservableProperty]
    private string _runtimeEndpointCompletedFolder = "Unknown";

    [ObservableProperty]
    private string _runtimeEndpointFailedFolder = "Unknown";

    [ObservableProperty]
    private string _runtimeEndpointAbandonedFolder = "Unknown";

    [ObservableProperty]
    private string _runtimeEndpointEquivalentCommandLine = "Unknown";

    [ObservableProperty]
    private string _runtimeDestinationStagingRoot = @"<destination volume>\.AegisSyncStaging";

    [ObservableProperty]
    private string? _runtimeDetailsErrorMessage;

    public SettingsViewModel(IMasterControlClient client, UiRuntimeDetails? uiRuntimeDetails = null)
    {
        _client = client;
        _uiRuntimeDetails = uiRuntimeDetails ?? UiRuntimeDetails.Unknown;
        RuntimeUiMasterUrl = ValueOrUnknown(_uiRuntimeDetails.MasterUrl);
        RuntimeUiLayoutPath = ValueOrUnknown(_uiRuntimeDetails.LayoutFilePath);
        RuntimeUiCommandLine = ValueOrUnknown(_uiRuntimeDetails.CommandLine);
    }

    public event EventHandler? DataCleared;

    public bool CanClearAll => !IsBusy;
    public bool CanRefreshRuntimeDetails => !IsLoadingRuntimeDetails;

    [RelayCommand(CanExecute = nameof(CanRefreshRuntimeDetails))]
    public async Task RefreshRuntimeDetailsAsync(CancellationToken ct = default)
    {
        IsLoadingRuntimeDetails = true;
        RuntimeDetailsErrorMessage = null;

        try
        {
            var health = await _client.GetHealthAsync(ct);
            RuntimeStatus = $"{ValueOrUnknown(health.Status)} ({ValueOrUnknown(health.Role)}, v{ValueOrUnknown(health.Version)})";
            RuntimeMasterServer = ValueOrUnknown(health.MasterId);
            RuntimeEndpointServer = ValueOrUnknown(health.EndpointId);
            RuntimePairingKey = ValueOrUnknown(health.KeyId);
            RuntimeEndpointJobsFolder = ValueOrUnknown(health.EndpointJobsFolder);
            RuntimeMasterHttpUrl = ValueOrUnknown(health.MasterHttpUrl);
            RuntimeMasterConfigPath = ValueOrUnknown(health.ServiceConfigPath);
            RuntimeMasterCommandLine = ValueOrUnknown(health.ServiceCommandLine);
            RuntimeSubmitFolder = ValueOrUnknown(health.SubmitFolder);
            RuntimeJobsRoot = ValueOrUnknown(health.JobsRoot);
            RuntimeProfilesFolder = ValueOrNotConfigured(health.ProfilesFolder);
            RuntimeScratchFolder = ValueOrUnknown(health.ScratchFolder);
            RuntimeDeepVerificationRoot = ValueOrUnknown(health.DeepVerificationRoot);
            RuntimeEndpointIncomingFolder = CombineEndpointFolder(health.EndpointJobsFolder, "incoming");
            RuntimeEndpointWorkingFolder = CombineEndpointFolder(health.EndpointJobsFolder, "working");
            RuntimeEndpointCompletedFolder = CombineEndpointFolder(health.EndpointJobsFolder, "completed");
            RuntimeEndpointFailedFolder = CombineEndpointFolder(health.EndpointJobsFolder, "failed");
            RuntimeEndpointAbandonedFolder = CombineEndpointFolder(health.EndpointJobsFolder, "abandoned");
            RuntimeEndpointEquivalentCommandLine = BuildEndpointEquivalentCommandLine(health);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            RuntimeDetailsErrorMessage = $"Could not load runtime details: {ex.Message}";
        }
        finally
        {
            IsLoadingRuntimeDetails = false;
        }
    }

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

    partial void OnIsLoadingRuntimeDetailsChanged(bool value)
    {
        RefreshRuntimeDetailsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanRefreshRuntimeDetails));
    }

    private static string ValueOrUnknown(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "Unknown" : value;

    private static string ValueOrNotConfigured(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "Not configured" : value;

    private static string CombineEndpointFolder(string? root, string child) =>
        string.IsNullOrWhiteSpace(root) ? "Unknown" : Path.Combine(root, child);

    private static string BuildEndpointEquivalentCommandLine(MasterHealth health)
    {
        if (string.IsNullOrWhiteSpace(health.EndpointJobsFolder))
            return "Not reported by the master service.";

        return string.Join(" ", new[]
        {
            "AegisSync.Service",
            "--role endpoint",
            $"--jobs {FormatCommandLineArgument(health.EndpointJobsFolder)}",
            "--pairing-key <redacted>",
            $"--master-id {FormatCommandLineArgument(health.MasterId ?? "master")}",
            $"--endpoint-id {FormatCommandLineArgument(health.EndpointId ?? "endpoint")}",
            $"--key-id {FormatCommandLineArgument(health.KeyId ?? "default")}"
        });
    }

    private static string FormatCommandLineArgument(string value)
    {
        if (value.Length == 0)
            return "\"\"";

        var escaped = value.Replace("\"", "\\\"", StringComparison.Ordinal);
        return escaped.Any(char.IsWhiteSpace) ? $"\"{escaped}\"" : escaped;
    }

    private static string FormatCount(long count, string singular, string plural) =>
        $"{count:N0} {(count == 1 ? singular : plural)}";
}
