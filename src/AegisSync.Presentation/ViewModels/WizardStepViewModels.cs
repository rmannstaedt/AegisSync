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
        if (picked is not null) LeftPath = CleanPathText(picked);
    }

    [RelayCommand]
    public async Task PickRightAsync()
    {
        if (_folderPicker is null) return;
        var picked = await _folderPicker.PickFolderAsync("Pick the RIGHT (destination) folder", RightPath);
        if (picked is not null) RightPath = CleanPathText(picked);
    }

    [RelayCommand]
    public async Task PickRightParentAsync()
    {
        if (_folderPicker is null) return;
        var picked = await _folderPicker.PickFolderAsync(
            "Pick the parent folder where the RIGHT destination folder should be created",
            GetRightParentInitialPath());
        var parentPath = CleanPathText(picked);
        if (parentPath is not null) RightPath = Path.Combine(parentPath, GetLeftFolderName());
    }

    private string? GetRightParentInitialPath()
    {
        var rightPath = CleanPathText(RightPath);
        if (rightPath is null)
            return null;

        var trimmed = TrimTrailingSeparators(rightPath);
        return Path.GetDirectoryName(trimmed) ?? trimmed;
    }

    private string GetLeftFolderName()
    {
        var leftPath = CleanPathText(LeftPath);
        if (leftPath is null)
            return "NewFolder";

        var folderName = Path.GetFileName(TrimTrailingSeparators(leftPath));
        return string.IsNullOrWhiteSpace(folderName) ? "NewFolder" : folderName;
    }

    private static string? CleanPathText(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        return path.Trim();
    }

    private static string TrimTrailingSeparators(string path)
    {
        var trimmed = path.Trim();
        var root = Path.GetPathRoot(trimmed);
        if (!string.IsNullOrWhiteSpace(root) &&
            string.Equals(trimmed, root, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        return trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public bool IsReady => JobPairs.Count > 0 ||
        (CleanPathText(LeftPath) is not null && CleanPathText(RightPath) is not null);

    public void NormalizePathInputs()
    {
        var leftPath = CleanPathText(LeftPath);
        var rightPath = CleanPathText(RightPath);

        if (!string.Equals(LeftPath, leftPath, StringComparison.Ordinal))
            LeftPath = leftPath;

        if (!string.Equals(RightPath, rightPath, StringComparison.Ordinal))
            RightPath = rightPath;

        OnPropertyChanged(nameof(IsReady));
    }

    public WizardPair? ToPair()
    {
        if (JobPairs.Count > 0)
            return JobPairs[0];

        var leftPath = CleanPathText(LeftPath);
        var rightPath = CleanPathText(RightPath);
        if (leftPath is null || rightPath is null)
            return null;

        return new WizardPair
        {
            Id = SelectedFolderPair?.Id ?? "pair-1",
            DisplayName = SelectedFolderPair?.DisplayName ?? "Pair 1",
            LeftPath = leftPath ?? "",
            RightPath = rightPath ?? "",
            SyncMode = SyncMode,
            CompareMode = CompareMode,
            ProfilePath = SelectedProfile?.Path
        };
    }

    public IReadOnlyList<WizardPair> ToPairs()
    {
        if (JobPairs.Count > 0)
            return JobPairs.ToArray();

        var pair = ToPair();
        return pair is null ? [] : [pair];
    }

    public void Reset()
    {
        ProfileErrorMessage = null;
        SelectedProfile = null;
        SelectedFolderPair = null;
        LeftPath = null;
        RightPath = null;
        SyncMode = SyncMode.OneWayLeftToRight;
        CompareMode = CompareMode.Checksum;
        JobPairs.Clear();
        OnPropertyChanged(nameof(IsReady));
    }

    public void LoadDraftPairs(IReadOnlyList<WizardPair> pairs)
    {
        Reset();
        if (pairs.Count == 0)
            return;

        var first = pairs[0];
        LeftPath = first.LeftPath;
        RightPath = first.RightPath;
        SyncMode = first.SyncMode;
        CompareMode = first.CompareMode;
        foreach (var pair in pairs)
            JobPairs.Add(pair);

        OnPropertyChanged(nameof(IsReady));
    }

    // Apply a saved definition's first folder pair to populate the form.
    public void ApplyProfilePair(ProfileSummaryDto summary, FolderPairDto pair)
    {
        ProfileErrorMessage = null;
        JobPairs.Clear();
        AddProfilePair(summary, pair);
        SelectedProfile = summary;
        SelectedFolderPair = pair;
        LeftPath = CleanPathText(pair.LeftPath);
        RightPath = CleanPathText(pair.RightPath);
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
            LeftPath = CleanPathText(first.LeftPath);
            RightPath = CleanPathText(first.RightPath);
            if (Enum.TryParse<SyncMode>(first.SyncMode, ignoreCase: true, out var sm)) SyncMode = sm;
            if (Enum.TryParse<CompareMode>(first.CompareMode, ignoreCase: true, out var cm)) CompareMode = cm;
        }
        else
        {
            SetProfileError($"Job definition '{summary.DisplayName}' has no enabled folder pairs.");
        }

        OnPropertyChanged(nameof(IsReady));
    }

    private void AddProfilePair(ProfileSummaryDto summary, FolderPairDto pair)
    {
        JobPairs.Add(new WizardPair
        {
            Id = pair.Id,
            DisplayName = string.IsNullOrWhiteSpace(pair.DisplayName) ? pair.Id : pair.DisplayName,
            LeftPath = CleanPathText(pair.LeftPath) ?? "",
            RightPath = CleanPathText(pair.RightPath) ?? "",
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

    public bool HasIssues => Issues.Count > 0;

    public bool HasErrorMessage => !string.IsNullOrWhiteSpace(ErrorMessage);

    public string PreflightStatusText
    {
        get
        {
            if (IsRunning)
                return "Checking whether this run can be prepared...";

            if (!string.IsNullOrWhiteSpace(ErrorMessage))
                return "Sorry, AegisSync could not complete the preflight checks.";

            if (!HasRun)
                return "Preflight checks are waiting to start.";

            if (ErrorCount > 0)
                return ErrorCount == 1
                    ? "Sorry, there is an error to fix before we can continue."
                    : $"Sorry, there are {ErrorCount:N0} errors to fix before we can continue.";

            if (WarningCount > 0)
                return WarningCount == 1
                    ? "OK to proceed, with one warning to review."
                    : $"OK to proceed, with {WarningCount:N0} warnings to review.";

            return "OK to proceed.";
        }
    }

    public string PreflightGuidanceText
    {
        get
        {
            if (IsRunning)
                return "AegisSync is checking paths and safety rules for this folder pair.";

            if (!string.IsNullOrWhiteSpace(ErrorMessage))
                return "Please try again. If the problem repeats, check that the master service is running and reachable.";

            if (!HasRun)
                return "Checks will run automatically when you start a run.";

            if (ErrorCount > 0)
                return "Fix the item below, then run the preparation again.";

            if (WarningCount > 0)
                return "You can continue, but review the warning below before approving the plan.";

            return "No blocking problems were found.";
        }
    }

    public string IssueListHeader => ErrorCount > 0
        ? "What needs attention:"
        : WarningCount > 0
            ? "Things to notice:"
            : "Notes:";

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
            NotifyPreflightSummaryChanged();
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
        NotifyPreflightSummaryChanged();
    }

    partial void OnIsRunningChanged(bool value) => NotifyPreflightSummaryChanged();
    partial void OnErrorMessageChanged(string? value) => NotifyPreflightSummaryChanged();
    partial void OnHasRunChanged(bool value) => NotifyPreflightSummaryChanged();

    private void NotifyPreflightSummaryChanged()
    {
        OnPropertyChanged(nameof(HasIssues));
        OnPropertyChanged(nameof(HasErrorMessage));
        OnPropertyChanged(nameof(PreflightStatusText));
        OnPropertyChanged(nameof(PreflightGuidanceText));
        OnPropertyChanged(nameof(IssueListHeader));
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
    public bool HasNoActions => PlanResult is not null && PlanResult.TotalActions == 0;
    public bool HasPlannedActions => PlanResult is not null && PlanResult.TotalActions > 0;
    public string PlanStatusText => PlanResult is null
        ? ""
        : HasNoActions
            ? "No changes found."
            : $"Plan ready: {PlanResult.TotalActions:N0} action(s).";
    public string PlanGuidanceText => PlanResult is null
        ? ""
        : HasNoActions
            ? "This folder pair is already up to date. There is no plan review needed for this pair."
            : "Review the planned actions on the next screen before submitting.";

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
            OnPropertyChanged(nameof(HasNoActions));
            OnPropertyChanged(nameof(HasPlannedActions));
            OnPropertyChanged(nameof(PlanStatusText));
            OnPropertyChanged(nameof(PlanGuidanceText));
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
        OnPropertyChanged(nameof(HasNoActions));
        OnPropertyChanged(nameof(HasPlannedActions));
        OnPropertyChanged(nameof(PlanStatusText));
        OnPropertyChanged(nameof(PlanGuidanceText));
    }
}

public partial class PlanReviewStepViewModel : ObservableObject
{
    private static readonly IPlanSafetyGuard SafetyGuard = new SuspiciousBatchPlanSafetyGuard();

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

    [ObservableProperty]
    private string? _reasonFilter;

    [ObservableProperty]
    private bool _isApproved;

    [ObservableProperty]
    private string? _safetyWarningText;

    public IReadOnlyList<string> TypeFilters { get; } = ["All", "CopyNew", "CopyOverwrite", "Verify", "Report"];
    public IReadOnlyList<PlanActionDecisionOption> DecisionFilters { get; } =
    [
        new("All", "All decisions"),
        new("Process", "Include (process)"),
        new("Ignore", "Skip (ignore)")
    ];
    public ObservableCollection<PlanActionReasonFilterOption> ReasonFilters { get; } = [];

    public void Load(PlanResultDto plan)
    {
        Plan = plan;
        ClearActions();
        foreach (var a in plan.Actions)
            AddAction(new PlanActionReviewViewModel(a));
        ReloadReasonFilters();
        FilterText = null;
        TypeFilter = "All";
        ApprovalFilter = "All";
        ReasonFilter = "All";
        IsApproved = false;
        SafetyWarningText = BuildSafetyWarning(plan);
        ApplyFilters();
        NotifyPlanStatsChanged();
    }

    public void Reset()
    {
        Plan = null;
        ClearActions();
        FilteredActions.Clear();
        FilterText = null;
        TypeFilter = null;
        ApprovalFilter = null;
        ReasonFilter = null;
        IsApproved = false;
        SafetyWarningText = null;
        ReasonFilters.Clear();
        NotifyPlanStatsChanged();
    }

    public bool HasPlan => Plan is not null;
    public bool HasActions => Actions.Count > 0;
    public bool HasNoActions => HasPlan && Actions.Count == 0;
    public bool CanAdvance => HasNoActions || IsApproved;
    public bool HasSafetyWarning => !string.IsNullOrWhiteSpace(SafetyWarningText);
    public string PlanPath => Plan?.PlanPath ?? "";
    public string ReviewStatusText => Plan is null
        ? ""
        : HasNoActions
            ? "No changes found."
            : "Review the planned actions before continuing.";
    public string ReviewGuidanceText => Plan is null
        ? ""
        : HasNoActions
            ? "This folder pair is already up to date. There is nothing to approve or submit for this pair."
            : "Choose which actions to include, then approve the reviewed plan before continuing.";
    public string ApprovalHeading => HasNoActions ? "No approval needed" : "Plan approval";
    public string ApprovalHelpText => HasNoActions
        ? "There are no planned actions for this folder pair. Use Next to continue."
        : "Approve the reviewed plan before continuing.";
    public string RunDirectionText => Plan?.SyncMode switch
    {
        "OneWayLeftToRight" => "This is a one-way run: approved actions copy from left to right. It is not a two-way synchronisation.",
        "VerifyOnly" => "This is a verification run: AegisSync reports differences without copying files.",
        "OneWayRightToLeft" => "This is a one-way run: approved actions copy from right to left. It is not a two-way synchronisation.",
        "TwoWay" => "This is a two-way synchronisation run. Review every planned action carefully before approving.",
        null => "",
        _ => $"Sync mode: {Plan.SyncMode}."
    };
    public PlanApprovalRequestDto? ToApprovalRequest() => Plan is null
        ? null
        : new PlanApprovalRequestDto(
            Plan.PlanPath,
            Actions.Select(a => new PlanActionApprovalDto(a.ActionId, a.Approval)).ToArray());

    public PlanResultDto? ToPlanResult() => Plan is null
        ? null
        : Plan with
        {
            Actions = Actions.Select(a => new PlanActionDto(
                a.ActionId,
                a.RelativePath,
                a.Type,
                a.Reason,
                a.ExpectedSizeBytes,
                a.Approval,
                a.ExpectedDestinationSizeBytes)).ToArray()
        };

    public string Summary => Plan is null
        ? ""
        : HasNoActions
            ? "0 actions · no changes found"
        : $"{Plan.TotalActions:N0} action(s)  ·  Copy new={Plan.CopyNew:N0}  ·  Overwrite={Plan.CopyOverwrite:N0}  ·  Verify={Plan.Verify:N0}  ·  Report={Plan.Report:N0}  ·  data≈{FormatDisplayBytes(Plan.TotalCopyBytes)}";

    public int AllCount => Actions.Count;
    public int CopyNewCount => CountType("CopyNew");
    public int CopyOverwriteCount => CountType("CopyOverwrite");
    public int VerifyCount => CountType("Verify");
    public int ReportCount => CountType("Report");
    public int FilteredCount => FilteredActions.Count;
    public long FilteredBytes => FilteredActions.Sum(a => a.ExpectedSizeBytes ?? 0);
    public int ProcessCount => FilteredActions.Count(a => string.Equals(a.Approval, "Process", StringComparison.OrdinalIgnoreCase));
    public int IgnoreCount => FilteredActions.Count(a => string.Equals(a.Approval, "Ignore", StringComparison.OrdinalIgnoreCase));
    public string Statistics => Plan is null
        ? ""
        : $"Showing {FilteredCount:N0} of {AllCount:N0} action(s)  ·  data≈{FormatDisplayBytes(FilteredBytes)}  ·  include={ProcessCount:N0}  ·  skip={IgnoreCount:N0}";

    [RelayCommand]
    public void SetTypeFilter(string? type) => TypeFilter = string.IsNullOrWhiteSpace(type) ? "All" : type;

    partial void OnFilterTextChanged(string? value) => ApplyFilters();
    partial void OnTypeFilterChanged(string? value) => ApplyFilters();
    partial void OnApprovalFilterChanged(string? value) => ApplyFilters();
    partial void OnReasonFilterChanged(string? value) => ApplyFilters();
    partial void OnIsApprovedChanged(bool value) => OnPropertyChanged(nameof(CanAdvance));
    partial void OnSafetyWarningTextChanged(string? value) => OnPropertyChanged(nameof(HasSafetyWarning));

    private static string? BuildSafetyWarning(PlanResultDto plan)
    {
        SyncPlan syncPlan;
        try
        {
            syncPlan = new SyncPlan
            {
                RunIdCandidate = Path.GetFileNameWithoutExtension(plan.PlanPath),
                LeftRoot = plan.LeftRoot,
                RightRoot = plan.RightRoot,
                SyncMode = ParseOrDefault(plan.SyncMode, SyncMode.OneWayLeftToRight),
                CompareMode = ParseOrDefault(plan.CompareMode, CompareMode.Checksum),
                GeneratedAt = DateTimeOffset.UtcNow,
                Actions = plan.Actions.Select(ToSyncAction).ToArray()
            };
        }
        catch
        {
            return null;
        }

        var assessment = SafetyGuard.Assess(syncPlan);
        if (!assessment.IsBlocked)
            return null;

        return "Safety review: " +
            string.Join("; ", assessment.Findings.Select(f => $"{f.Code}: {f.Message}"));
    }

    private static SyncAction ToSyncAction(PlanActionDto action) => new()
    {
        ActionId = action.ActionId,
        RelativePath = RelativeFilePath.Parse(action.RelativePath),
        Type = ParseOrDefault(action.Type, SyncActionType.Report),
        Reason = ParseOrDefault(action.Reason, ActionReason.Different),
        ExpectedSizeBytes = action.ExpectedSizeBytes,
        ExpectedDestinationSizeBytes = action.ExpectedDestinationSizeBytes,
        Approval = ParseOrDefault(action.Approval, PlanActionApproval.Process)
    };

    private static TEnum ParseOrDefault<TEnum>(string? value, TEnum fallback)
        where TEnum : struct =>
        Enum.TryParse<TEnum>(value, ignoreCase: true, out var parsed) ? parsed : fallback;

    private void AddAction(PlanActionReviewViewModel action)
    {
        action.PropertyChanged += OnActionPropertyChanged;
        Actions.Add(action);
    }

    private void ClearActions()
    {
        foreach (var action in Actions)
            action.PropertyChanged -= OnActionPropertyChanged;
        Actions.Clear();
    }

    private void OnActionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlanActionReviewViewModel.Approval))
            ApplyFilters();
    }

    private void ReloadReasonFilters()
    {
        ReasonFilters.Clear();
        ReasonFilters.Add(new("All", "All reasons"));
        foreach (var reason in Actions
            .Select(a => a.Reason)
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase))
        {
            ReasonFilters.Add(new(reason, PlanActionReviewViewModel.ToReasonLabel(reason)));
        }
    }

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
        if (!string.IsNullOrWhiteSpace(ReasonFilter) && ReasonFilter != "All")
            query = query.Where(a => string.Equals(a.Reason, ReasonFilter, StringComparison.OrdinalIgnoreCase));

        FilteredActions.Clear();
        foreach (var action in query)
            FilteredActions.Add(action);
        NotifyPlanStatsChanged();
    }

    private int CountType(string type) =>
        Actions.Count(a => string.Equals(a.Type, type, StringComparison.OrdinalIgnoreCase));

    private static string FormatDisplayBytes(long bytes)
    {
        const long KB = 1024;
        const long MB = 1024 * KB;
        const long GB = 1024 * MB;

        if (bytes >= GB) return $"{bytes / (double)GB:0.##} GB";
        if (bytes >= MB) return $"{bytes / (double)MB:0.##} MB";
        if (bytes >= KB) return $"{bytes / (double)KB:0.##} KB";
        return bytes == 0 ? "0 KB" : "<1 KB";
    }

    private void NotifyPlanStatsChanged()
    {
        OnPropertyChanged(nameof(HasPlan));
        OnPropertyChanged(nameof(HasActions));
        OnPropertyChanged(nameof(HasNoActions));
        OnPropertyChanged(nameof(CanAdvance));
        OnPropertyChanged(nameof(HasSafetyWarning));
        OnPropertyChanged(nameof(IsApproved));
        OnPropertyChanged(nameof(SafetyWarningText));
        OnPropertyChanged(nameof(ReviewStatusText));
        OnPropertyChanged(nameof(ReviewGuidanceText));
        OnPropertyChanged(nameof(RunDirectionText));
        OnPropertyChanged(nameof(ApprovalHeading));
        OnPropertyChanged(nameof(ApprovalHelpText));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(AllCount));
        OnPropertyChanged(nameof(CopyNewCount));
        OnPropertyChanged(nameof(CopyOverwriteCount));
        OnPropertyChanged(nameof(VerifyCount));
        OnPropertyChanged(nameof(ReportCount));
        OnPropertyChanged(nameof(FilteredCount));
        OnPropertyChanged(nameof(FilteredBytes));
        OnPropertyChanged(nameof(ProcessCount));
        OnPropertyChanged(nameof(IgnoreCount));
        OnPropertyChanged(nameof(Statistics));
    }
}

public partial class PlanActionReviewViewModel : ObservableObject
{
    private readonly string _fileName;
    private readonly string _parentPath;

    public PlanActionReviewViewModel(PlanActionDto action)
    {
        ActionId = action.ActionId;
        RelativePath = action.RelativePath;
        Type = action.Type;
        Reason = action.Reason;
        ExpectedSizeBytes = action.ExpectedSizeBytes;
        ExpectedDestinationSizeBytes = action.ExpectedDestinationSizeBytes;
        _fileName = GetFileName(action.RelativePath);
        _parentPath = GetParentPath(action.RelativePath);
        Approval = string.IsNullOrWhiteSpace(action.Approval) ? "Process" : action.Approval;
    }

    public string ActionId { get; }
    public string RelativePath { get; }
    public string Type { get; }
    public string Reason { get; }
    public long? ExpectedSizeBytes { get; }
    public long? ExpectedDestinationSizeBytes { get; }
    public string FileKindLabel => GetFileKindLabel(_fileName);
    public bool LeftFileExists => !string.Equals(Reason, "OnlyInRight", StringComparison.OrdinalIgnoreCase);
    public bool RightFileExists => !string.Equals(Reason, "OnlyInLeft", StringComparison.OrdinalIgnoreCase);
    public string LeftFileName => LeftFileExists ? _fileName : "";
    public string RightFileName => RightFileExists ? _fileName : "";
    public string LeftDetail => LeftFileExists ? _parentPath : "<not present>";
    public string RightDetail => RightFileExists ? _parentPath : "<not present>";
    public long? LeftSizeBytes => LeftFileExists ? ExpectedSizeBytes : null;
    public long? RightSizeBytes => !RightFileExists
        ? null
        : !LeftFileExists
            ? ExpectedSizeBytes
            : ExpectedDestinationSizeBytes;
    public string LeftSubtext => BuildSideSubtext(LeftDetail, LeftSizeBytes);
    public string RightSubtext => BuildSideSubtext(RightDetail, RightSizeBytes);
    public string ReasonLabel => ToReasonLabel(Reason);
    public string OperationGlyph => Type switch
    {
        "CopyNew" => "->",
        "CopyOverwrite" => "->",
        "Verify" => "OK",
        _ => "!"
    };
    public string OperationLabel => Type switch
    {
        "CopyNew" => "Copy left to right",
        "CopyOverwrite" => "Overwrite right from left",
        "Verify" => "Verify",
        _ => "Report only"
    };
    public string OperationToolTip =>
        $"{OperationLabel}. Include keeps this planned action in the submitted job; skip leaves it out.";

    public bool IsIncluded
    {
        get => string.Equals(Approval, "Process", StringComparison.OrdinalIgnoreCase);
        set
        {
            if (value && !IsIncluded)
                Approval = "Process";
        }
    }

    public bool IsSkipped
    {
        get => string.Equals(Approval, "Ignore", StringComparison.OrdinalIgnoreCase);
        set
        {
            if (value && !IsSkipped)
                Approval = "Ignore";
        }
    }

    [ObservableProperty]
    private string _approval = "Process";

    partial void OnApprovalChanged(string value)
    {
        OnPropertyChanged(nameof(IsIncluded));
        OnPropertyChanged(nameof(IsSkipped));
    }

    private static string GetFileName(string relativePath)
    {
        var normalized = NormalizePathForDisplay(relativePath);
        var fileName = Path.GetFileName(normalized);
        return string.IsNullOrWhiteSpace(fileName) ? relativePath : fileName;
    }

    private static string GetParentPath(string relativePath)
    {
        var normalized = NormalizePathForDisplay(relativePath);
        var parent = Path.GetDirectoryName(normalized);
        if (string.IsNullOrWhiteSpace(parent))
            return "";

        return parent.Replace(Path.DirectorySeparatorChar, '/');
    }

    private static string BuildSideSubtext(string detail, long? sizeBytes)
    {
        var hasDetail = !string.IsNullOrWhiteSpace(detail);
        var sizeText = FormatDisplayBytes(sizeBytes);

        return (hasDetail, string.IsNullOrWhiteSpace(sizeText)) switch
        {
            (true, false) => $"{detail} - {sizeText}",
            (true, true) => detail,
            (false, false) => sizeText,
            _ => ""
        };
    }

    private static string FormatDisplayBytes(long? bytes)
    {
        if (bytes is null)
            return "";

        const long KB = 1024;
        const long MB = 1024 * KB;
        const long GB = 1024 * MB;
        var value = bytes.Value;

        if (value >= GB) return $"{value / (double)GB:0.##} GB";
        if (value >= MB) return $"{value / (double)MB:0.##} MB";
        if (value >= KB) return $"{value / (double)KB:0.##} KB";
        return value == 0 ? "0 KB" : "<1 KB";
    }

    public static string ToReasonLabel(string value) => value switch
    {
        "OnlyInLeft" => "Only on left",
        "OnlyInRight" => "Only on right",
        "Different" => "Files differ",
        "Unstable" => "Changed during scan",
        "Same" => "Same file",
        _ => SplitIdentifier(value)
    };

    private static string SplitIdentifier(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "";

        var chars = new List<char>(value.Length + 4);
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (i > 0 && char.IsUpper(ch) && !char.IsWhiteSpace(value[i - 1]))
                chars.Add(' ');
            chars.Add(ch);
        }

        return new string(chars.ToArray());
    }

    private static string GetFileKindLabel(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        if (string.IsNullOrWhiteSpace(extension))
            return "FILE";

        var label = extension.TrimStart('.').ToUpperInvariant();
        return label.Length <= 4 ? label : label[..4];
    }

    private static string NormalizePathForDisplay(string relativePath) =>
        relativePath.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
}

public sealed record PlanActionDecisionOption(string Value, string Label);

public sealed record PlanActionReasonFilterOption(string Value, string Label);
