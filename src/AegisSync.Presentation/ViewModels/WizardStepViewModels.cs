namespace AegisSync.Presentation;

// Phase 8.1: each wizard step gets its own ViewModel. NewJobWizardViewModel coordinates step
// transitions and shares per-pair state (left/right path, sync/compare mode) across steps.

public sealed class WizardPair
{
    public string LeftPath { get; init; } = "";
    public string RightPath { get; init; } = "";
    public SyncMode SyncMode { get; init; } = SyncMode.OneWayLeftToRight;
    public CompareMode CompareMode { get; init; } = CompareMode.Checksum;
    public string? ProfilePath { get; init; }   // null = ad-hoc pair, not from a saved profile
}

public partial class FolderPairsStepViewModel : ObservableObject
{
    private readonly IFolderPicker? _folderPicker;

    [ObservableProperty]
    private string? _leftPath;

    [ObservableProperty]
    private string? _rightPath;

    [ObservableProperty]
    private SyncMode _syncMode = SyncMode.OneWayLeftToRight;

    [ObservableProperty]
    private CompareMode _compareMode = CompareMode.Checksum;

    [ObservableProperty]
    private ProfileSummaryDto? _selectedProfile;

    [ObservableProperty]
    private FolderPairDto? _selectedFolderPair;

    [ObservableProperty]
    private string? _profileErrorMessage;

    public ObservableCollection<ProfileSummaryDto> AvailableProfiles { get; } = [];

    public FolderPairsStepViewModel(IFolderPicker? folderPicker = null)
    {
        _folderPicker = folderPicker;
    }

    [RelayCommand]
    public async Task PickLeftAsync()
    {
        if (_folderPicker is null) return;
        var picked = await _folderPicker.PickFolderAsync("Pick the LEFT (source) folder", LeftPath);
        if (picked is not null) LeftPath = picked;
    }

    [RelayCommand]
    public async Task PickRightAsync()
    {
        if (_folderPicker is null) return;
        var picked = await _folderPicker.PickFolderAsync("Pick the RIGHT (destination) folder", RightPath);
        if (picked is not null) RightPath = picked;
    }

    public bool IsReady => !string.IsNullOrWhiteSpace(LeftPath) && !string.IsNullOrWhiteSpace(RightPath);

    public WizardPair? ToPair() => IsReady ? new WizardPair
    {
        LeftPath = LeftPath!,
        RightPath = RightPath!,
        SyncMode = SyncMode,
        CompareMode = CompareMode,
        ProfilePath = SelectedProfile?.Path
    } : null;

    // Apply a profile's first folder pair to populate the form (Phase 8.1 first cut handles
    // one-pair profiles; multi-pair selection is a follow-up).
    public void ApplyProfilePair(ProfileSummaryDto summary, FolderPairDto pair)
    {
        ProfileErrorMessage = null;
        SelectedProfile = summary;
        SelectedFolderPair = pair;
        LeftPath = pair.LeftPath;
        RightPath = pair.RightPath;
        if (Enum.TryParse<SyncMode>(pair.SyncMode, ignoreCase: true, out var sm)) SyncMode = sm;
        if (Enum.TryParse<CompareMode>(pair.CompareMode, ignoreCase: true, out var cm)) CompareMode = cm;
    }

    public void SetProfileError(string message) => ProfileErrorMessage = message;

    partial void OnLeftPathChanged(string? value) => OnPropertyChanged(nameof(IsReady));
    partial void OnRightPathChanged(string? value) => OnPropertyChanged(nameof(IsReady));
}

public partial class PreflightStepViewModel : ObservableObject
{
    private readonly IMasterControlClient _client;

    public ObservableCollection<PreflightIssueDto> Issues { get; } = [];

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _hasRun;

    public PreflightStepViewModel(IMasterControlClient client) => _client = client;

    public int ErrorCount => Issues.Count(i => string.Equals(i.Severity, "Error", StringComparison.OrdinalIgnoreCase));
    public int WarningCount => Issues.Count(i => string.Equals(i.Severity, "Warning", StringComparison.OrdinalIgnoreCase));
    public int InfoCount => Issues.Count(i => string.Equals(i.Severity, "Info", StringComparison.OrdinalIgnoreCase));

    /// <summary>Forward navigation is gated when preflight has produced any Error.</summary>
    public bool CanAdvance => HasRun && ErrorCount == 0;

    public async Task RunAsync(WizardPair pair, CancellationToken ct = default)
    {
        IsRunning = true;
        ErrorMessage = null;
        Issues.Clear();
        try
        {
            var result = await _client.PreflightAsync(new PreflightRequestDto(
                ProfilePath: pair.ProfilePath,
                LeftPath: pair.ProfilePath is null ? pair.LeftPath : null,
                RightPath: pair.ProfilePath is null ? pair.RightPath : null,
                PlanPath: null), ct);
            foreach (var issue in result.Issues) Issues.Add(issue);
            HasRun = true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsRunning = false;
            OnPropertyChanged(nameof(ErrorCount));
            OnPropertyChanged(nameof(WarningCount));
            OnPropertyChanged(nameof(InfoCount));
            OnPropertyChanged(nameof(CanAdvance));
        }
    }

    public void Reset()
    {
        Issues.Clear();
        HasRun = false;
        ErrorMessage = null;
        OnPropertyChanged(nameof(ErrorCount));
        OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(InfoCount));
        OnPropertyChanged(nameof(CanAdvance));
    }
}

public partial class CompareStepViewModel : ObservableObject
{
    private readonly IMasterControlClient _client;

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private ScanResultDto? _leftManifest;

    [ObservableProperty]
    private ScanResultDto? _rightManifest;

    [ObservableProperty]
    private PlanResultDto? _planResult;

    public CompareStepViewModel(IMasterControlClient client) => _client = client;

    public bool HasResult => PlanResult is not null;

    /// <summary>
    /// Runs scan-left, scan-right, plan in sequence and stores the resulting plan.
    /// </summary>
    public async Task RunAsync(WizardPair pair, CancellationToken ct = default)
    {
        IsRunning = true;
        ErrorMessage = null;
        LeftManifest = null;
        RightManifest = null;
        PlanResult = null;
        try
        {
            // Always hash for the wizard's first cut — checksum compare is the safe default.
            // Tests can drive non-hash mode by setting pair.CompareMode = Fast.
            var hash = pair.CompareMode == CompareMode.Checksum;

            StatusMessage = "Scanning left side...";
            LeftManifest = await _client.ScanAsync(new ScanRequestDto(pair.LeftPath, hash), ct);

            StatusMessage = "Scanning right side...";
            RightManifest = await _client.ScanAsync(new ScanRequestDto(pair.RightPath, hash), ct);

            StatusMessage = "Building plan...";
            PlanResult = await _client.PlanAsync(new PlanRequestDto(
                LeftManifestPath: LeftManifest.ManifestPath,
                RightManifestPath: RightManifest.ManifestPath,
                SyncMode: pair.SyncMode.ToString(),
                CompareMode: pair.CompareMode.ToString()), ct);

            StatusMessage = $"Plan ready: {PlanResult.TotalActions} action(s).";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = null;
        }
        finally
        {
            IsRunning = false;
            OnPropertyChanged(nameof(HasResult));
        }
    }

    public void Reset()
    {
        LeftManifest = null;
        RightManifest = null;
        PlanResult = null;
        StatusMessage = null;
        ErrorMessage = null;
        OnPropertyChanged(nameof(HasResult));
    }
}

public partial class PlanReviewStepViewModel : ObservableObject
{
    [ObservableProperty]
    private PlanResultDto? _plan;

    public ObservableCollection<PlanActionDto> Actions { get; } = [];

    public void Load(PlanResultDto plan)
    {
        Plan = plan;
        Actions.Clear();
        foreach (var a in plan.Actions) Actions.Add(a);
    }

    public void Reset()
    {
        Plan = null;
        Actions.Clear();
    }

    public bool HasPlan => Plan is not null;
    public string PlanPath => Plan?.PlanPath ?? "";
    public string Summary => Plan is null
        ? ""
        : $"{Plan.TotalActions} action(s)  ·  CopyNew={Plan.CopyNew}  ·  Overwrite={Plan.CopyOverwrite}  ·  Verify={Plan.Verify}  ·  Report={Plan.Report}  ·  bytes≈{Plan.TotalCopyBytes:N0}";
}
