namespace AegisSync.Presentation;

// Phase 8.1: each wizard step gets its own ViewModel. NewJobWizardViewModel coordinates step
// transitions and shares per-pair state (left/right path, sync/compare mode) across steps.

public sealed class WizardPair
{
    public string Id { get; init; } = "pair-1";
    public string DisplayName { get; init; } = "Pair 1";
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
    public ObservableCollection<WizardPair> JobPairs { get; } = [];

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

    public bool IsReady => JobPairs.Count > 0 ||
        (!string.IsNullOrWhiteSpace(LeftPath) && !string.IsNullOrWhiteSpace(RightPath));

    public WizardPair? ToPair() => IsReady ? new WizardPair
    {
        Id = SelectedFolderPair?.Id ?? "pair-1",
        DisplayName = SelectedFolderPair?.DisplayName ?? "Pair 1",
        LeftPath = LeftPath!,
        RightPath = RightPath!,
        SyncMode = SyncMode,
        CompareMode = CompareMode,
        ProfilePath = SelectedProfile?.Path
    } : null;

    public IReadOnlyList<WizardPair> ToPairs()
    {
        if (JobPairs.Count > 0)
            return JobPairs.ToArray();

        var pair = ToPair();
        return pair is null ? [] : [pair];
    }

    // Apply a profile's first folder pair to populate the form (Phase 8.1 first cut handles
    // one-pair profiles; multi-pair selection is a follow-up).
    public void ApplyProfilePair(ProfileSummaryDto summary, FolderPairDto pair)
    {
        ProfileErrorMessage = null;
        JobPairs.Clear();
        AddProfilePair(summary, pair);
        SelectedProfile = summary;
        SelectedFolderPair = pair;
        LeftPath = pair.LeftPath;
        RightPath = pair.RightPath;
        if (Enum.TryParse<SyncMode>(pair.SyncMode, ignoreCase: true, out var sm)) SyncMode = sm;
        if (Enum.TryParse<CompareMode>(pair.CompareMode, ignoreCase: true, out var cm)) CompareMode = cm;
        OnPropertyChanged(nameof(IsReady));
    }

    public void ApplyProfilePairs(ProfileSummaryDto summary, IReadOnlyList<FolderPairDto> pairs)
    {
        ProfileErrorMessage = null;
        JobPairs.Clear();
        foreach (var pair in pairs.Where(p => p.IsEnabled))
            AddProfilePair(summary, pair);

        if (JobPairs.Count > 0)
        {
            var first = pairs.First(p => p.IsEnabled);
            SelectedProfile = summary;
            SelectedFolderPair = first;
            LeftPath = first.LeftPath;
            RightPath = first.RightPath;
            if (Enum.TryParse<SyncMode>(first.SyncMode, ignoreCase: true, out var sm)) SyncMode = sm;
            if (Enum.TryParse<CompareMode>(first.CompareMode, ignoreCase: true, out var cm)) CompareMode = cm;
        }
        else
        {
            SetProfileError($"Profile '{summary.DisplayName}' has no enabled folder pairs.");
        }

        OnPropertyChanged(nameof(IsReady));
    }

    private void AddProfilePair(ProfileSummaryDto summary, FolderPairDto pair)
    {
        JobPairs.Add(new WizardPair
        {
            Id = pair.Id,
            DisplayName = string.IsNullOrWhiteSpace(pair.DisplayName) ? pair.Id : pair.DisplayName,
            LeftPath = pair.LeftPath,
            RightPath = pair.RightPath,
            ProfilePath = summary.Path,
            SyncMode = Enum.TryParse<SyncMode>(pair.SyncMode, ignoreCase: true, out var sm) ? sm : SyncMode.OneWayLeftToRight,
            CompareMode = Enum.TryParse<CompareMode>(pair.CompareMode, ignoreCase: true, out var cm) ? cm : CompareMode.Checksum
        });
    }

    public void SetProfileError(string message) => ProfileErrorMessage = message;

    partial void OnLeftPathChanged(string? value)
    {
        if (SelectedProfile is null)
            JobPairs.Clear();
        OnPropertyChanged(nameof(IsReady));
    }

    partial void OnRightPathChanged(string? value)
    {
        if (SelectedProfile is null)
            JobPairs.Clear();
        OnPropertyChanged(nameof(IsReady));
    }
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
                PlanPath: null,
                FolderPairId: pair.ProfilePath is null ? null : pair.Id), ct);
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
    private string? _activeTaskId;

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

    public bool CanCancel => IsRunning && !string.IsNullOrWhiteSpace(_activeTaskId);

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanCancel));
        CancelCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    public async Task CancelAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_activeTaskId)) return;
        var task = await _client.CancelWizardTaskAsync(_activeTaskId, ct);
        StatusMessage = task.Progress.Stage ?? "Cancelling...";
        CancelCommand.NotifyCanExecuteChanged();
    }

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
            var leftTask = await _client.StartScanTaskAsync(new ScanRequestDto(pair.LeftPath, hash), ct);
            LeftManifest = (await WaitForTaskAsync(leftTask, "Scanning left side...", ct)).ScanResult
                ?? throw new InvalidOperationException("Left scan completed without a result.");

            StatusMessage = "Scanning right side...";
            var rightTask = await _client.StartScanTaskAsync(
                new ScanRequestDto(pair.RightPath, hash, AllowMissingAsEmpty: true), ct);
            RightManifest = (await WaitForTaskAsync(rightTask, "Scanning right side...", ct)).ScanResult
                ?? throw new InvalidOperationException("Right scan completed without a result.");

            StatusMessage = "Building plan...";
            var planTask = await _client.StartPlanTaskAsync(new PlanRequestDto(
                LeftManifestPath: LeftManifest.ManifestPath,
                RightManifestPath: RightManifest.ManifestPath,
                SyncMode: pair.SyncMode.ToString(),
                CompareMode: pair.CompareMode.ToString()), ct);
            PlanResult = (await WaitForTaskAsync(planTask, "Building plan...", ct)).PlanResult
                ?? throw new InvalidOperationException("Plan task completed without a result.");

            StatusMessage = $"Plan ready: {PlanResult.TotalActions} action(s).";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Cancelled.";
            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = null;
        }
        finally
        {
            IsRunning = false;
            _activeTaskId = null;
            OnPropertyChanged(nameof(HasResult));
            OnPropertyChanged(nameof(CanCancel));
            CancelCommand.NotifyCanExecuteChanged();
        }
    }

    private async Task<WizardTaskDto> WaitForTaskAsync(
        WizardTaskDto task,
        string fallbackStage,
        CancellationToken ct)
    {
        _activeTaskId = task.TaskId;
        OnPropertyChanged(nameof(CanCancel));
        CancelCommand.NotifyCanExecuteChanged();
        UpdateFromTask(task, fallbackStage);

        while (task.Status is "Queued" or "Running" or "Cancelling")
        {
            await Task.Delay(TimeSpan.FromMilliseconds(300), ct);
            task = await _client.GetWizardTaskAsync(task.TaskId, ct)
                ?? throw new InvalidOperationException($"Wizard task '{task.TaskId}' was not found.");
            UpdateFromTask(task, fallbackStage);
        }

        _activeTaskId = null;
        OnPropertyChanged(nameof(CanCancel));
        CancelCommand.NotifyCanExecuteChanged();

        return task.Status switch
        {
            "Succeeded" => task,
            "Cancelled" => throw new OperationCanceledException($"Wizard task '{task.TaskId}' was cancelled."),
            "Failed" => throw new InvalidOperationException(task.ErrorMessage ?? $"Wizard task '{task.TaskId}' failed."),
            _ => throw new InvalidOperationException($"Wizard task '{task.TaskId}' ended in unexpected state '{task.Status}'.")
        };
    }

    private void UpdateFromTask(WizardTaskDto task, string fallbackStage)
    {
        var progress = task.Progress;
        var stage = string.IsNullOrWhiteSpace(progress.Stage) ? fallbackStage : progress.Stage;
        if (progress.FilesProcessed > 0 || progress.BytesProcessed > 0 || progress.ErrorCount > 0)
        {
            StatusMessage = $"{stage} {progress.FilesProcessed:N0} file(s), {progress.BytesProcessed:N0} byte(s), {progress.ErrorCount:N0} error(s)";
        }
        else
        {
            StatusMessage = stage;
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

    public ObservableCollection<PlanActionReviewViewModel> Actions { get; } = [];
    public ObservableCollection<PlanActionReviewViewModel> FilteredActions { get; } = [];

    [ObservableProperty]
    private string? _filterText;

    [ObservableProperty]
    private string? _typeFilter;

    [ObservableProperty]
    private string? _approvalFilter;

    public IReadOnlyList<string> TypeFilters { get; } = ["All", "CopyNew", "CopyOverwrite", "Verify", "Report"];
    public IReadOnlyList<string> ApprovalFilters { get; } = ["All", "Process", "Ignore", "LeftToRight", "RightToLeft"];

    public void Load(PlanResultDto plan)
    {
        Plan = plan;
        Actions.Clear();
        foreach (var a in plan.Actions) Actions.Add(new PlanActionReviewViewModel(a));
        ApplyFilters();
    }

    public void Reset()
    {
        Plan = null;
        Actions.Clear();
        FilteredActions.Clear();
        FilterText = null;
        TypeFilter = null;
        ApprovalFilter = null;
    }

    public bool HasPlan => Plan is not null;
    public string PlanPath => Plan?.PlanPath ?? "";
    public PlanApprovalRequestDto? ToApprovalRequest() => Plan is null
        ? null
        : new PlanApprovalRequestDto(
            Plan.PlanPath,
            Actions.Select(a => new PlanActionApprovalDto(a.ActionId, a.Approval)).ToArray());

    public string Summary => Plan is null
        ? ""
        : $"{Plan.TotalActions} action(s)  ·  CopyNew={Plan.CopyNew}  ·  Overwrite={Plan.CopyOverwrite}  ·  Verify={Plan.Verify}  ·  Report={Plan.Report}  ·  bytes≈{Plan.TotalCopyBytes:N0}";

    partial void OnFilterTextChanged(string? value) => ApplyFilters();
    partial void OnTypeFilterChanged(string? value) => ApplyFilters();
    partial void OnApprovalFilterChanged(string? value) => ApplyFilters();

    private void ApplyFilters()
    {
        var query = Actions.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(FilterText))
        {
            var needle = FilterText.Trim();
            query = query.Where(a =>
                a.RelativePath.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                a.ActionId.Contains(needle, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(TypeFilter) && TypeFilter != "All")
            query = query.Where(a => string.Equals(a.Type, TypeFilter, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(ApprovalFilter) && ApprovalFilter != "All")
            query = query.Where(a => string.Equals(a.Approval, ApprovalFilter, StringComparison.OrdinalIgnoreCase));

        FilteredActions.Clear();
        foreach (var action in query)
            FilteredActions.Add(action);
    }
}

public partial class PlanActionReviewViewModel : ObservableObject
{
    public PlanActionReviewViewModel(PlanActionDto action)
    {
        ActionId = action.ActionId;
        RelativePath = action.RelativePath;
        Type = action.Type;
        Reason = action.Reason;
        ExpectedSizeBytes = action.ExpectedSizeBytes;
        Approval = string.IsNullOrWhiteSpace(action.Approval) ? "Process" : action.Approval;
    }

    public string ActionId { get; }
    public string RelativePath { get; }
    public string Type { get; }
    public string Reason { get; }
    public long? ExpectedSizeBytes { get; }
    public IReadOnlyList<string> AvailableApprovals { get; } = ["Process", "Ignore"];

    [ObservableProperty]
    private string _approval = "Process";
}
