namespace AegisSync.Presentation;

// Coordinates runtime settings and revision-bound setup cleanup through the control client.
public partial class SettingsViewModel : ObservableObject
{
    private readonly IOrchestratorControlClient _client;
    private readonly UiRuntimeDetails _uiRuntimeDetails;
    private IReadOnlyList<string> _clearPreviewTargetKinds = [];

    public ObservableCollection<ClearDataPreviewTargetRowViewModel> ClearAllPreviewTargets { get; } = [];
    public ObservableCollection<ClearDataPreviewEntryRowViewModel> ClearAllPreviewEntries { get; } = [];

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isLoadingClearAllPreview;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isLoadingRuntimeDetails;

    [ObservableProperty]
    private string _runtimeStatus = "Not loaded.";

    [ObservableProperty]
    private string _runtimeExecutionMode = "Unknown";

    [ObservableProperty]
    private string _runtimeOrchestratorServer = "Unknown";

    [ObservableProperty]
    private string _runtimeEndpointServer = "Unknown";

    [ObservableProperty]
    private string _runtimePairingKey = "Unknown";

    [ObservableProperty]
    private string _runtimeEndpointJobRoots = "Unknown";

    [ObservableProperty]
    private string _runtimeUiOrchestratorUrl = "Unknown";

    [ObservableProperty]
    private string _runtimeUiLayoutPath = "Unknown";

    [ObservableProperty]
    private string _runtimeUiCrashLogPath = "Unknown";

    [ObservableProperty]
    private string _runtimeUiRuntimeLogPath = "Unknown";

    [ObservableProperty]
    private string _runtimeUiCommandLine = "Unknown";

    [ObservableProperty]
    private string _runtimeOrchestratorHttpUrl = "Unknown";

    [ObservableProperty]
    private string _runtimeOrchestratorConfigPath = "Unknown";

    [ObservableProperty]
    private string _runtimeOrchestratorCommandLine = "Unknown";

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
    private string _runtimeEndpointEquivalentCommandLine = "Unknown";

    [ObservableProperty]
    private string _runtimeDestinationStagingRoot = @"<destination volume>\.AegisSyncStaging";

    [ObservableProperty]
    private string? _runtimeDetailsErrorMessage;

    [ObservableProperty]
    private bool _isLoadingConfiguration;

    [ObservableProperty]
    private bool _isSavingConfiguration;

    [ObservableProperty]
    private string _configurationStatusMessage = "";

    [ObservableProperty]
    private string? _configurationErrorMessage;

    [ObservableProperty]
    private int _minimumActionCountForOverwriteWave = 20;

    [ObservableProperty]
    private double _maximumOverwriteRatioPercent = 80;

    [ObservableProperty]
    private double _maximumOverwriteBytesGiB = 1024;

    [ObservableProperty]
    private int _minimumActionCountForNewExtensionWave = 50;

    [ObservableProperty]
    private double _maximumSingleExtensionNewFileRatioPercent = 80;

    [ObservableProperty]
    private int _minimumActionCountForSameSizeOverwriteWave = 50;

    [ObservableProperty]
    private double _maximumSameSizeOverwriteRatioPercent = 80;

    [ObservableProperty]
    private double _destinationMinimumFreeMiB = 1;

    [ObservableProperty]
    private string _recoveryHours = AutomaticRecovery.DefaultHours.ToString(System.Globalization.CultureInfo.InvariantCulture);

    [ObservableProperty]
    private string _fileLockMinutes = MinutesText(WaitLimits.Defaults.FileLockMinutes);

    [ObservableProperty]
    private string _transferRecordMinutes = MinutesText(WaitLimits.Defaults.TransferRecordMinutes);

    [ObservableProperty]
    private string _jobRecordMinutes = MinutesText(WaitLimits.Defaults.JobRecordMinutes);

    [ObservableProperty]
    private string _preparationPickupMinutes = MinutesText(WaitLimits.Defaults.PreparationPickupMinutes);

    [ObservableProperty]
    private string _stalledEndpointMinutes = MinutesText(WaitLimits.Defaults.StalledEndpointMinutes);

    [ObservableProperty]
    private bool _playCompletionSounds = true;

    public SettingsViewModel(IOrchestratorControlClient client, UiRuntimeDetails? uiRuntimeDetails = null)
    {
        _client = client;
        _uiRuntimeDetails = uiRuntimeDetails ?? UiRuntimeDetails.Unknown;
        RuntimeUiOrchestratorUrl = ValueOrUnknown(_uiRuntimeDetails.OrchestratorUrl);
        RuntimeOrchestratorHttpUrl = ValueOrUnknown(_uiRuntimeDetails.OrchestratorUrl);
        RuntimeUiLayoutPath = ValueOrUnknown(_uiRuntimeDetails.LayoutFilePath);
        RuntimeUiCrashLogPath = ValueOrUnknown(_uiRuntimeDetails.CrashLogFilePath);
        RuntimeUiRuntimeLogPath = ValueOrUnknown(_uiRuntimeDetails.RuntimeLogFilePath);
        RuntimeUiCommandLine = ValueOrUnknown(_uiRuntimeDetails.CommandLine);
    }

    public event EventHandler? DataCleared;
    private string? _configurationRevision;

    public event EventHandler<RuntimeConfigurationDto>? ConfigurationChanged;

    public bool CanClearAll => !IsBusy && !IsLoadingClearAllPreview;
    public bool CanRefreshClearAllPreview => !IsBusy && !IsLoadingClearAllPreview;
    public bool HasClearAllPreviewEntries => ClearAllPreviewEntries.Count > 0;
    public string? ClearPreviewRevision { get; private set; }
    public int ClearAllPreviewEntryCount => ClearAllPreviewEntries.Count;
    public IReadOnlyList<string> SelectedClearAllPreviewTargetKinds =>
        ClearAllPreviewTargets
            .Where(t => t.IsSelected)
            .Select(t => t.Kind)
            .ToArray();

    public string ClearAllPreviewSummary
    {
        get
        {
            if (IsLoadingClearAllPreview)
                return "Loading setup data preview...";

            if (ClearAllPreviewTargets.Count == 0)
                return "Preview has not been loaded.";

            if (ClearAllPreviewEntries.Count == 0)
                return "No files or folders currently match the reset rules.";

            return $"{FormatCount(ClearAllPreviewEntries.Count, "file/folder", "files/folders")} will be removed.";
        }
    }

    public bool CanRefreshRuntimeDetails => !IsLoadingRuntimeDetails;
    public bool CanLoadConfiguration => !IsLoadingConfiguration && !IsSavingConfiguration;
    public bool CanSaveConfiguration => !IsLoadingConfiguration && !IsSavingConfiguration;
    public bool HasConfigurationStatusMessage => !string.IsNullOrWhiteSpace(ConfigurationStatusMessage);
    public bool HasConfigurationErrorMessage => !string.IsNullOrWhiteSpace(ConfigurationErrorMessage);

    [RelayCommand(CanExecute = nameof(CanRefreshClearAllPreview))]
    public async Task RefreshClearAllPreviewAsync(CancellationToken ct = default)
    {
        await RefreshClearAllPreviewAsync(targetKinds: [], ct, updateStatusMessage: true);
    }

    public async Task RefreshSelectedClearPreviewAsync(
        IReadOnlyList<string> targetKinds,
        CancellationToken ct = default)
    {
        await RefreshClearAllPreviewAsync(targetKinds, ct, updateStatusMessage: true);
    }

    private async Task RefreshClearAllPreviewAsync(
        IReadOnlyList<string> targetKinds,
        CancellationToken ct,
        bool updateStatusMessage)
    {
        IsLoadingClearAllPreview = true;
        ErrorMessage = null;
        ClearPreviewRevision = null;
        var loaded = false;

        try
        {
            var preview = targetKinds.Count == 0
                ? await _client.PreviewClearAllDataAsync(ct)
                : await _client.PreviewClearAllDataAsync(targetKinds, ct);
            ApplyClearAllPreview(preview, targetKinds);
            ClearPreviewRevision = preview.Revision;
            _clearPreviewTargetKinds = targetKinds.ToArray();
            loaded = true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ClearAllPreviewTargets.Clear();
            ClearAllPreviewEntries.Clear();
            if (updateStatusMessage)
                StatusMessage = null;
            ErrorMessage = $"Could not load clear preview: {ex.Message}";
            NotifyClearAllPreviewChanged();
        }
        finally
        {
            IsLoadingClearAllPreview = false;
            NotifyClearAllPreviewChanged();
            if (loaded && updateStatusMessage)
                StatusMessage = ClearAllPreviewSummary;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefreshRuntimeDetails))]
    public async Task RefreshRuntimeDetailsAsync(CancellationToken ct = default)
    {
        IsLoadingRuntimeDetails = true;
        RuntimeDetailsErrorMessage = null;

        try
        {
            var health = await _client.GetHealthAsync(ct);
            RuntimeStatus = $"{ValueOrUnknown(health.Status)} ({ValueOrUnknown(health.Role)}, v{ValueOrUnknown(health.Version)})";
            RuntimeExecutionMode = FormatExecutionMode(health.ExecutionMode);
            RuntimeOrchestratorServer = ValueOrUnknown(health.OrchestratorId);
            RuntimeEndpointServer = ValueOrUnknown(health.EndpointId);
            RuntimePairingKey = ValueOrUnknown(health.KeyId);
            RuntimeEndpointJobRoots = FormatEndpointJobRoots(health.EndpointJobRoots);
            RuntimeOrchestratorConfigPath = ValueOrUnknown(health.ServiceConfigPath);
            RuntimeOrchestratorCommandLine = ValueOrUnknown(health.ServiceCommandLine);
            RuntimeSubmitFolder = ValueOrUnknown(health.SubmitFolder);
            RuntimeJobsRoot = ValueOrUnknown(health.JobsRoot);
            RuntimeProfilesFolder = ValueOrNotConfigured(health.ProfilesFolder);
            RuntimeScratchFolder = ValueOrUnknown(health.ScratchFolder);
            RuntimeDeepVerificationRoot = ValueOrUnknown(health.DeepVerificationRoot);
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
    public Task ClearAllAsync(CancellationToken ct = default) => ClearConfirmedAsync([], ClearPreviewRevision, ct);

    [RelayCommand(CanExecute = nameof(CanLoadConfiguration))]
    public async Task LoadConfigurationAsync(CancellationToken ct = default)
    {
        IsLoadingConfiguration = true;
        ConfigurationErrorMessage = null;

        try
        {
            ApplyConfiguration(await _client.GetConfigurationAsync(ct), statusMessage: "");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ConfigurationErrorMessage = $"Could not load configuration: {ex.Message}";
        }
        finally
        {
            IsLoadingConfiguration = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanSaveConfiguration))]
    public async Task SaveConfigurationAsync(CancellationToken ct = default)
    {
        IsSavingConfiguration = true;
        ConfigurationErrorMessage = null;

        try
        {
            var request = BuildConfigurationFromFields();
            var saved = await _client.UpdateConfigurationAsync(request, ct);
            ApplyConfiguration(saved, "Configuration saved. New safety settings are active for new plan reviews and submissions.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ConfigurationErrorMessage = $"Could not save configuration: {ex.Message}";
        }
        finally
        {
            IsSavingConfiguration = false;
        }
    }

    [RelayCommand]
    public void ResetConfigurationDefaults()
    {
        ApplyConfiguration(
            new RuntimeConfigurationDto { Revision = _configurationRevision },
            "Default values selected. Press Save to apply them.",
            notifyChanged: false);
    }

    public async Task ClearConfirmedAsync(
        IReadOnlyList<string> targetKinds, string? confirmedRevision, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(confirmedRevision) || confirmedRevision != ClearPreviewRevision ||
            !_clearPreviewTargetKinds.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(targetKinds))
        {
            StatusMessage = null;
            ErrorMessage = "Refresh the preview for this selection before clearing setup data.";
            return;
        }

        ClearPreviewRevision = null;
        IsBusy = true;
        StatusMessage = "Clearing setup data...";
        ErrorMessage = null;

        try
        {
            var serviceResult = targetKinds.Count == 0
                ? await _client.ClearAllDataAsync(confirmedRevision, ct)
                : await _client.ClearAllDataAsync(targetKinds, confirmedRevision, ct);
            CompleteClear(serviceResult);
            await RefreshClearAllPreviewAsync(targetKinds: [], ct, updateStatusMessage: false);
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
        RefreshClearAllPreviewCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanClearAll));
        OnPropertyChanged(nameof(CanRefreshClearAllPreview));
    }

    partial void OnIsLoadingClearAllPreviewChanged(bool value)
    {
        ClearAllCommand.NotifyCanExecuteChanged();
        RefreshClearAllPreviewCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanClearAll));
        OnPropertyChanged(nameof(CanRefreshClearAllPreview));
        OnPropertyChanged(nameof(ClearAllPreviewSummary));
    }

    partial void OnIsLoadingRuntimeDetailsChanged(bool value)
    {
        RefreshRuntimeDetailsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanRefreshRuntimeDetails));
    }

    partial void OnIsLoadingConfigurationChanged(bool value) => NotifyConfigurationCommandStateChanged();
    partial void OnIsSavingConfigurationChanged(bool value) => NotifyConfigurationCommandStateChanged();
    partial void OnConfigurationStatusMessageChanged(string value) =>
        OnPropertyChanged(nameof(HasConfigurationStatusMessage));
    partial void OnConfigurationErrorMessageChanged(string? value) =>
        OnPropertyChanged(nameof(HasConfigurationErrorMessage));

    private void NotifyConfigurationCommandStateChanged()
    {
        LoadConfigurationCommand.NotifyCanExecuteChanged();
        SaveConfigurationCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanLoadConfiguration));
        OnPropertyChanged(nameof(CanSaveConfiguration));
    }

    private static string ValueOrUnknown(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "Unknown" : value;

    private void ApplyConfiguration(
        RuntimeConfigurationDto configuration,
        string statusMessage,
        bool notifyChanged = true)
    {
        var normalized = configuration.Validate();
        _configurationRevision = normalized.Revision;
        MinimumActionCountForOverwriteWave = normalized.PlanSafety.MinimumActionCountForOverwriteWave;
        MaximumOverwriteRatioPercent = RatioToPercent(normalized.PlanSafety.MaximumOverwriteRatio);
        MaximumOverwriteBytesGiB = normalized.PlanSafety.MaximumOverwriteBytes is > 0 and var bytes
            ? BytesToGiB(bytes)
            : 0;
        MinimumActionCountForNewExtensionWave = normalized.PlanSafety.MinimumActionCountForNewExtensionWave;
        MaximumSingleExtensionNewFileRatioPercent =
            RatioToPercent(normalized.PlanSafety.MaximumSingleExtensionNewFileRatio);
        MinimumActionCountForSameSizeOverwriteWave = normalized.PlanSafety.MinimumActionCountForSameSizeOverwriteWave;
        MaximumSameSizeOverwriteRatioPercent = RatioToPercent(normalized.PlanSafety.MaximumSameSizeOverwriteRatio);
        DestinationMinimumFreeMiB = BytesToMiB(normalized.DestinationSpace.MinimumFreeBytes);
        PlayCompletionSounds = normalized.UserInterface.PlayCompletionSounds;
        RecoveryHours = normalized.RecoveryHours.ToString(System.Globalization.CultureInfo.InvariantCulture);
        FileLockMinutes = MinutesText(normalized.Waits.FileLockMinutes);
        TransferRecordMinutes = MinutesText(normalized.Waits.TransferRecordMinutes);
        JobRecordMinutes = MinutesText(normalized.Waits.JobRecordMinutes);
        PreparationPickupMinutes = MinutesText(normalized.Waits.PreparationPickupMinutes);
        StalledEndpointMinutes = MinutesText(normalized.Waits.StalledEndpointMinutes);
        ConfigurationStatusMessage = statusMessage;
        if (notifyChanged)
            ConfigurationChanged?.Invoke(this, normalized);
    }

    private static string MinutesText(int minutes) => minutes.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static int Minutes(string text, string field) =>
        int.TryParse(text.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
            out var value) ? value : throw new ArgumentException($"{field} requires whole minutes of zero or more.");

    private RuntimeConfigurationDto BuildConfigurationFromFields() =>
        new RuntimeConfigurationDto
        {
            Revision = _configurationRevision,
            Waits = new WaitLimits(
                Minutes(FileLockMinutes, "Locked file"),
                Minutes(TransferRecordMinutes, "Transfer proof or rename record"),
                Minutes(JobRecordMinutes, "Job record"),
                Minutes(PreparationPickupMinutes, "Preparation pickup"),
                Minutes(StalledEndpointMinutes, "Show stalled endpoint after")),
            RecoveryHours = int.TryParse(RecoveryHours.Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var hours)
                ? hours : throw new ArgumentException("Enter a whole number of recovery hours, or 0 to disable automatic recovery."),
            PlanSafety = new PlanSafetyGuardOptions
            {
                MinimumActionCountForOverwriteWave = RequireNonNegativeCount(
                    MinimumActionCountForOverwriteWave,
                    "Minimum overwrite-wave action count"),
                MaximumOverwriteRatio = PercentToRatio(
                    MaximumOverwriteRatioPercent,
                    "Overwrite-wave ratio"),
                MaximumOverwriteBytes = ToBytes(MaximumOverwriteBytesGiB, GiB, "Maximum overwrite data"),
                MinimumActionCountForNewExtensionWave = RequireNonNegativeCount(
                    MinimumActionCountForNewExtensionWave,
                    "Minimum new-extension action count"),
                MaximumSingleExtensionNewFileRatio = PercentToRatio(
                    MaximumSingleExtensionNewFileRatioPercent,
                    "New-extension ratio"),
                MinimumActionCountForSameSizeOverwriteWave = RequireNonNegativeCount(
                    MinimumActionCountForSameSizeOverwriteWave,
                    "Minimum same-size overwrite action count"),
                MaximumSameSizeOverwriteRatio = PercentToRatio(
                    MaximumSameSizeOverwriteRatioPercent,
                    "Same-size overwrite ratio")
            },
            DestinationSpace = new DestinationSpaceSchedulerOptions
            {
                MinimumFreeBytes = ToBytes(DestinationMinimumFreeMiB, MiB, "Destination free-space buffer")
            },
            UserInterface = new UserInterfaceOptions
            {
                PlayCompletionSounds = PlayCompletionSounds
            }
        }.Validate();

    private const long MiB = 1024L * 1024;
    private const long GiB = 1024L * MiB;

    private static int RequireNonNegativeCount(int value, string label)
    {
        if (value < 0)
            throw new ArgumentException($"{label} must be zero or greater.");

        return value;
    }

    private static double PercentToRatio(double value, string label)
    {
        if (double.IsNaN(value) || value < 0 || value > 100)
            throw new ArgumentException($"{label} must be between 0% and 100%.");

        return value / 100.0;
    }

    private static double RatioToPercent(double value) => value * 100.0;

    private static long ToBytes(double value, long unit, string label)
    {
        if (double.IsNaN(value) || value < 0)
            throw new ArgumentException($"{label} must be zero or greater.");

        var bytes = value * unit;
        if (bytes > long.MaxValue)
            throw new ArgumentException($"{label} is too large.");

        return (long)Math.Round(bytes, MidpointRounding.AwayFromZero);
    }

    private static double BytesToMiB(long bytes) => bytes / (double)MiB;
    private static double BytesToGiB(long bytes) => bytes / (double)GiB;

    private void ApplyClearAllPreview(
        ClearAllDataPreviewDto preview,
        IReadOnlyList<string> selectedTargetKinds)
    {
        ClearAllPreviewTargets.Clear();
        ClearAllPreviewEntries.Clear();
        var selected = selectedTargetKinds.ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var path in preview.Paths)
        {
            ClearAllPreviewTargets.Add(new ClearDataPreviewTargetRowViewModel(path)
            {
                IsSelected = selected.Contains(path.Kind)
            });
            foreach (var entry in path.Entries)
                ClearAllPreviewEntries.Add(new ClearDataPreviewEntryRowViewModel(path.Name, path.Kind, entry));
        }

        NotifyClearAllPreviewChanged();
    }

    private void NotifyClearAllPreviewChanged()
    {
        OnPropertyChanged(nameof(HasClearAllPreviewEntries));
        OnPropertyChanged(nameof(ClearAllPreviewEntryCount));
        OnPropertyChanged(nameof(ClearAllPreviewSummary));
        OnPropertyChanged(nameof(SelectedClearAllPreviewTargetKinds));
    }

    private void CompleteClear(ClearAllDataResultDto serviceResult)
    {
        StatusMessage = FormatClearResultSummary(serviceResult);
        ClearAllPreviewTargets.Clear();
        ClearAllPreviewEntries.Clear();
        NotifyClearAllPreviewChanged();
    }

    private static string FormatClearResultSummary(ClearAllDataResultDto serviceResult)
    {
        var removed = serviceResult.Paths.Sum(p => p.DeletedEntries);
        var parts = new List<string>
        {
            $"Clear complete. Removed {FormatCount(removed, "setup-data item", "setup-data items")}."
        };

        var skipped = serviceResult.Paths
            .Where(p => IsStatus(p, "Skipped") || IsStatus(p, "Missing"))
            .ToArray();
        if (skipped.Length > 0)
            parts.Add($"Skipped {FormatCount(skipped.Length, "reset area", "reset areas")}: {FormatTargetNames(skipped)}.");

        var rejected = serviceResult.Paths
            .Where(p => IsStatus(p, "Rejected"))
            .ToArray();
        if (rejected.Length > 0)
            parts.Add($"Rejected {FormatCount(rejected.Length, "reset area", "reset areas")}: {FormatTargetNames(rejected)}.");

        var reasons = serviceResult.Paths
            .Where(p => !string.IsNullOrWhiteSpace(p.Reason))
            .Select(p => $"{p.Name}: {p.Reason}")
            .ToArray();
        if (reasons.Length > 0)
            parts.Add("Details: " + string.Join("; ", reasons) + ".");

        return string.Join(" ", parts);
    }

    private static bool IsStatus(ClearDataPathResultDto path, string status) =>
        string.Equals(path.Status, status, StringComparison.OrdinalIgnoreCase);

    private static string FormatTargetNames(IReadOnlyList<ClearDataPathResultDto> paths) =>
        string.Join(", ", paths.Select(p => p.Name));

    private static string ValueOrNotConfigured(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "Not configured" : value;

    private static string FormatExecutionMode(string? executionMode) =>
        executionMode switch
        {
            "EndpointWork" => "Endpoint work",
            null or "" => "Unknown",
            _ => executionMode
        };

    private static string FormatEndpointJobRoots(IReadOnlyDictionary<string, string>? roots)
    {
        if (roots is null || roots.Count == 0)
            return "Not reported by the orchestrator service.";

        return string.Join(
            Environment.NewLine,
            roots
                .OrderBy(root => root.Key, StringComparer.OrdinalIgnoreCase)
                .Select(root => $"{root.Key}: {root.Value}"));
    }

    private static string BuildEndpointEquivalentCommandLine(OrchestratorHealth health)
    {
        if (health.EndpointJobRoots is { Count: > 0 })
        {
            return string.Join(
                Environment.NewLine,
                health.EndpointJobRoots
                    .OrderBy(root => root.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(root => string.Join(" ", new[]
                    {
                        "AegisSync.Service",
                        "--role endpoint",
                        $"--jobs {FormatCommandLineArgument(root.Value)}",
                        "--pairing-key <redacted>",
                        $"--orchestrator-id {FormatCommandLineArgument(health.OrchestratorId ?? "orchestrator")}",
                        $"--endpoint-id {FormatCommandLineArgument(root.Key)}",
                        $"--key-id {FormatCommandLineArgument(health.KeyId ?? "default")}"
                    })));
        }

        return "Not reported by the orchestrator service.";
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

// Projects clear data preview target into a row for WPF binding.
public sealed partial class ClearDataPreviewTargetRowViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    public ClearDataPreviewTargetRowViewModel(ClearDataPathPreviewDto preview)
    {
        Name = preview.Name;
        Kind = preview.Kind;
        Path = preview.Path;
        CleanupMode = FormatCleanupMode(preview.CleanupMode);
        Status = FormatStatus(preview.Status);
        EntryCount = preview.Entries.Count;
        Reason = preview.Reason ?? "";
        HelpText = BuildHelpText(preview.Kind, CleanupMode);
    }

    public string Name { get; }
    public string Kind { get; }
    public string Path { get; }
    public string CleanupMode { get; }
    public string Status { get; }
    public int EntryCount { get; }
    public string Reason { get; }
    public bool CanSelect => EntryCount > 0;
    public string HelpText { get; }

    private static string FormatCleanupMode(string cleanupMode) =>
        cleanupMode switch
        {
            "OwnedRootContents" => "Clear root contents",
            "OwnedArtifactsOnly" => "AegisSync artifacts only",
            _ => cleanupMode
        };

    private static string FormatStatus(string status) =>
        status switch
        {
            "WouldDelete" => "Will remove",
            "Missing" => "Missing",
            "Empty" => "No matching items",
            "Rejected" => "Rejected",
            _ => status
        };

    private static string BuildHelpText(string kind, string cleanupMode)
    {
        var modeText = cleanupMode == "Clear root contents"
            ? "Mode: AegisSync-owned root.\nEffect: removes owned contents. If marker proof is valid and cleanup leaves the root empty, the root folder may also be removed."
            : "Mode: shared/configured container.\nEffect: removes only recognized AegisSync artifacts listed in the preview.";

        var areaText = kind switch
        {
            "SubmitQueue" =>
                "Submit queue\nIncludes: pending and claimed orchestrator-service submissions, plus failed-submission records.\nApplication effect:\n- Pending submissions disappear before the orchestrator service can turn them into jobs.\n- Claimed/processing submission records disappear, so interrupted submissions are not resumed from those files.\n- Failed-submission records disappear, so their failure details are no longer available for troubleshooting.\nDoes not remove: saved job definitions, completed run history, endpoint results, or source/destination folders.",
            "JobsRoot" =>
                "Jobs\nIncludes: orchestrator run history folders proven by job.json, job-group folders proven by group.json, and the two-way baseline store.\nApplication effect:\n- Existing run history disappears from the Runs pane and job totals/latest-run summaries are recalculated from what remains.\n- Completed/cancelled/failed run details and grouped-run artifacts are no longer available from the UI.\n- Two-way pairs start with a fresh baseline comparison on their next run.\n- Saved named jobs remain on the Jobs page because profiles are not removed by this area.\nDoes not remove: saved job definitions or source/destination folders.",
            "WizardScratch" =>
                "Scratch\nIncludes: wizard preparation artifacts, root manifest JSONL files, root plan JSON files, and wizard task folders proven by task.json.\nApplication effect:\n- Manifest JSONL files: previous scan inventories disappear; the app must rescan before reusing that preparation work.\n- Plan JSON files: prepared review plans disappear; the app must regenerate the plan before review/submission.\n- Wizard task folders: completed/failed/cancelled task history and task result artifacts disappear from the wizard task list.\nDoes not remove: unrelated scratch files. Active wizard tasks block clearing.",
            "EndpointJobsRoot" =>
                "Endpoint work roots\nIncludes: endpoint-work requests, progress files, completed results, failed results, and failed payload evidence.\nApplication effect:\n- Pending endpoint-work requests disappear from the endpoint intake area, so those operations will not be processed from those files.\n- Completed endpoint-work result folders disappear, so the orchestrator/UI can no longer inspect those endpoint result artifacts.\n- Failed endpoint-work result folders disappear, so endpoint failure artifacts are no longer available for troubleshooting.\nDoes not run endpoint commands or remove source/destination files.",
            "Profiles" =>
                "Profiles\nIncludes: saved job definition files (*.profile.json).\nApplication effect:\n- Named jobs disappear from the Jobs page and can no longer be run, edited, copied, or deep-verified from saved definitions.\n- Existing run history and reports are not deleted by this area, but they may no longer be grouped under a saved named job in the Jobs page.\nDoes not remove: source/destination folders or job execution folders.",
            "DeepVerificationReports" =>
                "Deep verification reports\nIncludes: report files or report folders proven by deep-verification JSON/Markdown artifacts.\nApplication effect:\n- Previous deep verification report files disappear and can no longer be opened from the UI.\n- Wizard task records may still exist if Scratch is not cleared, but their report links can point to removed files.\n- New deep verification runs can regenerate fresh reports.\nDoes not remove: saved job definitions, normal run history, or source/destination folders.",
            _ =>
                "AegisSync setup-data reset area."
        };

        return $"{areaText}\n\n{modeText}";
    }
}

// Projects clear data preview entry into a row for WPF binding.
public sealed class ClearDataPreviewEntryRowViewModel
{
    public ClearDataPreviewEntryRowViewModel(
        string targetName,
        string targetKind,
        ClearDataPreviewEntryDto entry)
    {
        Target = targetName;
        TargetKind = targetKind;
        Path = entry.Path;
        Kind = entry.Kind == "Directory" ? "Folder" : entry.Kind;
    }

    public string Target { get; }
    public string TargetKind { get; }
    public string Kind { get; }
    public string Path { get; }
}
