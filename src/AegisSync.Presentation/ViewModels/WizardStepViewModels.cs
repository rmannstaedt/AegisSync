namespace AegisSync.Presentation;

// Each wizard step gets its own ViewModel. NewJobWizardViewModel coordinates step transitions
// and shares per-pair state (left/right path, sync/compare mode) across steps.

// Represents the pair selected or drafted for the current wizard run.
public sealed class WizardPair
{
    public string Id { get; init; } = "pair-1";
    public string DisplayName { get; init; } = "Pair 1";
    public string LeftPath { get; init; } = "";
    public string RightPath { get; init; } = "";
    public string? LeftEndpointId { get; init; }
    public string? RightEndpointId { get; init; }
    public SyncMode SyncMode { get; init; } = SyncMode.OneWayLeftToRight;
    public CompareMode CompareMode { get; init; } = CompareMode.Checksum;
    public DeletePolicy DeletePolicy { get; init; } = DeletePolicy.Ignore;
    public string? ProfilePath { get; init; }
}

// Owns presentation state and transitions for the folder pairs wizard step.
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
            DeletePolicy = DeletePolicies.ForSavedPair(SyncMode),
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

    public void LoadPairs(IReadOnlyList<WizardPair> pairs)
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
        var mode = Enum.TryParse<SyncMode>(pair.SyncMode, ignoreCase: true, out var sm) ? sm : SyncMode.OneWayLeftToRight;
        JobPairs.Add(new WizardPair
        {
            Id = pair.Id,
            DisplayName = string.IsNullOrWhiteSpace(pair.DisplayName) ? pair.Id : pair.DisplayName,
            LeftPath = CleanPathText(pair.LeftPath) ?? "",
            RightPath = CleanPathText(pair.RightPath) ?? "",
            LeftEndpointId = pair.LeftEndpointId,
            RightEndpointId = pair.RightEndpointId,
            ProfilePath = summary.Path,
            SyncMode = mode,
            CompareMode = Enum.TryParse<CompareMode>(pair.CompareMode, ignoreCase: true, out var cm) ? cm : CompareMode.Checksum,
            DeletePolicy = DeletePolicies.ForSavedPair(mode)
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

// Owns presentation state and transitions for the preflight wizard step.
public partial class PreflightStepViewModel : ObservableObject
{
    private readonly IOrchestratorControlClient _client;

    public ObservableCollection<PreflightIssueDto> Issues { get; } = [];

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _hasRun;

    public PreflightStepViewModel(IOrchestratorControlClient client) => _client = client;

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
                return "Running preflight checks...";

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

            return "Preflight passed.";
        }
    }

    public string PreflightGuidanceText
    {
        get
        {
            if (IsRunning)
                return "AegisSync is checking paths and safety rules before building the review plan.";

            if (!string.IsNullOrWhiteSpace(ErrorMessage))
                return "Please try again. If the problem repeats, check that the orchestrator service is running and reachable.";

            if (!HasRun)
                return "Checks will run automatically when you start a run.";

            if (ErrorCount > 0)
                return "Fix the item below, then run the preparation again.";

            if (WarningCount > 0)
                return "You can continue, but review the warning below before approving the plan.";

            return "No blocking preflight problems were found.";
        }
    }

    public string IssueListHeader => ErrorCount > 0
        ? "What needs attention:"
        : WarningCount > 0
            ? "Things to notice:"
            : "Notes:";

    public Task RunAsync(WizardPair pair, CancellationToken ct = default) =>
        RunAsync(pair, retainedIssues: null, ct: ct);

    public void BeginRunPreparation()
    {
        Issues.Clear();
        ErrorMessage = null;
        HasRun = false;
        IsRunning = true;
        OnPropertyChanged(nameof(ErrorCount));
        OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(InfoCount));
        OnPropertyChanged(nameof(CanAdvance));
        NotifyPreflightSummaryChanged();
    }

    public async Task RunAsync(
        WizardPair pair,
        IReadOnlyList<PreflightIssueDto>? retainedIssues,
        bool preserveDisplayWhileRunning = false,
        CancellationToken ct = default)
    {
        if (!preserveDisplayWhileRunning)
        {
            IsRunning = true;
            ErrorMessage = null;
            Issues.Clear();
            if (retainedIssues is not null)
            {
                foreach (var issue in retainedIssues)
                    Issues.Add(issue);
            }
        }

        try
        {
            var result = await _client.PreflightAsync(new PreflightRequestDto(
                ProfilePath: pair.ProfilePath,
                PlanPath: null,
                FolderPairId: pair.Id), ct);
            if (preserveDisplayWhileRunning)
            {
                LoadResult([.. retainedIssues ?? [], .. result.Issues]);
            }
            else
            {
                foreach (var issue in result.Issues) Issues.Add(issue);
                HasRun = true;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            if (preserveDisplayWhileRunning)
                LoadResult(retainedIssues ?? [], ex.Message);
            else
                ErrorMessage = ex.Message;
        }
        finally
        {
            if (!preserveDisplayWhileRunning)
            {
                IsRunning = false;
                OnPropertyChanged(nameof(ErrorCount));
                OnPropertyChanged(nameof(WarningCount));
                OnPropertyChanged(nameof(InfoCount));
                OnPropertyChanged(nameof(CanAdvance));
                NotifyPreflightSummaryChanged();
            }
        }
    }

    public void LoadResult(IReadOnlyList<PreflightIssueDto> issues, string? errorMessage = null, bool hasRun = true)
    {
        Issues.Clear();
        foreach (var issue in issues)
            Issues.Add(issue);
        ErrorMessage = errorMessage;
        HasRun = hasRun;
        IsRunning = false;
        OnPropertyChanged(nameof(ErrorCount));
        OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(InfoCount));
        OnPropertyChanged(nameof(CanAdvance));
        NotifyPreflightSummaryChanged();
    }

    public void Reset()
    {
        Issues.Clear();
        HasRun = false;
        IsRunning = false;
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

// Owns presentation state and transitions for the compare wizard step.
public partial class CompareStepViewModel : ObservableObject
{
    private const double SpeedSampleRetentionSeconds = 60;
    private const double MinimumRollingSpeedWindowSeconds = 5;
    private const double MaximumRollingSpeedWindowSeconds = 60;
    private const double RollingSpeedRecalculationSeconds = 5;
    private static readonly TimeSpan ProgressRenderInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan TextRenderInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MinimumIndeterminateProgressDuration = TimeSpan.FromSeconds(2);
    private const string StartupStatusText = "Starting endpoint preparation...";
    private const string StartupActivityText = "Waiting for first endpoint progress...";

    private readonly IOrchestratorControlClient _client;
    private readonly object _activeTaskGate = new();
    private readonly object _progressUpdateGate = new();
    private readonly HashSet<string> _activeTaskIds = new(StringComparer.Ordinal);
    private readonly Queue<ProgressSample> _progressSamples = new();
    private readonly Dictionary<string, Queue<ProgressSample>> _preparationLaneProgressSamples = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _lastPreparationLaneUnitsPerSecond = new(StringComparer.Ordinal);
    private DateTimeOffset? _lastProgressRenderAt;
    private DateTimeOffset? _lastTextRenderAt;
    private DateTimeOffset? _indeterminateProgressStartedAt;
    private long? _lastLiveProgressBytesProcessed;
    private long? _lastLiveProgressTotalBytes;
    private double? _lastRollingBytesPerSecond;
    private int? _lastRollingAverageWindowSeconds;
    private DateTimeOffset? _lastRollingSpeedCalculatedAt;
    private string? _lastPreparationDisplaySignature;
    private long _runPreparationSessionId;

    // Keeps progress sample information together while compare step view model processes it.
    private readonly record struct ProgressSample(DateTimeOffset RecordedAt, long UnitsProcessed);
    // Keeps preparation lane work information together while compare step view model processes it.
    private readonly record struct PreparationLaneWork(
        string Key,
        long UnitsProcessed,
        long TotalUnits,
        bool IsActive);

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private bool _isLiveProgressIndeterminate;

    [ObservableProperty]
    private double _liveProgressValue;

    [ObservableProperty]
    private bool _showPreparationWorkloadGrowthHint;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string? _activitySummaryText;

    [ObservableProperty]
    private string? _currentItemText;

    [ObservableProperty]
    private string? _currentItemProgressText;

    [ObservableProperty]
    private PlanResultDto? _planResult;

    [ObservableProperty]
    private RunPreparationResultDto? _preparationResult;

    public CompareStepViewModel(IOrchestratorControlClient client) => _client = client;

    public bool HasResult => PlanResult is not null;
    public bool HasNoActions => PlanResult is not null && PlanResult.TotalActions == 0;
    public bool HasPlannedActions => PlanResult is not null && PlanResult.TotalActions > 0;
    public bool HasErrorMessage => !string.IsNullOrWhiteSpace(ErrorMessage);
    public string DisplayStatusText => HasErrorMessage
        ? "Preparation stopped."
        : StatusMessage ?? "Waiting for preflight to complete...";
    public string ErrorSummaryText => BuildErrorSummary(ErrorMessage);
    public string PlanStatusText => PlanResult is null
        ? ""
        : HasNoActions
            ? "No changes found."
            : $"Plan ready: {FormatCount(PlanResult.TotalActions, "action", "actions")}.";
    public string PlanGuidanceText => PlanResult is null
        ? ""
        : HasNoActions
            ? "This folder pair is already up to date. There is no plan review needed for this pair."
            : "Review the planned actions on the next screen before submitting.";
    public bool HasActivitySummary => !string.IsNullOrWhiteSpace(ActivitySummaryText);
    public bool HasCurrentItemText => !string.IsNullOrWhiteSpace(CurrentItemText);
    public bool HasCurrentItemProgressText => !string.IsNullOrWhiteSpace(CurrentItemProgressText);
    public bool ShowLiveProgress => IsRunning && !HasErrorMessage;
    public bool ShowLiveProgressDetails =>
        ShowLiveProgress &&
        (IsLiveReadStatus(StatusMessage) ||
         IsLiveProgressIndeterminate && IsLivePreparationStageStatus(StatusMessage));
    public bool HasShownLiveProgressDetails => _hasShownLiveProgressDetails;

    public bool CanCancel =>
        IsRunning &&
        (ActiveTaskCount > 0 || !string.IsNullOrWhiteSpace(_currentRunPreparationTaskId));

    private bool _hasShownLiveProgressDetails;
    private string? _currentRunPreparationTaskId;

    public void BeginRunPreparationStartup(string activitySummaryText)
    {
        BeginRunPreparationSession();
        IsRunning = true;
        ErrorMessage = null;
        PlanResult = null;
        PreparationResult = null;
        CurrentItemText = null;
        CurrentItemProgressText = null;
        ShowPreparationWorkloadGrowthHint = true;
        SetHasShownLiveProgressDetails(false);
        ResetLiveProgress();
        IsLiveProgressIndeterminate = true;
        StatusMessage = StartupStatusText;
        ActivitySummaryText = StartupActivityText;
        OnPropertyChanged(nameof(HasResult));
        OnPropertyChanged(nameof(HasNoActions));
        OnPropertyChanged(nameof(HasPlannedActions));
        OnPropertyChanged(nameof(PlanStatusText));
        OnPropertyChanged(nameof(PlanGuidanceText));
    }

    private int ActiveTaskCount
    {
        get
        {
            lock (_activeTaskGate)
                return _activeTaskIds.Count;
        }
    }

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(ShowLiveProgress));
        OnPropertyChanged(nameof(ShowLiveProgressDetails));
        CancelCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsLiveProgressIndeterminateChanged(bool value) =>
        OnPropertyChanged(nameof(ShowLiveProgressDetails));

    [RelayCommand(CanExecute = nameof(CanCancel))]
    public async Task CancelAsync(CancellationToken ct = default)
    {
        string[] activeTaskIds;
        lock (_activeTaskGate)
            activeTaskIds = _activeTaskIds.ToArray();

        if (activeTaskIds.Length == 0 &&
            IsRunning &&
            !string.IsNullOrWhiteSpace(_currentRunPreparationTaskId))
        {
            activeTaskIds = [_currentRunPreparationTaskId];
        }

        if (activeTaskIds.Length == 0) return;

        foreach (var taskId in activeTaskIds)
        {
            var task = await _client.CancelWizardTaskAsync(taskId, ct);
            StatusMessage = task.Progress.Stage ?? "Cancelling...";
        }

        CancelCommand.NotifyCanExecuteChanged();
    }

    public async Task<RunPreparationResultDto> RunPreparationAsync(
        RunPreparationRequestDto request,
        CancellationToken ct = default)
    {
        var sessionId = BeginRunPreparationSession();
        IsRunning = true;
        ErrorMessage = null;
        CurrentItemText = null;
        CurrentItemProgressText = null;
        ShowPreparationWorkloadGrowthHint = true;
        ActivitySummaryText = StartupActivityText;
        StatusMessage = StartupStatusText;
        SetHasShownLiveProgressDetails(false);
        ResetLiveProgress();
        IsLiveProgressIndeterminate = true;
        PlanResult = null;
        PreparationResult = null;
        try
        {
            var task = await _client.StartRunPreparationTaskAsync(request, ct);
            ct.ThrowIfCancellationRequested();
            if (!IsCurrentRunPreparationSession(sessionId))
                throw new OperationCanceledException("Run preparation was superseded.");
            _currentRunPreparationTaskId = task.TaskId;
            OnPropertyChanged(nameof(CanCancel));
            CancelCommand.NotifyCanExecuteChanged();
            var completedTask = await WaitForTaskAsync(task, "Preparing run...", sessionId, ct);
            var result = completedTask.RunPreparationResult
                ?? throw new InvalidOperationException("Run preparation task completed without a preparation result.");
            if (!IsCurrentRunPreparationSession(sessionId))
                throw new OperationCanceledException("Run preparation was superseded.");

            PreparationResult = result;
            PlanResult = result.Plans.Count == 1 ? result.Plans[0] : null;
            StatusMessage = result.Snapshot.Status switch
            {
                "PreflightBlocked" => "Preflight blocked preparation.",
                "Failed" => "Preparation failed.",
                "SucceededWithSkippedPairs" => "Preparation complete with skipped folder pairs.",
                _ => "Preparation complete."
            };
            return result;
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentRunPreparationSession(sessionId))
            {
                StatusMessage = "Cancelled.";
                ErrorMessage = null;
            }
            throw;
        }
        catch (Exception ex)
        {
            if (IsCurrentRunPreparationSession(sessionId))
            {
                ErrorMessage = ex.Message;
                StatusMessage = null;
            }
            throw;
        }
        finally
        {
            if (IsCurrentRunPreparationSession(sessionId))
            {
                IsRunning = false;
                _currentRunPreparationTaskId = null;
                IsLiveProgressIndeterminate = false;
                ShowPreparationWorkloadGrowthHint = false;
                ClearActiveTasks();
                OnPropertyChanged(nameof(HasResult));
                OnPropertyChanged(nameof(HasNoActions));
                OnPropertyChanged(nameof(HasPlannedActions));
                OnPropertyChanged(nameof(PlanStatusText));
                OnPropertyChanged(nameof(PlanGuidanceText));
                OnPropertyChanged(nameof(CanCancel));
                CancelCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private static string FormatCount(long count, string singular, string plural) =>
        $"{count:N0} {(count == 1 ? singular : plural)}";

    private static string FormatBytes(long bytes)
    {
        const long KB = 1024;
        const long MB = 1024 * KB;
        const long GB = 1024 * MB;

        if (bytes >= GB) return $"{bytes / (double)GB:0.##} GB";
        if (bytes >= MB) return $"{bytes / (double)MB:0.##} MB";
        if (bytes >= KB) return $"{bytes / (double)KB:0.##} KB";
        return bytes == 0 ? "0 KB" : "<1 KB";
    }

    private static string BuildErrorSummary(string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage))
            return "";

        var lines = errorMessage
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
            return "";

        var summary = new List<string> { lines[0] };

        var currentItem = lines.FirstOrDefault(line => line.StartsWith("Current item:", StringComparison.Ordinal));
        if (!string.IsNullOrWhiteSpace(currentItem))
            summary.Add(currentItem);

        var progress = lines.FirstOrDefault(line => line.StartsWith("Progress:", StringComparison.Ordinal));
        if (!string.IsNullOrWhiteSpace(progress))
            summary.Add(progress);

        var reason = lines.LastOrDefault(line => line.Contains("Exception:", StringComparison.Ordinal));
        if (!string.IsNullOrWhiteSpace(reason))
        {
            var separator = reason.IndexOf(": ", StringComparison.Ordinal);
            if (separator >= 0 && separator + 2 < reason.Length)
                summary.Add($"Reason: {reason[(separator + 2)..]}");
            else
                summary.Add(reason);
        }
        else if (lines.Length > 1)
        {
            summary.Add($"Reason: {lines[1]}");
        }

        return string.Join(Environment.NewLine, summary);
    }

    private async Task<WizardTaskDto> WaitForTaskAsync(
        WizardTaskDto task,
        string fallbackStage,
        long sessionId,
        CancellationToken ct)
    {
        AddActiveTask(task.TaskId);
        try
        {
            UpdateFromTaskForSession(task, fallbackStage, sessionId);

            while (task.Status is "Queued" or "Running" or "Cancelling")
            {
                await Task.Delay(TimeSpan.FromMilliseconds(300), ct);
                task = await _client.GetWizardTaskAsync(task.TaskId, ct)
                    ?? throw new InvalidOperationException($"Wizard task '{task.TaskId}' was not found.");
                ct.ThrowIfCancellationRequested();
                UpdateFromTaskForSession(task, fallbackStage, sessionId);
            }

            return task.Status switch
            {
                "Succeeded" => task,
                "Cancelled" => throw new OperationCanceledException($"Wizard task '{task.TaskId}' was cancelled."),
                "Failed" => throw new InvalidOperationException(task.ErrorMessage ?? $"Wizard task '{task.TaskId}' failed."),
                _ => throw new InvalidOperationException($"Wizard task '{task.TaskId}' ended in unexpected state '{task.Status}'.")
            };
        }
        finally
        {
            RemoveActiveTask(task.TaskId);
        }
    }

    private void AddActiveTask(string taskId)
    {
        lock (_activeTaskGate)
            _activeTaskIds.Add(taskId);
        OnPropertyChanged(nameof(CanCancel));
        CancelCommand.NotifyCanExecuteChanged();
    }

    private void RemoveActiveTask(string taskId)
    {
        lock (_activeTaskGate)
            _activeTaskIds.Remove(taskId);
        OnPropertyChanged(nameof(CanCancel));
        CancelCommand.NotifyCanExecuteChanged();
    }

    private void ClearActiveTasks()
    {
        lock (_activeTaskGate)
            _activeTaskIds.Clear();
        OnPropertyChanged(nameof(CanCancel));
        CancelCommand.NotifyCanExecuteChanged();
    }

    private void UpdateFromTask(WizardTaskDto task, string fallbackStage)
    {
        UpdateFromTaskForSession(task, fallbackStage, _runPreparationSessionId);
    }

    private void UpdateFromTaskForSession(WizardTaskDto task, string fallbackStage, long sessionId)
    {
        lock (_progressUpdateGate)
        {
            if (!IsCurrentRunPreparationSession(sessionId))
                return;

            UpdateFromTaskCore(task, fallbackStage);
        }
    }

    private void UpdateFromTaskCore(WizardTaskDto task, string fallbackStage)
    {
        var now = DateTimeOffset.UtcNow;
        var progress = task.Progress;
        var stage = string.IsNullOrWhiteSpace(progress.Stage) ||
            string.Equals(progress.Stage, "Scanning...", StringComparison.OrdinalIgnoreCase)
                ? fallbackStage
                : progress.Stage;
        var startedAt = task.StartedAt ?? task.CreatedAt;
        var isActiveTask = task.Status is "Queued" or "Running" or "Cancelling";
        var forceRender = !isActiveTask;
        var hasVisibleProgress = progress.FilesProcessed > 0 || progress.BytesProcessed > 0 || progress.ErrorCount > 0;
        var rollingBytesPerSecond = RecordProgressSample(progress, startedAt, now);
        if (ShouldRender(ref _lastProgressRenderAt, now, ProgressRenderInterval, forceRender))
        {
            if (hasVisibleProgress && !CanShowProgressFrame(progress, task.RunPreparationProgress))
            {
                if (!HasShownLiveProgressDetails && IsEarlyRunPreparationStage(stage))
                    PreserveEarlyPreparationStartup();
                else if (!ShowLiveProgressDetails)
                    ResetDeterminateProgressTarget();
            }
            else if (!HasShownLiveProgressDetails &&
                     LiveProgressValue <= 0 &&
                     !ShowLiveProgressDetails &&
                     hasVisibleProgress &&
                     progress.TotalBytesExpected is > 0)
            {
                ResetDeterminateProgressTarget();
            }
            else
            {
                UpdateLiveProgress(progress, isActiveTask, rollingBytesPerSecond, now);
            }
        }

        var etaText = BuildPreparationEtaText(
            progress,
            task.PreparationSnapshot,
            rollingBytesPerSecond,
            now);
        var preparationDisplaySignature = BuildPreparationDisplaySignature(task);
        var preparationDisplayChanged = !string.Equals(
            _lastPreparationDisplaySignature,
            preparationDisplaySignature,
            StringComparison.Ordinal);
        var forceTextRender =
            forceRender ||
            preparationDisplayChanged ||
            (hasVisibleProgress && !IsLiveReadStatus(StatusMessage));
        if (!ShouldRender(ref _lastTextRenderAt, now, TextRenderInterval, forceTextRender))
            return;

        ShowPreparationWorkloadGrowthHint = isActiveTask && !HasKnownPreparationWorkload(progress);

        if (progress.FilesProcessed > 0 || progress.BytesProcessed > 0 || progress.ErrorCount > 0)
        {
            if (!CanShowProgressFrame(progress, task.RunPreparationProgress))
            {
                if (HasShownLiveProgressDetails)
                    return;

                if (IsEarlyRunPreparationStage(stage))
                {
                    PreserveEarlyPreparationStartup();
                    return;
                }

                ResetDeterminateProgressTarget();
                ActivitySummaryText = null;
                CurrentItemText = null;
                CurrentItemProgressText = null;
                StatusMessage = stage;
                return;
            }

            UpdateLiveProgress(progress, isActiveTask, rollingBytesPerSecond, now);
            ActivitySummaryText = BuildActivitySummary(
                    progress,
                    task.PreparationSnapshot,
                    isActiveTask,
                    rollingBytesPerSecond) ??
                "Preparation speed: measuring recent average...";
            CurrentItemText = null;
            CurrentItemProgressText = null;
            var endpointStatusText = BuildEndpointPreparationStatus(task.PreparationSnapshot);
            var statusLines = BuildPreparationWorkStatusLines(progress, task.RunPreparationProgress).ToList();
            if (task.RunPreparationProgress is null &&
                BuildDiscoveredTotalStatusLine(progress) is { } discoveredTotalStatus)
            {
                statusLines.Add(discoveredTotalStatus);
            }

            statusLines.Add($"Errors: {progress.ErrorCount:N0}");
            if (endpointStatusText is not null)
            {
                statusLines.Add(endpointStatusText);
                if (HasCalculatedEta(etaText))
                    statusLines.Add(BuildEtaStatusLine(etaText));
            }
            else
            {
                if (etaText is not null)
                    statusLines.Add(BuildEtaStatusLine(etaText));
            }
            StatusMessage = string.Join(Environment.NewLine, statusLines);
            _lastPreparationDisplaySignature = preparationDisplaySignature;
            SetHasShownLiveProgressDetails(true);
        }
        else
        {
            if (HasShownLiveProgressDetails && isActiveTask)
                return;

            ActivitySummaryText = BuildActivitySummary(
                    progress,
                    task.PreparationSnapshot,
                    isActiveTask,
                    rollingBytesPerSecond) ??
                (IsEarlyRunPreparationStage(stage) ? StartupActivityText : null);
            CurrentItemText = null;
            CurrentItemProgressText = null;
            StatusMessage = BuildEndpointDiscoveryStatus(task.PreparationSnapshot) ??
                (IsEarlyRunPreparationStage(stage) ? StartupStatusText : stage);
            _lastPreparationDisplaySignature = preparationDisplaySignature;
        }
    }

    private static string BuildPreparationDisplaySignature(WizardTaskDto task)
    {
        var progress = task.Progress;
        var preparation = task.RunPreparationProgress;
        var snapshot = task.PreparationSnapshot;
        var endpointSignature = snapshot?.Endpoints is { Count: > 0 } endpoints
            ? string.Join(";", endpoints.Select(endpoint => string.Join(
                ":",
                endpoint.EndpointId,
                endpoint.Side,
                endpoint.Status,
                endpoint.MetadataFilesScanned,
                endpoint.MetadataBytesScanned,
                endpoint.MetadataFilesExpected,
                endpoint.MetadataBytesExpected,
                endpoint.ContentFilesHashed,
                endpoint.ContentBytesHashed,
                endpoint.ContentBytesExpected)))
            : "";

        return string.Join(
            "|",
            task.Status,
            progress.Stage,
            progress.FilesProcessed,
            progress.ErrorCount,
            progress.BytesProcessed,
            progress.TotalFilesExpected,
            progress.TotalBytesExpected,
            preparation?.MetadataFilesScanned,
            preparation?.MetadataBytesScanned,
            preparation?.MetadataFilesExpected,
            preparation?.MetadataBytesExpected,
            preparation?.ContentFilesHashed,
            preparation?.ContentBytesHashed,
            preparation?.ContentBytesExpected,
            snapshot?.Status,
            snapshot?.PlansPrepared,
            snapshot?.MetadataFilesScanned,
            snapshot?.MetadataBytesScanned,
            snapshot?.MetadataFilesExpected,
            snapshot?.MetadataBytesExpected,
            snapshot?.ContentFilesHashed,
            snapshot?.ContentBytesHashed,
            snapshot?.ContentBytesExpected,
            endpointSignature);
    }

    private string? BuildActivitySummary(
        WizardTaskProgressDto progress,
        RunPreparationSnapshotDto? preparationSnapshot,
        bool isActiveTask,
        double? rollingBytesPerSecond)
    {
        if (isActiveTask &&
            HasCompletedDiscoveredPreparationBytes(progress) &&
            HasCompletedEndpointPreparation(preparationSnapshot))
        {
            return "Endpoint preparation complete. Building plan...";
        }

        var speedText = BuildSpeedText(rollingBytesPerSecond);
        return string.IsNullOrWhiteSpace(speedText) ? null : speedText;
    }

    private static IEnumerable<string> BuildPreparationWorkStatusLines(
        WizardTaskProgressDto progress,
        RunPreparationProgressDto? preparation)
    {
        if (preparation is null)
        {
            yield return BuildMetadataStatusLine(progress.BytesProcessed, progress.TotalBytesExpected);
            yield break;
        }

        var hasMetadataWork =
            preparation.MetadataFilesScanned > 0 ||
            preparation.MetadataBytesScanned > 0 ||
            preparation.MetadataFilesExpected is > 0 ||
            preparation.MetadataBytesExpected is > 0;
        var hasContentWork =
            preparation.ContentFilesHashed > 0 ||
            preparation.ContentBytesHashed > 0 ||
            preparation.ContentBytesExpected is > 0;

        if (hasMetadataWork)
        {
            yield return BuildMetadataStatusLine(
                preparation.MetadataBytesScanned,
                preparation.MetadataBytesExpected);
        }

        if (hasContentWork)
        {
            yield return BuildContentHashStatusLine(
                preparation.ContentBytesHashed,
                preparation.ContentBytesExpected);
        }

        if (!hasMetadataWork && !hasContentWork)
            yield return BuildMetadataStatusLine(progress.BytesProcessed, progress.TotalBytesExpected);
    }

    private static string BuildMetadataStatusLine(long bytesScanned, long? bytesExpected)
    {
        if (bytesExpected is > 0)
        {
            var label = bytesScanned >= bytesExpected.Value ? "Scanned metadata" : "Scanning metadata";
            return $"{label}: {FormatBytes(bytesScanned)} of {FormatBytes(bytesExpected.Value)} represented";
        }

        return bytesScanned > 0
            ? $"Scanning metadata: {FormatBytes(bytesScanned)} represented"
            : "Scanning metadata: discovering totals";
    }

    private static string BuildContentHashStatusLine(long bytesHashed, long? bytesExpected)
    {
        if (bytesExpected is > 0)
        {
            var label = bytesHashed >= bytesExpected.Value ? "Hashed content" : "Hashing content";
            return $"{label}: {FormatBytes(bytesHashed)} of {FormatBytes(bytesExpected.Value)}";
        }

        return bytesHashed > 0
            ? $"Hashing content: {FormatBytes(bytesHashed)}"
            : "Hashing content: estimating total";
    }

    private static string? BuildDiscoveredTotalStatusLine(WizardTaskProgressDto progress)
    {
        var hasFiles = progress.TotalFilesExpected is > 0;
        var hasBytes = progress.TotalBytesExpected is > 0;
        if (!hasFiles && !hasBytes)
            return null;

        if (hasFiles && hasBytes)
        {
            return $"Found: {FormatCount(progress.TotalFilesExpected!.Value, "file", "files")}, " +
                   $"{FormatBytes(progress.TotalBytesExpected!.Value)} total";
        }

        return hasFiles
            ? $"Found: {FormatCount(progress.TotalFilesExpected!.Value, "file", "files")}"
            : $"Found: {FormatBytes(progress.TotalBytesExpected!.Value)} total";
    }

    private static string? BuildEndpointDiscoveryStatus(RunPreparationSnapshotDto? snapshot)
    {
        if (snapshot is null ||
            !string.Equals(snapshot.Status, "Running", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var statusLines = new List<string> { "Discovering endpoint file totals..." };
        if (BuildEndpointPreparationStatus(snapshot) is { } endpointStatus)
            statusLines.Add(endpointStatus);
        return string.Join(Environment.NewLine, statusLines);
    }

    private string? BuildSpeedText(double? bytesPerSecond)
    {
        if (bytesPerSecond is null or <= 0)
            return null;

        var windowText = _lastRollingAverageWindowSeconds is >= 60
            ? "1-minute average"
            : _lastRollingAverageWindowSeconds is { } seconds
                ? $"{seconds}-sec average"
                : "recent average";
        return $"Preparation speed: {FormatBytes((long)bytesPerSecond.Value)}/s {windowText}";
    }

    private static bool HasKnownPreparationWorkload(WizardTaskProgressDto progress) =>
        progress.TotalFilesExpected is > 0 || progress.TotalBytesExpected is > 0;

    private static bool CanShowProgressFrame(
        WizardTaskProgressDto progress,
        RunPreparationProgressDto? preparation)
    {
        if (preparation is not null && HasDisplayablePreparationProgress(preparation))
            return true;

        return CanShowProgressFrame(progress);
    }

    private static bool HasDisplayablePreparationProgress(RunPreparationProgressDto preparation) =>
        preparation.MetadataFilesScanned > 0 ||
        preparation.MetadataBytesScanned > 0 ||
        preparation.MetadataFilesExpected is > 0 ||
        preparation.MetadataBytesExpected is > 0 ||
        preparation.ContentFilesHashed > 0 ||
        preparation.ContentBytesHashed > 0 ||
        preparation.ContentBytesExpected is > 0;

    private static bool CanShowProgressFrame(WizardTaskProgressDto progress) =>
        progress.TotalBytesExpected is not > 0 ||
        progress.BytesProcessed <= 0 ||
        progress.ErrorCount > 0 ||
        progress.CurrentItemTotalBytes is > 0 ||
        progress.CurrentItemBytesProcessed <= 0 && progress.FilesProcessed > 0;

    private string? BuildPreparationEtaText(
        WizardTaskProgressDto progress,
        RunPreparationSnapshotDto? snapshot,
        double? aggregateBytesPerSecond,
        DateTimeOffset now)
    {
        if (snapshot is not null &&
            string.Equals(snapshot.Status, "Running", StringComparison.OrdinalIgnoreCase))
        {
            var laneEtaText = BuildPreparationLaneEtaText(snapshot, now);
            if (!string.IsNullOrWhiteSpace(laneEtaText))
                return laneEtaText;

            if (HasActivePreparationLaneWork(snapshot))
                return "ETA for discovered preparation work: estimating";
        }

        return BuildEtaText(progress, progress.BytesProcessed, aggregateBytesPerSecond);
    }

    private string? BuildPreparationLaneEtaText(RunPreparationSnapshotDto snapshot, DateTimeOffset now)
    {
        var lanes = RecordPreparationLaneSamples(snapshot, now);
        var laneSeconds = lanes
            .Where(lane => lane.IsActive && lane.TotalUnits > lane.UnitsProcessed)
            .Select(lane =>
            {
                var remainingUnits = lane.TotalUnits - lane.UnitsProcessed;
                return _lastPreparationLaneUnitsPerSecond.TryGetValue(lane.Key, out var unitsPerSecond) &&
                       unitsPerSecond > 0
                    ? remainingUnits / unitsPerSecond
                    : (double?)null;
            })
            .Where(seconds => seconds is > 0)
            .Select(seconds => seconds!.Value)
            .ToArray();

        if (laneSeconds.Length == 0)
            return null;

        return $"ETA for discovered preparation work: about {FormatDuration(TimeSpan.FromSeconds(laneSeconds.Max()))}";
    }

    private PreparationLaneWork[] RecordPreparationLaneSamples(RunPreparationSnapshotDto snapshot, DateTimeOffset now)
    {
        var lanes = EnumeratePreparationLaneWork(snapshot).ToArray();
        var activeKeys = new HashSet<string>(lanes.Select(lane => lane.Key), StringComparer.Ordinal);
        foreach (var lane in lanes)
            RecordPreparationLaneSample(lane.Key, lane.UnitsProcessed, now);

        foreach (var staleKey in _preparationLaneProgressSamples.Keys
                     .Where(key => !activeKeys.Contains(key))
                     .ToArray())
        {
            _preparationLaneProgressSamples.Remove(staleKey);
            _lastPreparationLaneUnitsPerSecond.Remove(staleKey);
        }

        return lanes;
    }

    private double? RecordPreparationLaneSample(string laneKey, long unitsProcessed, DateTimeOffset now)
    {
        if (unitsProcessed < 0)
            unitsProcessed = 0;

        if (!_preparationLaneProgressSamples.TryGetValue(laneKey, out var samples))
        {
            samples = new Queue<ProgressSample>();
            _preparationLaneProgressSamples[laneKey] = samples;
        }

        var resetSamples = samples.Count > 0 &&
            (now < samples.Last().RecordedAt ||
             unitsProcessed < samples.Last().UnitsProcessed);
        if (resetSamples)
        {
            samples.Clear();
            _lastPreparationLaneUnitsPerSecond.Remove(laneKey);
        }

        if (samples.Count == 0 ||
            unitsProcessed >= samples.Last().UnitsProcessed)
        {
            samples.Enqueue(new ProgressSample(now, unitsProcessed));
        }
        else
        {
            samples.Clear();
            _lastPreparationLaneUnitsPerSecond.Remove(laneKey);
            samples.Enqueue(new ProgressSample(now, unitsProcessed));
        }

        while (samples.Count > 1 &&
               (now - samples.Peek().RecordedAt).TotalSeconds > SpeedSampleRetentionSeconds)
        {
            samples.Dequeue();
        }

        if (samples.Count < 2)
            return _lastPreparationLaneUnitsPerSecond.GetValueOrDefault(laneKey);

        var first = samples.Peek();
        var last = samples.Last();
        var observedWindowSeconds = Math.Max(0, (last.RecordedAt - first.RecordedAt).TotalSeconds);
        if (observedWindowSeconds < MinimumRollingSpeedWindowSeconds)
            return _lastPreparationLaneUnitsPerSecond.GetValueOrDefault(laneKey);

        var sampleUnits = last.UnitsProcessed - first.UnitsProcessed;
        if (sampleUnits <= 0)
            return _lastPreparationLaneUnitsPerSecond.GetValueOrDefault(laneKey);

        var unitsPerSecond = sampleUnits / observedWindowSeconds;
        _lastPreparationLaneUnitsPerSecond[laneKey] = unitsPerSecond;
        return unitsPerSecond;
    }

    private static bool HasActivePreparationLaneWork(RunPreparationSnapshotDto snapshot) =>
        EnumeratePreparationLaneWork(snapshot)
            .Any(lane => lane.IsActive && lane.TotalUnits > lane.UnitsProcessed);

    private static IEnumerable<PreparationLaneWork> EnumeratePreparationLaneWork(RunPreparationSnapshotDto snapshot)
    {
        if (snapshot.Endpoints is not { Count: > 0 } endpoints)
            yield break;

        foreach (var endpoint in endpoints)
        {
            var isActive =
                string.Equals(endpoint.Status, "Running", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(endpoint.Status, "Queued", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(endpoint.Status, "Cancelling", StringComparison.OrdinalIgnoreCase);
            var lanePrefix = $"{endpoint.EndpointId}:{endpoint.Side}";

            if (endpoint.MetadataFilesExpected is > 0)
            {
                yield return new PreparationLaneWork(
                    $"{lanePrefix}:metadata-files",
                    Math.Min(endpoint.MetadataFilesExpected.Value, Math.Max(0, endpoint.MetadataFilesScanned)),
                    endpoint.MetadataFilesExpected.Value,
                    isActive);
            }
            else if (endpoint.MetadataBytesExpected is > 0)
            {
                yield return new PreparationLaneWork(
                    $"{lanePrefix}:metadata-bytes",
                    Math.Min(endpoint.MetadataBytesExpected.Value, Math.Max(0, endpoint.MetadataBytesScanned)),
                    endpoint.MetadataBytesExpected.Value,
                    isActive);
            }

            if (endpoint.ContentBytesExpected is > 0)
            {
                yield return new PreparationLaneWork(
                    $"{lanePrefix}:content-bytes",
                    Math.Min(endpoint.ContentBytesExpected.Value, Math.Max(0, endpoint.ContentBytesHashed)),
                    endpoint.ContentBytesExpected.Value,
                    isActive);
            }
        }
    }

    private static string? BuildEtaText(
        WizardTaskProgressDto progress,
        long liveBytesProcessed,
        double? bytesPerSecond)
    {
        var adjustedBytes = CalculateAdjustedKnownTotalBytes(progress);
        if (adjustedBytes.TotalBytes is { } completeTotalBytes &&
            liveBytesProcessed >= completeTotalBytes)
        {
            return null;
        }

        if (liveBytesProcessed <= 0 ||
            adjustedBytes.TotalBytes is not { } totalBytes ||
            bytesPerSecond is null or <= 0)
        {
            return adjustedBytes.TotalBytes is > 0 ? "ETA for discovered preparation work: estimating" : null;
        }

        var secondsRemaining = (totalBytes - liveBytesProcessed) / bytesPerSecond.Value;
        return $"ETA for discovered preparation work: about {FormatDuration(TimeSpan.FromSeconds(secondsRemaining))}";
    }

    private static string BuildEtaStatusLine(string? etaText)
    {
        const string aboutPrefix = "ETA for discovered preparation work: about ";
        const string estimatingText = "ETA for discovered preparation work: estimating";

        if (string.Equals(etaText, estimatingText, StringComparison.Ordinal))
            return "ETA: estimating";

        return string.IsNullOrWhiteSpace(etaText) ||
               !etaText.StartsWith(aboutPrefix, StringComparison.Ordinal)
            ? "ETA: estimating"
            : $"ETA: ~{etaText[aboutPrefix.Length..]}";
    }

    private static bool HasCalculatedEta(string? etaText) =>
        etaText?.StartsWith("ETA for discovered preparation work: about ", StringComparison.Ordinal) == true;

    private static bool HasCompletedDiscoveredPreparationBytes(WizardTaskProgressDto progress) =>
        progress.TotalBytesExpected is > 0 &&
        progress.BytesProcessed >= progress.TotalBytesExpected.Value;

    private static bool IsEarlyRunPreparationStage(string? stage) =>
        string.Equals(stage, "Preparing run...", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(stage, "Queued preparation.", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(stage, "Loading job definition...", StringComparison.OrdinalIgnoreCase);

    private static string? BuildEndpointPreparationStatus(RunPreparationSnapshotDto? snapshot)
    {
        if (snapshot is null ||
            !string.Equals(snapshot.Status, "Running", StringComparison.OrdinalIgnoreCase) ||
            snapshot.Endpoints is not { Count: > 0 } endpoints)
        {
            return null;
        }

        var endpointLines = endpoints
            .Select(BuildEndpointPreparationStatusLine)
            .Where(line => line is not null)
            .Cast<string>()
            .ToArray();

        return endpointLines.Length == 0
            ? null
            : string.Join(Environment.NewLine, ["Endpoints:", .. endpointLines]);
    }

    private static string? BuildEndpointPreparationStatusLine(RunPreparationEndpointSnapshotDto endpoint)
    {
        var endpointName = $"{endpoint.EndpointId} ({endpoint.Side})";
        var hasMetadataFileTotal =
            endpoint.MetadataFilesExpected is > 0 ||
            string.Equals(endpoint.Status, "Succeeded", StringComparison.OrdinalIgnoreCase);
        var metadataFiles = endpoint.MetadataFilesExpected ?? endpoint.MetadataFilesScanned;
        if (metadataFiles <= 0 && endpoint.FilesDiscovered > 0)
            metadataFiles = endpoint.FilesDiscovered;

        var metadataBytes = endpoint.MetadataBytesExpected ?? endpoint.MetadataBytesScanned;
        if (metadataBytes <= 0 && endpoint.BytesDiscovered is > 0)
            metadataBytes = endpoint.BytesDiscovered.Value;
        if (metadataBytes <= 0 &&
            endpoint.MetadataBytesScanned <= 0 &&
            endpoint.BytesDiscovered is null &&
            endpoint.BytesHashed > 0 &&
            endpoint.ContentBytesHashed <= 0)
        {
            metadataBytes = endpoint.BytesHashed;
        }

        var hasContentWork = endpoint.ContentBytesHashed > 0 || endpoint.ContentBytesExpected is > 0;
        if (string.Equals(endpoint.Status, "Queued", StringComparison.OrdinalIgnoreCase) &&
            metadataFiles == 0 &&
            metadataBytes == 0 &&
            !hasContentWork)
        {
            return $"- {endpointName}: waiting";
        }

        if (!string.Equals(endpoint.Status, "Running", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(endpoint.Status, "Succeeded", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var activityText = BuildEndpointPreparationActivityText(endpoint, metadataFiles, metadataBytes);
        if (metadataFiles <= 0 && metadataBytes <= 0)
            return $"- {endpointName}: discovering metadata totals; {activityText}";

        var details = new List<string>();
        if (metadataFiles > 0)
        {
            var fileText = FormatCount(metadataFiles, "file", "files");
            details.Add(hasMetadataFileTotal ? fileText : $"{fileText} scanned so far");
        }
        if (metadataBytes > 0)
            details.Add($"{FormatBytes(metadataBytes)} represented");

        return details.Count == 0
            ? $"- {endpointName}: discovering metadata totals; {activityText}"
            : $"- {endpointName}: {string.Join(", ", details)}; {activityText}";
    }

    private static string BuildEndpointPreparationActivityText(
        RunPreparationEndpointSnapshotDto endpoint,
        long metadataFiles,
        long metadataBytes)
    {
        if (endpoint.ContentBytesExpected is > 0)
        {
            var label = endpoint.ContentBytesHashed >= endpoint.ContentBytesExpected.Value
                ? "hashed content"
                : "hashing content";
            return $"{label} {FormatBytes(endpoint.ContentBytesHashed)} of {FormatBytes(endpoint.ContentBytesExpected.Value)}";
        }

        if (endpoint.ContentBytesHashed > 0)
            return $"hashing content {FormatBytes(endpoint.ContentBytesHashed)}";

        var hasExplicitMetadataExpected =
            endpoint.MetadataFilesExpected is > 0 ||
            endpoint.MetadataBytesExpected is > 0;
        var metadataScanned =
            string.Equals(endpoint.Status, "Succeeded", StringComparison.OrdinalIgnoreCase) ||
            endpoint.MetadataFilesExpected is > 0 && endpoint.MetadataFilesScanned >= endpoint.MetadataFilesExpected.Value ||
            endpoint.MetadataBytesExpected is > 0 && endpoint.MetadataBytesScanned >= endpoint.MetadataBytesExpected.Value;

        return metadataScanned ? "metadata scanned" : "scanning metadata";
    }

    private static bool HasCompletedEndpointPreparation(RunPreparationSnapshotDto? snapshot)
    {
        if (snapshot is null)
            return true;

        if (!string.Equals(snapshot.Status, "Running", StringComparison.OrdinalIgnoreCase))
            return true;

        return snapshot.Endpoints is { Count: > 0 } endpoints &&
               endpoints.All(endpoint =>
                   string.Equals(endpoint.Status, "Succeeded", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(endpoint.Status, "Failed", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(endpoint.Status, "Rejected", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(endpoint.Status, "Cancelled", StringComparison.OrdinalIgnoreCase));
    }

    private double? RecordProgressSample(
        WizardTaskProgressDto progress,
        DateTimeOffset startedAt,
        DateTimeOffset now)
    {
        if (progress.BytesProcessed <= 0)
            return _lastRollingBytesPerSecond;

        var resetSamples = _progressSamples.Count > 0 &&
            (now < _progressSamples.Last().RecordedAt ||
            progress.BytesProcessed < _progressSamples.Last().UnitsProcessed);
        if (resetSamples)
        {
            _progressSamples.Clear();
            _lastRollingBytesPerSecond = null;
            _lastRollingAverageWindowSeconds = null;
            _lastRollingSpeedCalculatedAt = null;
        }

        if (_progressSamples.Count == 0 ||
            progress.BytesProcessed >= _progressSamples.Last().UnitsProcessed)
        {
            _progressSamples.Enqueue(new ProgressSample(now, progress.BytesProcessed));
        }
        else
        {
            _progressSamples.Clear();
            _lastRollingBytesPerSecond = null;
            _lastRollingAverageWindowSeconds = null;
            _lastRollingSpeedCalculatedAt = null;
            _progressSamples.Enqueue(new ProgressSample(now, progress.BytesProcessed));
        }

        while (_progressSamples.Count > 1 &&
               (now - _progressSamples.Peek().RecordedAt).TotalSeconds > SpeedSampleRetentionSeconds)
        {
            _progressSamples.Dequeue();
        }

        if (_progressSamples.Count < 2)
            return _lastRollingBytesPerSecond;

        var last = _progressSamples.Last();
        var observedWindowSeconds = Math.Max(0, (last.RecordedAt - _progressSamples.Peek().RecordedAt).TotalSeconds);
        if (observedWindowSeconds < MinimumRollingSpeedWindowSeconds)
            return _lastRollingBytesPerSecond;

        if (_lastRollingSpeedCalculatedAt is { } calculatedAt &&
            (now - calculatedAt).TotalSeconds < RollingSpeedRecalculationSeconds)
        {
            return _lastRollingBytesPerSecond;
        }

        var targetWindowSeconds = Math.Min(
            MaximumRollingSpeedWindowSeconds,
            Math.Max(
                MinimumRollingSpeedWindowSeconds,
                Math.Floor(observedWindowSeconds / RollingSpeedRecalculationSeconds) * RollingSpeedRecalculationSeconds));
        ProgressSample? reference = null;
        foreach (var sample in _progressSamples.Reverse())
        {
            if ((last.RecordedAt - sample.RecordedAt).TotalSeconds >= targetWindowSeconds)
            {
                reference = sample;
                break;
            }
        }

        if (reference is not { } first)
            return _lastRollingBytesPerSecond;

        var sampleSeconds = (last.RecordedAt - first.RecordedAt).TotalSeconds;
        var sampleBytes = last.UnitsProcessed - first.UnitsProcessed;
        if (sampleBytes <= 0)
            return _lastRollingBytesPerSecond;

        _lastRollingBytesPerSecond = sampleBytes / sampleSeconds;
        _lastRollingAverageWindowSeconds = (int)Math.Round(Math.Min(MaximumRollingSpeedWindowSeconds, sampleSeconds));
        _lastRollingSpeedCalculatedAt = now;
        return _lastRollingBytesPerSecond;
    }

    private void UpdateLiveProgress(
        WizardTaskProgressDto progress,
        bool isActiveTask,
        double? rollingBytesPerSecond,
        DateTimeOffset now)
    {
        if (progress.TotalBytesExpected is not > 0)
        {
            LiveProgressValue = 0;
            IsLiveProgressIndeterminate = isActiveTask && ShowLiveProgress;
            if (IsLiveProgressIndeterminate)
                _indeterminateProgressStartedAt ??= now;
            return;
        }

        var totalBytes = CalculateProgressTotalBytes(progress);
        if (isActiveTask &&
            !HasShownLiveProgressDetails &&
            rollingBytesPerSecond is null)
        {
            LiveProgressValue = 0;
            IsLiveProgressIndeterminate = true;
            _indeterminateProgressStartedAt ??= now;
            return;
        }

        if (isActiveTask &&
            rollingBytesPerSecond is null &&
            _indeterminateProgressStartedAt is { } startedAt &&
            now - startedAt < MinimumIndeterminateProgressDuration)
        {
            LiveProgressValue = 0;
            IsLiveProgressIndeterminate = true;
            return;
        }

        _indeterminateProgressStartedAt = null;
        var value = progress.BytesProcessed <= 0
            ? 0
            : progress.BytesProcessed / (double)totalBytes * 100;
        if (isActiveTask && value >= 100)
            value = 99;

        var clampedValue = Math.Clamp(value, 0, 100);
        var totalExpandedWithForwardProgress =
            _lastLiveProgressTotalBytes is { } lastTotalBytes &&
            _lastLiveProgressBytesProcessed is { } lastBytesProcessed &&
            totalBytes > lastTotalBytes &&
            progress.BytesProcessed >= lastBytesProcessed;
        if (HasShownLiveProgressDetails && clampedValue < LiveProgressValue && !totalExpandedWithForwardProgress)
            clampedValue = LiveProgressValue;

        LiveProgressValue = clampedValue;
        IsLiveProgressIndeterminate = false;
        _lastLiveProgressBytesProcessed = progress.BytesProcessed;
        _lastLiveProgressTotalBytes = totalBytes;
    }

    private void ResetDeterminateProgressTarget()
    {
        _indeterminateProgressStartedAt = null;
        _lastLiveProgressBytesProcessed = null;
        _lastLiveProgressTotalBytes = null;
        LiveProgressValue = 0;
        IsLiveProgressIndeterminate = false;
    }

    private void PreserveEarlyPreparationStartup()
    {
        _indeterminateProgressStartedAt ??= DateTimeOffset.UtcNow;
        LiveProgressValue = 0;
        IsLiveProgressIndeterminate = true;
        ShowPreparationWorkloadGrowthHint = true;
        ActivitySummaryText = StartupActivityText;
        CurrentItemText = null;
        CurrentItemProgressText = null;
        StatusMessage = StartupStatusText;
    }

    private static long CalculateProgressTotalBytes(WizardTaskProgressDto progress)
    {
        var totalBytes = progress.TotalBytesExpected!.Value;
        if (progress.CurrentItemTotalBytes is not { } currentItemTotalBytes ||
            currentItemTotalBytes <= 0)
        {
            return totalBytes;
        }

        var completedBeforeCurrentItem = Math.Max(
            0,
            progress.BytesProcessed - progress.CurrentItemBytesProcessed);
        var observedLowerBound = completedBeforeCurrentItem + currentItemTotalBytes;
        return Math.Max(totalBytes, observedLowerBound);
    }

    private void ResetLiveProgress()
    {
        _progressSamples.Clear();
        _preparationLaneProgressSamples.Clear();
        _lastPreparationLaneUnitsPerSecond.Clear();
        _lastProgressRenderAt = null;
        _lastTextRenderAt = null;
        _indeterminateProgressStartedAt = null;
        _lastLiveProgressBytesProcessed = null;
        _lastLiveProgressTotalBytes = null;
        _lastRollingBytesPerSecond = null;
        _lastRollingAverageWindowSeconds = null;
        _lastRollingSpeedCalculatedAt = null;
        _lastPreparationDisplaySignature = null;
        LiveProgressValue = 0;
        IsLiveProgressIndeterminate = false;
    }

    private void SetHasShownLiveProgressDetails(bool value)
    {
        if (_hasShownLiveProgressDetails == value)
            return;

        _hasShownLiveProgressDetails = value;
        OnPropertyChanged(nameof(HasShownLiveProgressDetails));
        OnPropertyChanged(nameof(ShowLiveProgressDetails));
    }

    private static bool ShouldRender(
        ref DateTimeOffset? lastRenderAt,
        DateTimeOffset now,
        TimeSpan interval,
        bool force)
    {
        if (force || lastRenderAt is null || now - lastRenderAt.Value >= interval)
        {
            lastRenderAt = now;
            return true;
        }

        return false;
    }

    private static bool IsLiveReadStatus(string? statusMessage) =>
        statusMessage?.StartsWith("Read:", StringComparison.Ordinal) == true ||
        statusMessage?.StartsWith("Scanning metadata:", StringComparison.Ordinal) == true ||
        statusMessage?.StartsWith("Scanned metadata:", StringComparison.Ordinal) == true ||
        statusMessage?.StartsWith("Hashing content:", StringComparison.Ordinal) == true ||
        statusMessage?.StartsWith("Hashed content:", StringComparison.Ordinal) == true;

    private static bool IsLivePreparationStageStatus(string? statusMessage) =>
        statusMessage?.Contains("prepar", StringComparison.OrdinalIgnoreCase) == true ||
        statusMessage?.Contains("hash", StringComparison.OrdinalIgnoreCase) == true ||
        statusMessage?.Contains("scan", StringComparison.OrdinalIgnoreCase) == true;

    private static (long? TotalBytes, bool IsLowerBound) CalculateAdjustedKnownTotalBytes(
        WizardTaskProgressDto progress)
    {
        var totalBytes = progress.TotalBytesExpected is > 0
            ? progress.TotalBytesExpected
            : null;
        var currentItemTotal = progress.CurrentItemTotalBytes is > 0
            ? progress.CurrentItemTotalBytes.Value
            : 0;
        var observedKnownBytes = progress.BytesProcessed + currentItemTotal;

        if (observedKnownBytes <= 0)
            return (totalBytes, false);

        if (totalBytes is null)
            return (observedKnownBytes, progress.CurrentItemTotalBytes is null or <= 0);

        return observedKnownBytes > totalBytes.Value
            ? (observedKnownBytes, true)
            : (totalBytes, false);
    }

    private static string FormatDuration(TimeSpan value)
    {
        if (value.TotalSeconds < 60)
            return $"{Math.Max(1, (int)Math.Ceiling(value.TotalSeconds)):N0} sec";
        if (value.TotalMinutes < 60)
            return $"{Math.Max(1, (int)Math.Ceiling(value.TotalMinutes)):N0} min";

        var hours = (int)Math.Floor(value.TotalHours);
        var minutes = Math.Max(0, (int)Math.Round(value.TotalMinutes - hours * 60));
        return minutes == 0
            ? $"{hours:N0} hr"
            : $"{hours:N0} hr {minutes:N0} min";
    }

    partial void OnStatusMessageChanged(string? value) =>
        NotifyStatusMessageChanged();

    private void NotifyStatusMessageChanged()
    {
        OnPropertyChanged(nameof(DisplayStatusText));
        OnPropertyChanged(nameof(ShowLiveProgressDetails));
    }

    partial void OnErrorMessageChanged(string? value)
    {
        OnPropertyChanged(nameof(HasErrorMessage));
        OnPropertyChanged(nameof(DisplayStatusText));
        OnPropertyChanged(nameof(ErrorSummaryText));
        OnPropertyChanged(nameof(ShowLiveProgress));
        OnPropertyChanged(nameof(ShowLiveProgressDetails));
    }

    partial void OnActivitySummaryTextChanged(string? value) =>
        OnPropertyChanged(nameof(HasActivitySummary));

    partial void OnCurrentItemTextChanged(string? value) =>
        OnPropertyChanged(nameof(HasCurrentItemText));

    partial void OnCurrentItemProgressTextChanged(string? value) =>
        OnPropertyChanged(nameof(HasCurrentItemProgressText));

    public void Reset()
    {
        BeginRunPreparationSession();
        IsRunning = false;
        _currentRunPreparationTaskId = null;
        PlanResult = null;
        PreparationResult = null;
        StatusMessage = null;
        ErrorMessage = null;
        ActivitySummaryText = null;
        CurrentItemText = null;
        CurrentItemProgressText = null;
        ShowPreparationWorkloadGrowthHint = false;
        ResetLiveProgress();
        ClearActiveTasks();
        SetHasShownLiveProgressDetails(false);
        OnPropertyChanged(nameof(HasResult));
        OnPropertyChanged(nameof(HasNoActions));
        OnPropertyChanged(nameof(HasPlannedActions));
        OnPropertyChanged(nameof(PlanStatusText));
        OnPropertyChanged(nameof(PlanGuidanceText));
        OnPropertyChanged(nameof(ShowLiveProgress));
    }

    private long BeginRunPreparationSession() => ++_runPreparationSessionId;

    private bool IsCurrentRunPreparationSession(long sessionId) =>
        sessionId == _runPreparationSessionId;
}

// Maintains plan review state and derives execution and safety information for the wizard.
public partial class PlanReviewStepViewModel : ObservableObject
{
    private IPlanSafetyGuard _safetyGuard = new SuspiciousBatchPlanSafetyGuard();
    public IReadOnlyDictionary<string, string> ReviewedSafetyAssessments { get; private set; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private bool _suspendActionFilterRefresh;
    private readonly Dictionary<string, PlanActionReviewViewModel> _actionsByExecutionKey = new(StringComparer.Ordinal);

    public SyncPlanReviewViewModel Review { get; } = new();

    [ObservableProperty]
    private PlanResultDto? _plan;

    public ObservableCollection<PlanActionReviewViewModel> Actions { get; } = [];
    public ObservableCollection<PlanActionReviewViewModel> FilteredActions { get; } = [];
    public ObservableCollection<SyncPlanRowViewModel> ReviewRows { get; } = [];

    [ObservableProperty]
    private string? _filterText;

    [ObservableProperty]
    private string? _typeFilter;

    [ObservableProperty]
    private string? _approvalFilter;

    [ObservableProperty]
    private string? _reasonFilter;

    [ObservableProperty]
    private string? _safetyWarningText;

    [ObservableProperty]
    private string? _preparationWarningText;

    [ObservableProperty]
    private string? _executionBlockText;

    [ObservableProperty]
    private bool _isCheckingExecutionSafety;

    private int _approvalRevision;

    [ObservableProperty]
    private SyncPlanRowViewModel? _selectedReviewRow;

    [ObservableProperty]
    private SyncPlanRowViewModel? _viewportReviewRow;

    [ObservableProperty]
    private SyncDecisionDetailsViewModel? _selectedDetails;

    [ObservableProperty]
    private bool _isDetailsPaneDismissed;

    private JobExecutionProgressDto? _runExecutionProgress;
    private JobExecutionProgressDto? _displayedRunExecutionProgress;

    [ObservableProperty]
    private bool _isRunExecutionProgressDetailsExpanded = true;

    public IReadOnlyList<PlanActionTypeFilterOption> TypeFilters => Actions.Any(action => action.IsMirrorAction)
        ? PlanReviewFilterOptions.WithMirrorActions
        : PlanReviewFilterOptions.TypeFilters;
    public IReadOnlyList<PlanActionDecisionOption> DecisionFilters { get; } = PlanReviewFilterOptions.DecisionFilters;
    public ObservableCollection<PlanActionReasonFilterOption> ReasonFilters { get; } = [];

    public void ConfigurePlanSafety(PlanSafetyGuardOptions options)
    {
        _safetyGuard = new SuspiciousBatchPlanSafetyGuard(options);
        if (Review.HasPlan)
            RefreshSafetyWarning();
    }

    public void Load(PlanResultDto plan)
    {
        LoadCombined([new SyncPlanReviewSource(0, null, "Folder pair", plan)]);
    }

    public void LoadCombined(IReadOnlyList<SyncPlanReviewSource> sources, bool retainView = false)
    {
        var reason = ReasonFilter;
        Review.Load(sources);
        Plan = Review.Plans.Count == 1 ? Review.Plans[0].Plan : null;
        ClearActions();
        foreach (var action in Review.Actions)
            AddAction(action);
        ReloadReasonFilters();
        if (retainView)
        {
            ReasonFilter = ReasonFilters.Any(filter => filter.Value == reason) ? reason : "All";
        }
        else
        {
            _collapsedTreeFolders.Clear();
            FilterText = null;
            TypeFilter = "All";
            ApprovalFilter = "All";
            ReasonFilter = "All";
        }
        RefreshSafetyWarning();
        PreparationWarningText = null;
        ExecutionBlockText = null;
        IsCheckingExecutionSafety = false;
        UpdateRunExecutionProgress(current: null, displayed: null);
        _approvalRevision = 0;
        ApplyFilters();
        NotifyPlanStatsChanged();
    }

    public void Reset()
    {
        Review.Reset();
        Plan = null;
        ClearActions();
        FilteredActions.Clear();
        ClearReviewRows();
        _collapsedTreeFolders.Clear();
        SelectedReviewRow = null;
        ViewportReviewRow = null;
        SelectedDetails = null;
        FilterText = null;
        TypeFilter = null;
        ApprovalFilter = null;
        ReasonFilter = null;
        SafetyWarningText = null;
        ReviewedSafetyAssessments = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        PreparationWarningText = null;
        ExecutionBlockText = null;
        IsCheckingExecutionSafety = false;
        UpdateRunExecutionProgress(current: null, displayed: null);
        _approvalRevision = 0;
        ReasonFilters.Clear();
        NotifyPlanStatsChanged();
    }

    public bool ApplyExecutionEvent(int planIndex, ActionEventDto ev)
    {
        PlanActionReviewViewModel? action = null;
        if (!string.IsNullOrWhiteSpace(ev.ActionId))
            _actionsByExecutionKey.TryGetValue(BuildExecutionKey(planIndex, ev.ActionId), out action);

        if (action is null)
        {
            action = Actions.FirstOrDefault(a =>
                a.PlanIndex == planIndex &&
                !string.IsNullOrWhiteSpace(ev.RelativePath) &&
                string.Equals(a.RelativePath, ev.RelativePath, StringComparison.OrdinalIgnoreCase));
            if (action is null)
                return false;
        }

        action.ApplyExecutionEvent(ev);
        return true;
    }

    public void ResetExecutionForPlan(int planIndex)
    {
        foreach (var action in Actions.Where(action => action.PlanIndex == planIndex))
            action.ClearExecution();
    }

    public int ReconcileSuccessfulExecutionCompletion()
    {
        var reconciled = 0;
        var now = DateTimeOffset.UtcNow;
        foreach (var action in Actions)
        {
            if (!ShouldReconcileSuccessfulCompletion(action))
                continue;

            var currentState = action.ExecutionState ?? ActionState.Approved;
            action.ApplyExecutionEvent(new ActionEventDto(
                -1,
                action.ActionId,
                now,
                currentState,
                ActionState.Finalized,
                "Run completed successfully; final row state reconciled from orchestrator status.",
                action.RelativePath));
            reconciled++;
        }

        return reconciled;
    }

    public bool HasPlan => Review.HasPlan;
    public bool HasActions => Actions.Count > 0;
    public bool HasNoActions => HasPlan && Actions.Count == 0;
    public bool CanAdvance => HasPlan && !HasExecutionBlock && !IsCheckingExecutionSafety;
    public bool HasSafetyWarning => !string.IsNullOrWhiteSpace(SafetyWarningText);
    public bool HasPreparationWarning => !string.IsNullOrWhiteSpace(PreparationWarningText);
    public bool HasExecutionBlock => !string.IsNullOrWhiteSpace(ExecutionBlockText);
    public JobExecutionProgressDto? RunExecutionProgress => _runExecutionProgress;
    public bool HasRunExecutionProgress => _displayedRunExecutionProgress is not null;
    public double RunExecutionProgressPercent => ExecutionProgressDisplayFormatter.HashProofProgressPercent(_displayedRunExecutionProgress) ?? 0;
    public string RunExecutionProgressText => _displayedRunExecutionProgress is { } progress
        ? ExecutionProgressDisplayFormatter.FormatCompactProgress(progress, isLastReported: RunExecutionProgress is null)
        : "";
    public string RunExecutionCopyProgressText => _displayedRunExecutionProgress is { } progress
        ? ExecutionProgressDisplayFormatter.FormatCompactCopyProgress(progress, isLastReported: RunExecutionProgress is null)
        : "";
    public string RunExecutionVerifyProgressText => _displayedRunExecutionProgress is { } progress
        ? ExecutionProgressDisplayFormatter.FormatCompactVerifyProgress(progress, isLastReported: RunExecutionProgress is null)
        : "";
    public string RunExecutionProgressDetailsGlyph => IsRunExecutionProgressDetailsExpanded ? "v" : ">";
    public int ApprovalRevision => _approvalRevision;
    public string PlanPath => Review.PlanPathDisplay;
    public string ReviewStatusText => !HasPlan
        ? ""
        : HasNoActions
            ? "No changes found."
            : "Review the planned actions before continuing.";
    public string ReviewGuidanceText => !HasPlan
        ? ""
        : HasNoActions && Review.Plans.Any(plan => plan.Plan.SyncMode == nameof(SyncMode.TwoWay))
            ? "Both sides match. Press Run to verify and record the baseline."
        : HasNoActions
            ? "This run is already up to date. There is nothing to change or run."
            : "Choose which actions to include, then press Run to start.";
    public string RunDirectionText => Review.RunDirectionText;
    public PlanApprovalRequestDto? ToApprovalRequest() => Plan is null
        ? null
        : new PlanApprovalRequestDto(
            Plan.PlanPath,
            Plan.SyncMode == nameof(SyncMode.TwoWay) ? [] :
                Actions.Select(a => new PlanActionApprovalDto(a.ActionId, a.Approval)).ToArray(),
            Plan.PlanRevision);

    public IReadOnlyList<PlanApprovalRequestDto> ToApprovalRequests() => Review.HasPlan
        ? Review.ToApprovalRequests()
        : [];

    public PlanResultDto? ToPlanResult() => Plan is null
        ? Review.ToPlanResults().FirstOrDefault()
        : Plan with
        {
            Actions = Actions.Select(a => a.ToDto()).ToArray()
        };

    public IReadOnlyList<PlanResultDto> ToPlanResults() => Review.HasPlan
        ? Review.ToPlanResults()
        : [];

    public string Summary => !HasPlan
        ? ""
        : HasNoActions
            ? "0 actions · no changes found"
            : BuildSummaryText();
    public string SummaryToolTip => !HasPlan
        ? ""
        : HasNoActions
            ? "No included copy data is required because no changes were found."
            : BuildSummaryToolTip();

    public int AllCount => Actions.Count;
    public int CopyNewCount => CountType("CopyNew");
    public int CopyOverwriteCount => CountType("CopyOverwrite");
    public int VerifyCount => CountType("Verify");
    public int FilteredCount => FilteredActions.Count;
    public long FilteredBytes => FilteredActions.Sum(a => a.ExpectedSizeBytes ?? 0);
    public int ProcessCount => FilteredActions.Count(a => string.Equals(a.Approval, "Process", StringComparison.OrdinalIgnoreCase));
    public int IgnoreCount => FilteredActions.Count(a => string.Equals(a.Approval, "Ignore", StringComparison.OrdinalIgnoreCase));
    public int IncludedActionCount => Actions.Count(a => a.IsIncluded);
    public int SkippedActionCount => Actions.Count(a => a.IsSkipped);
    public long IncludedBytes => Actions
        .Where(a => a.IsIncluded)
        .Sum(a => a.ExpectedSizeBytes ?? 0);
    public string Statistics => !HasPlan
        ? ""
        : $"Showing {FilteredCount:N0} of {PlanReviewDisplayFormatter.FormatCount(AllCount, "action", "actions")}  ·  data≈{PlanReviewDisplayFormatter.FormatDisplayBytes(FilteredBytes)}  ·  include={ProcessCount:N0}  ·  skip={IgnoreCount:N0}";
    public string ExecutionSummary => !HasPlan
        ? ""
        : HasNoActions
            ? "Nothing will be run because no changes were found."
            : $"Ready to run: {PlanReviewDisplayFormatter.FormatCount(IncludedActionCount, "included action", "included actions")}, {PlanReviewDisplayFormatter.FormatCount(SkippedActionCount, "skipped action", "skipped actions")}, data≈{PlanReviewDisplayFormatter.FormatDisplayBytes(IncludedBytes)}.";
    public string CurrentReviewContextText =>
        GetViewportFolderPathText(ViewportReviewRow ?? SelectedReviewRow ?? ReviewRows.FirstOrDefault());
    public bool UsesViewportPathHeaders => true;
    public string LeftReviewHeaderText =>
        GetViewportLeftFolderPathText(ViewportReviewRow ?? SelectedReviewRow ?? ReviewRows.FirstOrDefault());
    public string RightReviewHeaderText =>
        GetViewportRightFolderPathText(ViewportReviewRow ?? SelectedReviewRow ?? ReviewRows.FirstOrDefault());

    public void SetViewportReviewRow(SyncPlanRowViewModel? row)
    {
        if (ReferenceEquals(ViewportReviewRow, row))
        {
            OnPropertyChanged(nameof(CurrentReviewContextText));
            NotifyViewportHeaderPropertiesChanged();
            return;
        }

        ViewportReviewRow = row;
    }

    public bool CollapseSelectedFolder()
    {
        if (SelectedReviewRow is not FolderTreeHeaderRowViewModel { CanExpand: true } header)
            return false;

        if (!header.IsExpanded)
            return false;

        _collapsedTreeFolders.Add(header.FolderKey);
        RebuildReviewRows(FilteredActions.ToArray());
        return true;
    }

    public bool ExpandSelectedFolderAndDescendants()
    {
        if (SelectedReviewRow is not FolderTreeHeaderRowViewModel { CanExpand: true } header)
            return false;

        var changed = false;
        foreach (var key in _collapsedTreeFolders.ToArray())
        {
            if (!IsSameOrDescendantFolderKey(header, key))
                continue;

            _collapsedTreeFolders.Remove(key);
            changed = true;
        }

        if (!changed)
            return false;

        RebuildReviewRows(FilteredActions.ToArray());
        return true;
    }

    [RelayCommand]
    public void SetTypeFilter(string? type) => TypeFilter = string.IsNullOrWhiteSpace(type) ? "All" : type;

    [RelayCommand]
    public void ClearFilter() => FilterText = null;

    [RelayCommand]
    public void ToggleRunExecutionProgressDetails() =>
        IsRunExecutionProgressDetailsExpanded = !IsRunExecutionProgressDetailsExpanded;

    public void ApplyApprovalToRows(IEnumerable<SyncPlanRowViewModel> rows, string approval)
    {
        if (string.IsNullOrWhiteSpace(approval))
            return;

        var normalizedApproval = string.Equals(approval, "Ignore", StringComparison.OrdinalIgnoreCase)
            ? "Ignore"
            : "Process";
        var actions = rows
            .SelectMany(GetActionsForReviewRow)
            .Where(action => !action.IsTwoWay)
            .Distinct()
            .ToArray();

        if (actions.Length == 0)
            return;

        _suspendActionFilterRefresh = true;
        try
        {
            foreach (var action in actions)
                action.Approval = normalizedApproval;
        }
        finally
        {
            _suspendActionFilterRefresh = false;
        }

        ApplyFilters();
        NotifyApprovalsChanged();
    }

    public void SetRunExecutionProgress(JobExecutionProgressDto? progress)
    {
        // A refresh can report the run's status while a child progress checkpoint is unavailable.
        var current = ExecutionProgressDisplayFormatter.HasMeaningfulProgress(progress) ? progress : null;
        UpdateRunExecutionProgress(current, current ?? _displayedRunExecutionProgress);
    }

    internal IEnumerable<PlanActionReviewViewModel> GetActionsForReviewRow(SyncPlanRowViewModel row)
    {
        var target = row.Target;
        if (!target.IsFolder)
        {
            if (row.Action is { } action)
                yield return action;
            yield break;
        }

        // Filters project the plan for display. A folder choice covers the whole subtree.
        foreach (var action in Actions.Where(action => action.PlanIndex == target.PlanIndex &&
                     IsInFolder(target.Path, ReviewTarget.FromAction(action))))
            yield return action;
    }

    private static bool IsInFolder(string folderPath, ReviewTarget action)
    {
        if (folderPath == ".")
            return true;

        var folder = NormalizeReviewFolderPath(folderPath);
        var path = NormalizeReviewFolderPath(action.Path);
        return path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase) ||
            (action.IsFolder && string.Equals(path, folder, StringComparison.OrdinalIgnoreCase));
    }

    partial void OnFilterTextChanged(string? value) => ApplyFilters();
    partial void OnTypeFilterChanged(string? value) => ApplyFilters();
    partial void OnApprovalFilterChanged(string? value) => ApplyFilters();
    partial void OnReasonFilterChanged(string? value) => ApplyFilters();
    partial void OnSafetyWarningTextChanged(string? value) => OnPropertyChanged(nameof(HasSafetyWarning));
    partial void OnPreparationWarningTextChanged(string? value) => OnPropertyChanged(nameof(HasPreparationWarning));
    partial void OnExecutionBlockTextChanged(string? value)
    {
        OnPropertyChanged(nameof(HasExecutionBlock));
        OnPropertyChanged(nameof(CanAdvance));
    }

    partial void OnIsCheckingExecutionSafetyChanged(bool value) => OnPropertyChanged(nameof(CanAdvance));

    private void UpdateRunExecutionProgress(JobExecutionProgressDto? current, JobExecutionProgressDto? displayed)
    {
        if (_runExecutionProgress == current && _displayedRunExecutionProgress == displayed)
            return;

        _runExecutionProgress = current;
        _displayedRunExecutionProgress = displayed;
        OnPropertyChanged(nameof(RunExecutionProgress));
        OnPropertyChanged(nameof(HasRunExecutionProgress));
        OnPropertyChanged(nameof(RunExecutionProgressPercent));
        OnPropertyChanged(nameof(RunExecutionProgressText));
        OnPropertyChanged(nameof(RunExecutionCopyProgressText));
        OnPropertyChanged(nameof(RunExecutionVerifyProgressText));
    }

    partial void OnIsRunExecutionProgressDetailsExpandedChanged(bool value) =>
        OnPropertyChanged(nameof(RunExecutionProgressDetailsGlyph));

    partial void OnSelectedReviewRowChanged(SyncPlanRowViewModel? value)
    {
        IsDetailsPaneDismissed = false;
        SelectedDetails = SyncDecisionDetailsViewModel.FromRow(value);
        OnPropertyChanged(nameof(CurrentReviewContextText));
        NotifyViewportHeaderPropertiesChanged();
    }

    partial void OnSelectedDetailsChanged(SyncDecisionDetailsViewModel? value) =>
        OnPropertyChanged(nameof(IsDetailsPaneVisible));

    partial void OnIsDetailsPaneDismissedChanged(bool value) =>
        OnPropertyChanged(nameof(IsDetailsPaneVisible));

    public bool IsDetailsPaneVisible => SelectedDetails is not null && !IsDetailsPaneDismissed;

    [RelayCommand]
    public void CloseDetailsPane() => IsDetailsPaneDismissed = true;

    public void ShowDetailsPane()
    {
        if (SelectedDetails is not null)
            IsDetailsPaneDismissed = false;
    }

    partial void OnViewportReviewRowChanged(SyncPlanRowViewModel? value)
    {
        OnPropertyChanged(nameof(CurrentReviewContextText));
        NotifyViewportHeaderPropertiesChanged();
    }

    private void UpdateDefaultViewportReviewRow()
    {
        if (ViewportReviewRow is not null && ReviewRows.Contains(ViewportReviewRow))
            return;

        ViewportReviewRow = ReviewRows.FirstOrDefault();
    }

    private static string GetViewportFolderPathText(SyncPlanRowViewModel? row)
    {
        if (row is null)
            return "Scroll the list to see the current folder path.";

        if (!string.IsNullOrWhiteSpace(row.ReviewFolderPathText))
            return row.ReviewFolderPathText;

        if (!string.IsNullOrWhiteSpace(row.FolderPathLabel))
            return row.FolderPathLabel;

        return "Current folder path is not available for this row.";
    }

    private static string GetViewportLeftFolderPathText(SyncPlanRowViewModel? row)
    {
        if (row is null)
            return "Left path";

        if (!string.IsNullOrWhiteSpace(row.ReviewFolderPathText))
            return row.ReviewFolderPathText;

        return "Left path";
    }

    private static string GetViewportRightFolderPathText(SyncPlanRowViewModel? row)
    {
        if (row is null)
            return "Right path";

        if (!string.IsNullOrWhiteSpace(row.ReviewRightFolderPathText))
            return row.ReviewRightFolderPathText;

        if (!string.IsNullOrWhiteSpace(row.ReviewFolderPathText))
            return row.ReviewFolderPathText;

        return "Right path";
    }

    private void NotifyViewportHeaderPropertiesChanged()
    {
        OnPropertyChanged(nameof(LeftReviewHeaderText));
        OnPropertyChanged(nameof(RightReviewHeaderText));
    }

    private IReadOnlyList<SyncPlanReviewSource> CurrentReviewSources() =>
        Review.ToPlanResults()
            .Select((plan, index) => new SyncPlanReviewSource(
                Review.Plans[index].PlanIndex,
                Review.Plans[index].FolderPairId,
                Review.Plans[index].FolderPairDisplayName,
                plan))
            .ToArray();

    private void AddAction(PlanActionReviewViewModel action)
    {
        action.PropertyChanged += OnActionPropertyChanged;
        Actions.Add(action);
        _actionsByExecutionKey[BuildExecutionKey(action.PlanIndex, action.ActionId)] = action;
    }

    private void ClearActions()
    {
        foreach (var action in Actions)
            action.PropertyChanged -= OnActionPropertyChanged;
        Actions.Clear();
        _actionsByExecutionKey.Clear();
    }

    private void OnActionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlanActionReviewViewModel.Approval) && !_suspendActionFilterRefresh)
        {
            ApplyFilters();
            NotifyApprovalsChanged();
        }
    }

    private void NotifyApprovalsChanged()
    {
        RefreshSafetyWarning();
        _approvalRevision++;
        OnPropertyChanged(nameof(ApprovalRevision));
    }

    private void RefreshSafetyWarning()
    {
        var (warning, assessments) = PlanReviewSafetyWarningProjector.Project(CurrentReviewSources(), _safetyGuard);
        ReviewedSafetyAssessments = assessments;
        SafetyWarningText = warning;
    }

    private void ReloadReasonFilters()
    {
        ReasonFilters.Clear();
        foreach (var filter in PlanReviewFilterOptions.BuildReasonFilters(Actions))
            ReasonFilters.Add(filter);
    }

    private void ApplyFilters()
    {
        FilteredActions.Clear();
        var filtered = PlanReviewFilterMatcher.Apply(
            Actions,
            new PlanReviewFilterCriteria(FilterText, TypeFilter, ApprovalFilter, ReasonFilter));

        foreach (var action in filtered)
            FilteredActions.Add(action);
        RebuildReviewRows(filtered);
        NotifyPlanStatsChanged();
    }

    private void RebuildReviewRows(IReadOnlyList<PlanActionReviewViewModel> actions)
    {
        var selectedKey = PlanReviewRowSelectionKey.From(SelectedReviewRow);
        ClearReviewRows();

        RebuildTreeRows(actions);

        SelectedReviewRow = selectedKey?.Find(ReviewRows);
        UpdateDefaultViewportReviewRow();
    }

    private void ClearReviewRows()
    {
        foreach (var row in ReviewRows)
            row.DetachActionNotifications();
        ReviewRows.Clear();
    }

    private void RebuildTreeRows(IReadOnlyList<PlanActionReviewViewModel> actions)
    {
        foreach (var planActions in actions
            .GroupBy(a => new PlanReviewTreeKey(a.PlanIndex, a.PlanPath, a.LeftRoot, a.RightRoot, a.IsRightToLeft && !a.IsTwoWay))
            .OrderBy(g => g.Key.PlanIndex))
        {
            var root = PlanReviewTreeBuilder.Build(planActions.Key, planActions);
            AddTreeNodeRows(root);
        }
    }

    private void AddTreeNodeRows(PlanReviewTreeFolderNode node)
    {
        var descendants = node.AllActions().ToArray();
        var isExpanded = !_collapsedTreeFolders.Contains(node.FolderKey);
        var displayName = PlanReviewDisplayFormatter.FormatTreeFolderDisplayName(node);
        var contextText = PlanReviewDisplayFormatter.FormatFolderContextText(
            node.PlanKey.LeftRoot,
            node.PlanKey.RightRoot,
            node.RelativeFolderPath,
            node.DirectoryAction?.IsRightToLeft ?? node.PlanKey.IsRightToLeft);

        ReviewRows.Add(new FolderTreeHeaderRowViewModel(
            node.FolderKey,
            node.RelativeFolderPath,
            displayName,
            contextText,
            PlanReviewDisplayFormatter.FormatReviewFolderPathText(node.PlanKey.LeftRoot, node.RelativeFolderPath),
            PlanReviewDisplayFormatter.FormatReviewFolderPathText(node.PlanKey.RightRoot, node.RelativeFolderPath),
            PlanReviewDisplayFormatter.FormatFullFolderPathText(node.PlanKey.LeftRoot, node.RelativeFolderPath),
            PlanReviewDisplayFormatter.FormatFullFolderPathText(node.PlanKey.RightRoot, node.RelativeFolderPath),
            node.Depth,
            isExpanded,
            new FolderSummary(node.DirectActions, descendants, node.DescendantFolderCount()),
            ToggleTreeFolder,
            node.PlanKey.IsRightToLeft,
            node.PlanKey.PlanIndex,
            descendants.Any(action => action.IsTwoWay),
            canExpand: node.DirectActions.Count > 0 || node.Children.Count > 0,
            action: node.DirectoryAction));

        if (!isExpanded)
            return;

        AddDirectFileRows(node, displayName);
        AddChildFolderRows(node);
    }

    private void AddChildFolderRows(PlanReviewTreeFolderNode node)
    {
        foreach (var child in node.Children.OrderBy(c => c.RelativeFolderPath, StringComparer.OrdinalIgnoreCase))
            AddTreeNodeRows(child);
    }

    private void AddDirectFileRows(PlanReviewTreeFolderNode node, string containingFolderDisplayName)
    {
        foreach (var action in node.DirectActions.OrderBy(a => a.FileName, StringComparer.OrdinalIgnoreCase))
            ReviewRows.Add(new FileSyncRowViewModel(
                action,
                containingFolderDisplayName,
                node.Depth + 1,
                true));
    }

    private readonly HashSet<string> _collapsedTreeFolders = new(StringComparer.OrdinalIgnoreCase);

    private void ToggleTreeFolder(string folderKey)
    {
        if (!_collapsedTreeFolders.Add(folderKey))
            _collapsedTreeFolders.Remove(folderKey);

        RebuildReviewRows(FilteredActions.ToArray());
    }

    private static bool IsSameOrDescendantFolderKey(FolderTreeHeaderRowViewModel header, string folderKey)
    {
        if (string.Equals(header.FolderKey, folderKey, StringComparison.OrdinalIgnoreCase))
            return true;

        var descendantPrefix = string.IsNullOrWhiteSpace(header.RelativeFolderPath)
            ? header.FolderKey
            : header.FolderKey + "/";

        return folderKey.StartsWith(descendantPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatFolderDisplayName(string relativeFolderPath) =>
        string.IsNullOrWhiteSpace(relativeFolderPath)
            ? "Root folder"
            : relativeFolderPath.Replace('/', Path.DirectorySeparatorChar);

    private static string NormalizeReviewFolderPath(string folderPath) =>
        string.IsNullOrWhiteSpace(folderPath)
            ? ""
            : folderPath.Replace('\\', '/').Trim('/');

    private static string BuildExecutionKey(int planIndex, string actionId) =>
        $"{planIndex}\u001F{actionId}";

    private static bool ShouldReconcileSuccessfulCompletion(PlanActionReviewViewModel action) =>
        action.IsIncluded &&
        action.ExecutionState is
            ActionState.Approved or
            ActionState.CopyingToStaging or
            ActionState.CopiedToStaging or
            ActionState.DestinationVerifying or
            ActionState.Finalizing;

    private int CountType(string type) =>
        Actions.Count(a => string.Equals(a.Type, type, StringComparison.OrdinalIgnoreCase));

    private int CountIncludedType(string type) =>
        Actions.Count(a => a.IsIncluded && string.Equals(a.Type, type, StringComparison.OrdinalIgnoreCase));

    private string BuildSummaryText() =>
        PlanReviewDisplayFormatter.BuildSummaryText(
            AllCount,
            IncludedActionCount,
            SkippedActionCount,
            CountIncludedType("CopyNew"),
            CountIncludedType("CopyOverwrite"),
            CountIncludedType("Verify"),
            IncludedBytes,
            CountIncludedType("Delete") + CountIncludedType("RemoveEmptyDirectory"),
            CountIncludedType("CreateDirectory"));

    private string BuildSummaryToolTip() =>
        PlanReviewDisplayFormatter.BuildSummaryToolTip(Actions, IncludedBytes);

    private void NotifyPlanStatsChanged()
    {
        OnPropertyChanged(nameof(HasPlan));
        OnPropertyChanged(nameof(HasActions));
        OnPropertyChanged(nameof(HasNoActions));
        OnPropertyChanged(nameof(CanAdvance));
        OnPropertyChanged(nameof(HasSafetyWarning));
        OnPropertyChanged(nameof(Review));
        OnPropertyChanged(nameof(PlanPath));
        OnPropertyChanged(nameof(SafetyWarningText));
        OnPropertyChanged(nameof(ReviewStatusText));
        OnPropertyChanged(nameof(ReviewGuidanceText));
        OnPropertyChanged(nameof(RunDirectionText));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(SummaryToolTip));
        OnPropertyChanged(nameof(AllCount));
        OnPropertyChanged(nameof(CopyNewCount));
        OnPropertyChanged(nameof(CopyOverwriteCount));
        OnPropertyChanged(nameof(VerifyCount));
        OnPropertyChanged(nameof(TypeFilters));
        OnPropertyChanged(nameof(FilteredCount));
        OnPropertyChanged(nameof(FilteredBytes));
        OnPropertyChanged(nameof(ProcessCount));
        OnPropertyChanged(nameof(IgnoreCount));
        OnPropertyChanged(nameof(IncludedActionCount));
        OnPropertyChanged(nameof(SkippedActionCount));
        OnPropertyChanged(nameof(IncludedBytes));
        OnPropertyChanged(nameof(ExecutionSummary));
        OnPropertyChanged(nameof(Statistics));
        OnPropertyChanged(nameof(ReviewRows));
        OnPropertyChanged(nameof(SelectedReviewRow));
        OnPropertyChanged(nameof(SelectedDetails));
        OnPropertyChanged(nameof(CurrentReviewContextText));
        OnPropertyChanged(nameof(UsesViewportPathHeaders));
        OnPropertyChanged(nameof(LeftReviewHeaderText));
        OnPropertyChanged(nameof(RightReviewHeaderText));
    }

}

// Exposes plan action review state and commands to WPF.
public partial class PlanActionReviewViewModel : ObservableObject
{
    private const double StateProgressSampleSeconds = 1.0;
    private const double StateProgressLongOperationSeconds = 5.0;

    private readonly (long? Size, DateTimeOffset? Modified, string? Checksum, string? Algorithm) _leftMetadata, _rightMetadata;
    private readonly string _fileName;
    private readonly string _parentPath;
    private OperationProgressSample? _stateProgressFirstSample;
    private string? _stateProgressOperation;
    private bool _stateProgressBarUnlocked;
    private bool _showStateProgressBar;
    private double _stateProgressPercent;

    public PlanActionReviewViewModel(PlanActionDto action)
        : this(action, null)
    {
    }

    public PlanActionReviewViewModel(PlanActionDto action, SyncPlanActionIdentity? identity)
    {
        ActionId = action.ActionId;
        RelativePath = action.RelativePath;
        Type = action.Type;
        Reason = action.Reason;
        Message = action.Message;
        ExpectedSizeBytes = action.ExpectedSizeBytes;
        ExpectedDestinationSizeBytes = action.ExpectedDestinationSizeBytes;
        ExpectedLastModifiedUtc = action.ExpectedLastModifiedUtc;
        ExpectedChecksum = action.ExpectedChecksum;
        ExpectedChecksumAlgorithm = action.ExpectedChecksumAlgorithm;
        ExpectedDestinationLastModifiedUtc = action.ExpectedDestinationLastModifiedUtc;
        ExpectedDestinationChecksum = action.ExpectedDestinationChecksum;
        ExpectedDestinationChecksumAlgorithm = action.ExpectedDestinationChecksumAlgorithm;
        PlanIndex = identity?.PlanIndex ?? 0;
        PlanPath = identity?.PlanPath ?? "";
        FolderPairId = identity?.FolderPairId;
        FolderPairDisplayName = identity?.FolderPairDisplayName ?? "Folder pair";
        LeftRoot = identity?.LeftRoot ?? "";
        RightRoot = identity?.RightRoot ?? "";
        IsTwoWay = identity?.IsTwoWay == true;
        AllowsSkip = !IsTwoWay || identity?.AllowsSkip == true || !action.NeedsResolution;
        ReviewedSourceSide = action.ReviewedSourceSide;
        NeedsResolution = action.NeedsResolution;
        IsTwoWayDirectory = action.IsTwoWayDirectory;
        TwoWayChoice = action.TwoWayChoice;
        IsRightToLeft = IsTwoWay ? ReviewedSourceSide == "Right" : identity?.IsRightToLeft ?? false;
        UsesTwoWayChevron = IsTwoWay && !NeedsResolution && ReviewedSourceSide is ("Left" or "Right") &&
            Type is (nameof(SyncActionType.CopyNew) or nameof(SyncActionType.CopyOverwrite)) &&
            (TwoWayChoice == nameof(Domain.TwoWayChoice.TwoWay) ||
             TwoWayChoice is null && identity?.UsesTwoWayComparisonByDefault == true);
        // A diagnostic skip can carry metadata for whichever side contains the file.
        var expectedOnRight = Type == "Skip" && !IsTwoWay ? !LeftFileExists : IsRightToLeft;
        var expected = (ExpectedSizeBytes, ExpectedLastModifiedUtc, ExpectedChecksum, ExpectedChecksumAlgorithm);
        var destination = (ExpectedDestinationSizeBytes, ExpectedDestinationLastModifiedUtc,
            ExpectedDestinationChecksum, ExpectedDestinationChecksumAlgorithm);
        (_leftMetadata, _rightMetadata) = expectedOnRight ? (destination, expected) : (expected, destination);
        _fileName = IsTwoWayDirectory && action.RelativePath == "." ? "Configured root" : GetFileName(action.RelativePath);
        _parentPath = GetParentPath(action.RelativePath);
        Approval = string.IsNullOrWhiteSpace(action.Approval) ? "Process" : action.Approval;
    }

    public string ActionId { get; }
    public string RelativePath { get; }
    public string Type { get; }
    public string Reason { get; }
    public string? Message { get; }
    public long? ExpectedSizeBytes { get; }
    public long? ExpectedDestinationSizeBytes { get; }
    public DateTimeOffset? ExpectedLastModifiedUtc { get; }
    public string? ExpectedChecksum { get; }
    public string? ExpectedChecksumAlgorithm { get; }
    public DateTimeOffset? ExpectedDestinationLastModifiedUtc { get; }
    public string? ExpectedDestinationChecksum { get; }
    public string? ExpectedDestinationChecksumAlgorithm { get; }
    public int PlanIndex { get; }
    public string PlanPath { get; }
    public string? FolderPairId { get; }
    public string FolderPairDisplayName { get; }
    public string LeftRoot { get; }
    public string RightRoot { get; }
    public bool IsRightToLeft { get; }
    public bool UsesTwoWayChevron { get; }
    public bool IsTwoWay { get; }
    public bool AllowsSkip { get; }
    public string? ReviewedSourceSide { get; }
    public bool NeedsResolution { get; }
    public bool IsTwoWayDirectory { get; }
    internal bool IsDirectoryAction => IsTwoWayDirectory ||
        Type is nameof(SyncActionType.CreateDirectory) or nameof(SyncActionType.RemoveEmptyDirectory);
    public string? TwoWayChoice { get; }
    public string DestinationRoot => IsRightToLeft ? LeftRoot : RightRoot;
    internal string DestinationSideLabel => IsRightToLeft ? "left" : "right";
    private string SourceSideLabel => IsRightToLeft ? "right" : "left";
    public string FileName => _fileName;
    public string ParentPath => _parentPath;
    public string LeftFullPath => LeftFileExists ? CombineForDisplay(LeftRoot, RelativePath) : "<not present>";
    public string RightFullPath => RightFileExists ? CombineForDisplay(RightRoot, RelativePath) : "<not present>";
    public string PlannedLeftFullPath => RelativePath == "." ? LeftRoot : CombineForDisplay(LeftRoot, RelativePath);
    public string PlannedRightFullPath => RelativePath == "." ? RightRoot : CombineForDisplay(RightRoot, RelativePath);
    public string FileKindLabel => IsDirectoryAction ? "Folder" : GetFileKindLabel(_fileName);
    public bool IsMirrorAction => Type is "Delete" or "CreateDirectory" or "RemoveEmptyDirectory";
    public bool IsMirrorRemoval => Type is "Delete" or "RemoveEmptyDirectory";
    public bool LeftFileExists => IsTwoWay && NeedsResolution && !IsTwoWayDirectory ? ExpectedSizeBytes.HasValue :
        !string.Equals(Reason, "MissingLeft", StringComparison.OrdinalIgnoreCase) &&
        !IsNameConflictOnSide("right");
    public bool RightFileExists => IsTwoWay && NeedsResolution && !IsTwoWayDirectory ? ExpectedDestinationSizeBytes.HasValue :
        !string.Equals(Reason, "MissingRight", StringComparison.OrdinalIgnoreCase) &&
        !IsNameConflictOnSide("left");
    public string LeftFileName => LeftFileExists ? _fileName : "";
    public string RightFileName => RightFileExists ? _fileName : "";
    public string LeftDetail => LeftFileExists ? _parentPath : "<not present>";
    public string RightDetail => RightFileExists ? _parentPath : "<not present>";
    public string ReviewFolderPathText => BuildReviewFolderPathText(LeftRoot, ParentPath);
    public string ReviewRightFolderPathText => BuildReviewFolderPathText(RightRoot, ParentPath);
    public long? LeftSizeBytes => LeftFileExists ? _leftMetadata.Size : null;
    public long? RightSizeBytes => RightFileExists ? _rightMetadata.Size : null;
    public string LeftSubtext => BuildSideSubtext(LeftDetail, LeftSizeBytes);
    public string RightSubtext => BuildSideSubtext(RightDetail, RightSizeBytes);
    public string LeftSizeText => FormatDisplayBytes(LeftSizeBytes);
    public string RightSizeText => FormatDisplayBytes(RightSizeBytes);
    public DateTimeOffset? LeftLastModifiedUtc => LeftFileExists ? _leftMetadata.Modified : null;
    public DateTimeOffset? RightLastModifiedUtc => RightFileExists ? _rightMetadata.Modified : null;
    public string? LeftChecksum => LeftFileExists ? _leftMetadata.Checksum : null;
    public string? RightChecksum => RightFileExists ? _rightMetadata.Checksum : null;
    public string? LeftChecksumAlgorithm => LeftFileExists ? _leftMetadata.Algorithm : null;
    public string? RightChecksumAlgorithm => RightFileExists ? _rightMetadata.Algorithm : null;
    public string LeftMetadataText => BuildMetadataText(LeftSizeBytes, LeftLastModifiedUtc, LeftChecksum, LeftChecksumAlgorithm);
    public string RightMetadataText => BuildMetadataText(RightSizeBytes, RightLastModifiedUtc, RightChecksum, RightChecksumAlgorithm);
    public string DifferenceText => BuildDifferenceText(includeValues: false);
    public string ReasonLabel => IsTwoWay && !string.IsNullOrEmpty(Message) ? Message : ToReasonLabel(Reason);
    public string ReasonHoverInfoText => BuildReasonHoverInfoText();
    public string StateLabel => HasExecutionState ? ExecutionStateText : ReasonLabel;
    public string StateHoverInfoText => HasExecutionState ? ExecutionToolTip : ReasonHoverInfoText;
    public bool ShowStateProgressBar
    {
        get => _showStateProgressBar;
        private set => SetProperty(ref _showStateProgressBar, value);
    }
    public double StateProgressPercent
    {
        get => _stateProgressPercent;
        private set => SetProperty(ref _stateProgressPercent, value);
    }
    public string OperationGlyph => Type switch
    {
        "CopyNew" or "CopyOverwrite" when UsesTwoWayChevron => IsRightToLeft ? "«" : "»",
        "CopyNew" or "CopyOverwrite" or "CreateDirectory" => IsRightToLeft ? "<-" : "->",
        "Verify" => "OK",
        "Delete" or "RemoveEmptyDirectory" => "×",
        "Conflict" => "?",
        _ => "—"
    };
    public string OperationLabel => NeedsResolution ? "Choose a direction" : Type switch
    {
        "CopyNew" => $"Copy {SourceSideLabel} to {DestinationSideLabel}",
        "CopyOverwrite" => $"Overwrite {DestinationSideLabel} from {SourceSideLabel}",
        "Verify" => "Verify",
        "Delete" => $"Remove {DestinationSideLabel}-only file",
        "CreateDirectory" => $"Create folder on the {DestinationSideLabel}",
        "RemoveEmptyDirectory" => $"Remove {DestinationSideLabel}-only folder if empty",
        _ => "Skip"
    };
    public string OperationToolTip =>
        $"{OperationLabel}{(UsesTwoWayChevron ? " (two-way sync)" : "")}. Open the action menu for the selected rows.";

    public string BuildHoverInfoText(string containingFolderDisplayName)
    {
        var decision = IsIncluded ? "Included in this run" : "Skipped for this run";
        var containing = string.IsNullOrWhiteSpace(containingFolderDisplayName)
            ? (string.IsNullOrWhiteSpace(ParentPath) ? "Root folder" : ParentPath)
            : containingFolderDisplayName;

        var sourceMetadata = BuildHoverSideDetails(
            IsRightToLeft ? RightFileExists : LeftFileExists,
            IsRightToLeft ? RightMetadataText : LeftMetadataText,
            "Source");
        var targetMetadata = BuildHoverSideDetails(
            IsRightToLeft ? LeftFileExists : RightFileExists,
            IsRightToLeft ? LeftMetadataText : RightMetadataText,
            "Target");
        var differences = BuildDifferenceText(includeValues: true);
        var differenceBlock = string.IsNullOrWhiteSpace(differences)
            ? ""
            : $"{Environment.NewLine}{Environment.NewLine}Differences found: {differences}";

        return
            $"{FileName}{Environment.NewLine}" +
            $"Containing folder: {containing}{Environment.NewLine}{Environment.NewLine}" +
            $"Decision: {decision}{Environment.NewLine}" +
            $"Planned action: {OperationLabel}{Environment.NewLine}" +
            $"Reason: {ReasonLabel}{Environment.NewLine}{Environment.NewLine}" +
            $"Source: {(IsRightToLeft ? PlannedRightFullPath : PlannedLeftFullPath)}{sourceMetadata}{Environment.NewLine}" +
            $"Target: {(IsRightToLeft ? PlannedLeftFullPath : PlannedRightFullPath)}{targetMetadata}" +
            differenceBlock;
    }

    private string BuildReasonHoverInfoText()
    {
        var left = IsRightToLeft ? "left/destination" : "left/source";
        var right = IsRightToLeft ? "right/source" : "right/destination";
        var explanation = Reason switch
        {
            "MissingRight" =>
                $"This item exists on the {left} side. No matching item was found on the {right} side.",
            "MissingLeft" =>
                $"This item exists on the {right} side. No matching item was found on the {left} side.",
            "NewerLeft" =>
                BuildDifferentReasonExplanation($"The {left} side has the newer modified timestamp."),
            "NewerRight" =>
                BuildDifferentReasonExplanation($"The {right} side has the newer modified timestamp."),
            "SyncConflict" =>
                "Both sides have changed since the last successful synchronization point.",
            "SizeDiffers" =>
                BuildDifferentReasonExplanation("The file sizes differ."),
            "HashDiffers" =>
                BuildDifferentReasonExplanation("The file hashes differ."),
            "Unstable" =>
                "This file changed while AegisSync was scanning it, so it is not safe to treat the scan result as stable.",
            "NameConflict" =>
                string.IsNullOrWhiteSpace(Message)
                    ? ManifestNameConflictClassifier.BaseMessage
                    : Message,
            "Same" =>
                "This file appears to match on both sides.",
            _ =>
                $"The compare step classified this file as: {ReasonLabel}."
        };

        var consequence = (Type, Reason) switch
        {
            ("Delete", _) =>
                $"Run approves removal from the {DestinationSideLabel}. The destination endpoint uses the Recycle Bin when available and permanently deletes files it cannot recycle.",
            ("RemoveEmptyDirectory", _) =>
                $"Run approves removal of this {DestinationSideLabel}-only folder once it is empty.",
            ("Skip", "MissingLeft" or "MissingRight") =>
                "This item is skipped. Choose a direction in Review to approve an operation.",
            (_, "SyncConflict") =>
                "Resolve the conflict before allowing AegisSync to choose a side automatically.",
            (_, "Unstable") =>
                "Review or rerun the plan after the file stops changing.",
            (_, "NameConflict") =>
                "Resolve the name conflict and rebuild the plan before allowing AegisSync to act on this path.",
            _ =>
                $"Planned action: {OperationLabel}."
        };

        return
            $"{ReasonLabel}{Environment.NewLine}" +
            $"{explanation}{Environment.NewLine}{Environment.NewLine}" +
            $"{consequence}";
    }

    public PlanActionDto ToDto() =>
        new(
            ActionId,
            RelativePath,
            Type,
            Reason,
            ExpectedSizeBytes,
            Approval,
            ExpectedDestinationSizeBytes,
            Message,
            ExpectedLastModifiedUtc,
            ExpectedChecksum,
            ExpectedChecksumAlgorithm,
            ExpectedDestinationLastModifiedUtc,
            ExpectedDestinationChecksum,
            ExpectedDestinationChecksumAlgorithm,
            ReviewedSourceSide,
            NeedsResolution,
            IsTwoWayDirectory,
            TwoWayChoice);

    public bool IsIncluded
    {
        get => string.Equals(Approval, "Process", StringComparison.OrdinalIgnoreCase);
        set
        {
            if (!IsTwoWay && value && !IsIncluded)
                Approval = "Process";
        }
    }

    public bool IsSkipped
    {
        get => string.Equals(Approval, "Ignore", StringComparison.OrdinalIgnoreCase);
        set
        {
            if (!IsTwoWay && value && !IsSkipped)
                Approval = "Ignore";
        }
    }

    [ObservableProperty]
    private string _approval = "Process";

    [ObservableProperty]
    private ActionState? _executionState;

    [ObservableProperty]
    private string? _executionMessage;

    [ObservableProperty]
    private string? _executionRelativePath;

    partial void OnApprovalChanged(string value)
    {
        OnPropertyChanged(nameof(IsIncluded));
        OnPropertyChanged(nameof(IsSkipped));
    }

    partial void OnExecutionStateChanged(ActionState? value) => NotifyExecutionStateChanged();
    partial void OnExecutionMessageChanged(string? value) => NotifyExecutionStateChanged();
    partial void OnExecutionRelativePathChanged(string? value) => NotifyExecutionStateChanged();

    public bool HasExecutionState => ExecutionState is not null;
    public string ExecutionStateText => ExecutionState is { } state
        ? JobDetailsViewModel.DisplayState(state)
        : "";
    public string ExecutionStateTone => ExecutionState switch
    {
        ActionState.Finalized => "Done",
        ActionState.Skipped => "Muted",
        ActionState.Failed => "Error",
        ActionState.DestinationVerificationFailed => "Error",
        ActionState.CopyingToStaging => "Active",
        ActionState.CopiedToStaging => "Active",
        ActionState.DestinationVerifying => "Active",
        ActionState.Finalizing => "Active",
        ActionState.Approved => "Queued",
        _ => ""
    };
    public string ExecutionToolTip
    {
        get
        {
            if (ExecutionState is not { } state)
                return OperationToolTip;

            var message = JobDetailsViewModel.DisplayMessage(state, ExecutionMessage);
            var path = string.IsNullOrWhiteSpace(ExecutionRelativePath)
                ? RelativePath
                : ExecutionRelativePath!;
            return string.IsNullOrWhiteSpace(message)
                ? $"{path}{Environment.NewLine}{ExecutionStateText}"
                : $"{path}{Environment.NewLine}{ExecutionStateText}: {message}";
        }
    }

    public void ApplyExecutionEvent(ActionEventDto ev)
    {
        ApplyStateProgress(ev);
        ExecutionState = ev.ToState;
        ExecutionMessage = ev.Message;
        ExecutionRelativePath = ev.RelativePath;
    }

    public void ClearExecution()
    {
        ResetStateProgress();
        ExecutionState = null;
        ExecutionMessage = null;
        ExecutionRelativePath = null;
    }

    private void ApplyStateProgress(ActionEventDto ev)
    {
        var operation = ToProgressOperation(ev.ToState);
        if (operation is null)
        {
            ResetStateProgress();
            return;
        }

        var totalBytes = ev.TotalBytes ?? ExpectedSizeBytes;
        if (totalBytes is not > 0)
        {
            ResetStateProgress();
            return;
        }

        var bytesProcessed = Math.Clamp(ev.BytesProcessed ?? 0L, 0L, totalBytes.Value);
        if (!string.Equals(_stateProgressOperation, operation, StringComparison.Ordinal))
        {
            _stateProgressOperation = operation;
            _stateProgressFirstSample = null;
            _stateProgressBarUnlocked = false;
            ShowStateProgressBar = false;
        }

        StateProgressPercent = Math.Clamp(bytesProcessed / (double)totalBytes.Value * 100.0, 0.0, 100.0);
        var sample = new OperationProgressSample(ev.Timestamp, bytesProcessed);
        _stateProgressFirstSample ??= sample;
        if (bytesProcessed < _stateProgressFirstSample.BytesProcessed)
            _stateProgressFirstSample = sample;

        if (!_stateProgressBarUnlocked)
        {
            var elapsedSeconds = (ev.Timestamp - _stateProgressFirstSample.Timestamp).TotalSeconds;
            var bytesAdvanced = bytesProcessed - _stateProgressFirstSample.BytesProcessed;
            if (elapsedSeconds >= StateProgressSampleSeconds && bytesAdvanced > 0)
            {
                var bytesPerSecond = bytesAdvanced / elapsedSeconds;
                var estimatedTotalSeconds = totalBytes.Value / bytesPerSecond;
                _stateProgressBarUnlocked = estimatedTotalSeconds > StateProgressLongOperationSeconds;
            }
        }

        ShowStateProgressBar = _stateProgressBarUnlocked;
    }

    private void ResetStateProgress()
    {
        _stateProgressFirstSample = null;
        _stateProgressOperation = null;
        _stateProgressBarUnlocked = false;
        ShowStateProgressBar = false;
        StateProgressPercent = 0.0;
    }

    private static string? ToProgressOperation(ActionState state) => state switch
    {
        ActionState.CopyingToStaging => "copy",
        ActionState.DestinationVerifying => "verify",
        _ => null
    };

    private void NotifyExecutionStateChanged()
    {
        OnPropertyChanged(nameof(HasExecutionState));
        OnPropertyChanged(nameof(ExecutionStateText));
        OnPropertyChanged(nameof(ExecutionStateTone));
        OnPropertyChanged(nameof(ExecutionToolTip));
        OnPropertyChanged(nameof(StateLabel));
        OnPropertyChanged(nameof(StateHoverInfoText));
    }

    // Keeps operation progress sample information together while plan action review view model processes it.
    private sealed record OperationProgressSample(DateTimeOffset Timestamp, long BytesProcessed);

    private string BuildDifferentReasonExplanation(string summary)
    {
        var differences = BuildDifferenceText(includeValues: true);
        return string.IsNullOrWhiteSpace(differences)
            ? $"This file exists on both sides. {summary}"
            : $"This file exists on both sides. {summary} Differences found: {differences}";
    }

    private string BuildDifferenceText(bool includeValues)
    {
        if (!LeftFileExists || !RightFileExists)
            return "";

        var differences = new List<string>();
        if (LeftSizeBytes is { } leftSize &&
            RightSizeBytes is { } rightSize &&
            leftSize != rightSize)
        {
            differences.Add(includeValues
                ? $"Size differs (left {FormatDisplayBytes(leftSize)}, right {FormatDisplayBytes(rightSize)})"
                : "Size differs");
        }

        if (LeftLastModifiedUtc is { } leftModified &&
            RightLastModifiedUtc is { } rightModified &&
            leftModified.ToUniversalTime() != rightModified.ToUniversalTime())
        {
            differences.Add(includeValues
                ? $"Modified time differs (left {FormatTimestamp(leftModified)}, right {FormatTimestamp(rightModified)})"
                : "Modified time differs");
        }

        if (!string.IsNullOrWhiteSpace(LeftChecksum) &&
            !string.IsNullOrWhiteSpace(RightChecksum) &&
            !string.Equals(LeftChecksum, RightChecksum, StringComparison.OrdinalIgnoreCase))
        {
            differences.Add(includeValues
                ? $"Hash differs (left {FormatHash(LeftChecksum)}, right {FormatHash(RightChecksum)})"
                : "Hash differs");
        }

        return differences.Count == 0
            ? ""
            : $"{string.Join("; ", differences)}.";
    }

    private static string BuildMetadataText(
        long? sizeBytes,
        DateTimeOffset? lastModifiedUtc,
        string? checksum,
        string? checksumAlgorithm)
    {
        var parts = new List<string>();
        if (sizeBytes is { } size)
            parts.Add($"Size: {FormatDisplayBytes(size)}");
        if (lastModifiedUtc is { } modified)
            parts.Add($"Modified: {FormatTimestamp(modified)}");

        parts.Add(string.IsNullOrWhiteSpace(checksum)
            ? "Hash: not calculated"
            : $"{FormatChecksumAlgorithm(checksumAlgorithm)}: {FormatHash(checksum)}");

        return string.Join("; ", parts);
    }

    private static string BuildHoverSideDetails(bool exists, string metadataText, string sideLabel)
    {
        if (!exists)
            return $"{Environment.NewLine}{sideLabel} status: not present";

        return string.IsNullOrWhiteSpace(metadataText)
            ? ""
            : $"{Environment.NewLine}{metadataText}";
    }

    private static string FormatTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString(
            "yyyy-MM-dd HH:mm:ss 'UTC'",
            System.Globalization.CultureInfo.InvariantCulture);

    private static string FormatChecksumAlgorithm(string? algorithm) =>
        string.IsNullOrWhiteSpace(algorithm) ? "Hash" : algorithm!;

    private static string FormatHash(string value) =>
        string.IsNullOrWhiteSpace(value) ? "" : value;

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
        "MissingLeft" => "Missing: left",
        "MissingRight" => "Missing: right",
        "NewerLeft" => "Newer: left",
        "NewerRight" => "Newer: right",
        "SyncConflict" => "Sync conflict",
        "SizeDiffers" => "Size differs",
        "HashDiffers" => "Hash differs",
        "Unstable" => "Changed during scan",
        "NameConflict" => "Name conflict",
        "Same" => "Same file",
        _ => SplitIdentifier(value)
    };

    private bool IsNameConflictOnSide(string side) =>
        string.Equals(Reason, "NameConflict", StringComparison.OrdinalIgnoreCase) &&
        Message?.Contains($"{side} side", StringComparison.OrdinalIgnoreCase) == true;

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

    private static string BuildReviewFolderPathText(string root, string relativeFolderPath)
    {
        var rootName = GetRootFolderName(root);
        var relative = NormalizePathForDisplay(relativeFolderPath);

        if (string.IsNullOrWhiteSpace(relative))
            return string.IsNullOrWhiteSpace(rootName) ? "Root folder" : rootName;

        return string.IsNullOrWhiteSpace(rootName)
            ? relative
            : Path.Combine(rootName, relative);
    }

    private static string GetRootFolderName(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";

        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? trimmed : name;
    }

    private static string CombineForDisplay(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(root))
            return NormalizePathForDisplay(relativePath);
        if (string.IsNullOrWhiteSpace(relativePath))
            return root;

        return Path.Combine(root, NormalizePathForDisplay(relativePath));
    }
}

// Pairs the plan action filter value with the label used by the selector.
public sealed record PlanActionTypeFilterOption(string Value, string Label);

// Pairs an approval filter value with the label displayed in review.
public sealed record PlanActionDecisionOption(string Value, string Label);

// Pairs a typed action reason with its label in the reason filter.
public sealed record PlanActionReasonFilterOption(string Value, string Label);
