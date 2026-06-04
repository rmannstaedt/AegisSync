namespace AegisSync.Presentation;

// Phase 8.1: each wizard step gets its own ViewModel. NewJobWizardViewModel coordinates step
// transitions and shares per-pair state (left/right path, sync/compare mode) across steps.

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
    public string? ProfilePath { get; init; }   // null = ad-hoc pair, not from a saved profile
}

public sealed class PreparationProgressScope
{
    private readonly object _gate = new();
    private readonly Dictionary<string, WizardTaskProgressDto> _completedScans = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WizardTaskProgressDto> _activeScans = new(StringComparer.Ordinal);
    private readonly long? _totalBytesExpected;
    private readonly int? _totalFilesExpected;

    public PreparationProgressScope(
        DateTimeOffset? startedAt = null,
        int? totalFilesExpected = null,
        long? totalBytesExpected = null)
    {
        StartedAt = startedAt ?? DateTimeOffset.UtcNow;
        _totalFilesExpected = totalFilesExpected is > 0 ? totalFilesExpected : null;
        _totalBytesExpected = totalBytesExpected is > 0 ? totalBytesExpected : null;
    }

    public DateTimeOffset StartedAt { get; }

    public void UpdateScan(WizardTaskDto task)
    {
        if (!IsScanTask(task))
            return;

        lock (_gate)
        {
            _activeScans[task.TaskId] = task.ScanResult is null
                ? task.Progress
                : BuildCompletedProgress(task);
        }
    }

    public void CompleteScan(WizardTaskDto task)
    {
        if (!IsScanTask(task))
            return;

        lock (_gate)
        {
            _activeScans.Remove(task.TaskId);
            _completedScans[task.TaskId] = BuildCompletedProgress(task);
        }
    }

    public void ForgetScan(WizardTaskDto task)
    {
        if (!IsScanTask(task))
            return;

        lock (_gate)
        {
            _activeScans.Remove(task.TaskId);
        }
    }

    public WizardTaskProgressDto Project(WizardTaskDto task)
    {
        if (!IsScanTask(task))
            return task.Progress;

        var progress = task.Progress;
        WizardTaskProgressDto[] tracked;
        lock (_gate)
        {
            tracked = _completedScans
                .Where(item => !string.Equals(item.Key, task.TaskId, StringComparison.Ordinal))
                .Concat(_activeScans.Where(item => !string.Equals(item.Key, task.TaskId, StringComparison.Ordinal)))
                .Select(item => item.Value)
                .ToArray();
        }

        var trackedBytes = tracked.Sum(p => p.BytesProcessed);
        var trackedFiles = tracked.Sum(p => p.FilesProcessed);
        var trackedErrors = tracked.Sum(p => p.ErrorCount);
        var trackedTotalBytes = SumKnown(tracked.Select(p => (long?)(p.TotalBytesExpected ?? p.BytesProcessed)));
        var trackedTotalFiles = SumKnown(tracked.Select(p => (long?)(p.TotalFilesExpected ?? p.FilesProcessed)));

        var currentTotalBytes = _totalBytesExpected ?? progress.TotalBytesExpected;
        long? currentTotalFiles = _totalFilesExpected ?? progress.TotalFilesExpected;

        return progress with
        {
            FilesProcessed = trackedFiles + progress.FilesProcessed,
            ErrorCount = trackedErrors + progress.ErrorCount,
            BytesProcessed = trackedBytes + progress.BytesProcessed,
            TotalBytesExpected = _totalBytesExpected ?? AddKnown(trackedTotalBytes, currentTotalBytes),
            TotalFilesExpected = _totalFilesExpected ?? ToNullableInt(AddKnown(trackedTotalFiles, currentTotalFiles))
        };
    }

    private static bool IsScanTask(WizardTaskDto task) =>
        string.Equals(task.Kind, "Scan", StringComparison.OrdinalIgnoreCase);

    private static WizardTaskProgressDto BuildCompletedProgress(WizardTaskDto task)
    {
        if (task.ScanResult is not { } result)
            return task.Progress;

        return task.Progress with
        {
            FilesProcessed = Math.Max(task.Progress.FilesProcessed, result.FileCount),
            ErrorCount = Math.Max(task.Progress.ErrorCount, result.ErrorCount),
            BytesProcessed = Math.Max(task.Progress.BytesProcessed, result.TotalBytes),
            TotalBytesExpected = task.Progress.TotalBytesExpected ?? result.TotalBytes,
            TotalFilesExpected = task.Progress.TotalFilesExpected ?? result.FileCount
        };
    }

    private static long? SumKnown(IEnumerable<long?> values)
    {
        var hasValue = false;
        var total = 0L;
        foreach (var value in values)
        {
            if (value is null)
                continue;

            hasValue = true;
            total += value.Value;
        }

        return hasValue ? total : null;
    }

    private static long? AddKnown(long? left, long? right) =>
        (left, right) switch
        {
            (null, null) => null,
            ({ } l, null) => l,
            (null, { } r) => r,
            ({ } l, { } r) => l + r
        };

    private static int? ToNullableInt(long? value) =>
        value is null ? null : (int)Math.Min(int.MaxValue, value.Value);
}

internal sealed record EmptyDestinationCapacityGateResult(
    ScanResultDto RightManifest,
    ScanResultDto LeftManifest);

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
        JobPairs.Add(new WizardPair
        {
            Id = pair.Id,
            DisplayName = string.IsNullOrWhiteSpace(pair.DisplayName) ? pair.Id : pair.DisplayName,
            LeftPath = CleanPathText(pair.LeftPath) ?? "",
            RightPath = CleanPathText(pair.RightPath) ?? "",
            LeftEndpointId = pair.LeftEndpointId,
            RightEndpointId = pair.RightEndpointId,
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

            return "Preflight passed.";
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
                LeftPath: pair.ProfilePath is null ? pair.LeftPath : null,
                RightPath: pair.ProfilePath is null ? pair.RightPath : null,
                PlanPath: null,
                FolderPairId: pair.ProfilePath is null ? null : pair.Id), ct);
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
    private const double SpeedSampleRetentionSeconds = 10;
    private const double MinimumRollingSpeedSampleSeconds = 2;
    private static readonly TimeSpan ProgressRenderInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan TextRenderInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MinimumIndeterminateProgressDuration = TimeSpan.FromSeconds(2);

    private readonly IOrchestratorControlClient _client;
    private readonly object _activeTaskGate = new();
    private readonly object _progressUpdateGate = new();
    private readonly HashSet<string> _activeTaskIds = new(StringComparer.Ordinal);
    private readonly Queue<ScanProgressSample> _scanProgressSamples = new();
    private DateTimeOffset? _lastProgressRenderAt;
    private DateTimeOffset? _lastTextRenderAt;
    private DateTimeOffset? _indeterminateProgressStartedAt;
    private PreparationProgressScope? _preparationProgress;
    private bool _preserveDisplayUntilUsefulProgress;
    private bool _suppressPairCompletionStatus;

    private readonly record struct ScanProgressSample(DateTimeOffset RecordedAt, long BytesProcessed);

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private bool _isLiveProgressIndeterminate;

    [ObservableProperty]
    private double _liveProgressValue;

    [ObservableProperty]
    private bool _showScanWorkloadGrowthHint;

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
    private ScanResultDto? _leftManifest;

    [ObservableProperty]
    private ScanResultDto? _rightManifest;

    [ObservableProperty]
    private PlanResultDto? _planResult;

    public CompareStepViewModel(IOrchestratorControlClient client) => _client = client;

    public bool HasResult => PlanResult is not null;
    public bool HasNoActions => PlanResult is not null && PlanResult.TotalActions == 0;
    public bool HasPlannedActions => PlanResult is not null && PlanResult.TotalActions > 0;
    public bool HasErrorMessage => !string.IsNullOrWhiteSpace(ErrorMessage);
    public string DisplayStatusText => HasErrorMessage
        ? "Scan and build plan stopped."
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
         IsLiveProgressIndeterminate && IsLiveScanStageStatus(StatusMessage));
    public bool HasShownLiveProgressDetails => _hasShownLiveProgressDetails;

    public bool CanCancel => IsRunning && ActiveTaskCount > 0;

    private bool _hasShownLiveProgressDetails;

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

        if (activeTaskIds.Length == 0) return;

        foreach (var taskId in activeTaskIds)
        {
            var task = await _client.CancelWizardTaskAsync(taskId, ct);
            StatusMessage = task.Progress.Stage ?? "Cancelling...";
        }

        CancelCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Runs scan-left, scan-right, plan in sequence and stores the resulting plan.
    /// </summary>
    public Task RunAsync(WizardPair pair, CancellationToken ct = default) =>
        RunAsync(pair, progressScope: null, ct: ct);

    public async Task RunAsync(
        WizardPair pair,
        PreparationProgressScope? progressScope,
        bool preserveDisplayUntilUsefulProgress = false,
        bool suppressPairCompletionStatus = false,
        CancellationToken ct = default)
    {
        var previousProgress = _preparationProgress;
        var previousPreserveDisplay = _preserveDisplayUntilUsefulProgress;
        var previousSuppressPairCompletionStatus = _suppressPairCompletionStatus;
        _preparationProgress = progressScope;
        _preserveDisplayUntilUsefulProgress =
            preserveDisplayUntilUsefulProgress &&
            !string.IsNullOrWhiteSpace(StatusMessage);
        _suppressPairCompletionStatus = suppressPairCompletionStatus;
        IsRunning = true;
        ErrorMessage = null;
        CurrentItemText = null;
        CurrentItemProgressText = null;
        ShowScanWorkloadGrowthHint = false;
        if (!_preserveDisplayUntilUsefulProgress)
        {
            ActivitySummaryText = null;
            SetHasShownLiveProgressDetails(false);
            ResetLiveProgress();
        }
        LeftManifest = null;
        RightManifest = null;
        PlanResult = null;
        try
        {
            // Always hash for the wizard's first cut — checksum compare is the safe default.
            // Tests can drive non-hash mode by setting pair.CompareMode = Fast.
            var hash = pair.CompareMode == CompareMode.Checksum;
            EmptyDestinationCapacityGateResult? emptyDestinationGate = null;

            if (hash && pair.SyncMode == SyncMode.OneWayLeftToRight)
            {
                emptyDestinationGate = await TryRunEmptyDestinationCapacityGateAsync(pair, ct);
            }

            if (emptyDestinationGate is not null)
            {
                LeftManifest = emptyDestinationGate.LeftManifest;
                RightManifest = emptyDestinationGate.RightManifest;
            }
            else
            {
                (LeftManifest, RightManifest) = await RunPairedScanStepsAsync(pair, hash, ct);
            }

            PlanResult = await RunPlanStepAsync(pair, LeftManifest, RightManifest, ct);

            if (!_suppressPairCompletionStatus)
                StatusMessage = $"Plan ready: {FormatCount(PlanResult.TotalActions, "action", "actions")}.";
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
            _preparationProgress = previousProgress;
            _preserveDisplayUntilUsefulProgress = previousPreserveDisplay;
            _suppressPairCompletionStatus = previousSuppressPairCompletionStatus;
            IsRunning = false;
            IsLiveProgressIndeterminate = false;
            ShowScanWorkloadGrowthHint = false;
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

    private async Task<EmptyDestinationCapacityGateResult?> TryRunEmptyDestinationCapacityGateAsync(
        WizardPair pair,
        CancellationToken ct)
    {
        ScanResultDto rightSizing;
        try
        {
            rightSizing = await RunScanStepAsync(
                "Destination capacity scan",
                pair.RightPath,
                hash: false,
                allowMissingAsEmpty: true,
                "Checking destination contents...",
                trackPreparationProgress: false,
                ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }

        if (rightSizing is not { FileCount: 0, ErrorCount: 0 })
            return null;

        ScanResultDto leftSizing;
        try
        {
            leftSizing = await RunScanStepAsync(
                "Source size scan",
                pair.LeftPath,
                hash: false,
                allowMissingAsEmpty: false,
                "Checking source size...",
                trackPreparationProgress: true,
                ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }

        if (leftSizing.ErrorCount > 0 || leftSizing.TotalBytes <= 0)
            return leftSizing.ErrorCount > 0
                ? null
                : new EmptyDestinationCapacityGateResult(rightSizing, leftSizing);

        await RunEmptyDestinationCapacityPreflightAsync(pair, leftSizing.TotalBytes, ct);
        return new EmptyDestinationCapacityGateResult(rightSizing, leftSizing);
    }

    private async Task RunEmptyDestinationCapacityPreflightAsync(
        WizardPair pair,
        long sourceBytes,
        CancellationToken ct)
    {
        const string operation = "Destination capacity check";
        var subject = $"{pair.LeftPath} -> {pair.RightPath}";

        try
        {
            if (!_suppressPairCompletionStatus && !_preserveDisplayUntilUsefulProgress)
                StatusMessage = "Checking destination capacity...";
            var result = await _client.PreflightAsync(new PreflightRequestDto(
                ProfilePath: pair.ProfilePath,
                LeftPath: pair.ProfilePath is null ? pair.LeftPath : null,
                RightPath: pair.ProfilePath is null ? pair.RightPath : null,
                PlanPath: null,
                FolderPairId: pair.ProfilePath is null ? null : pair.Id,
                EstimatedDestinationBytes: sourceBytes,
                EstimatedDestinationReason: "the destination is empty, so the source file set"), ct);
            var errors = result.Issues
                .Where(i => string.Equals(i.Severity, "Error", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (errors.Length > 0)
                throw new InvalidOperationException(FormatPreflightIssueFailure(operation, subject, errors));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(FormatStepFailure(operation, subject, ex), ex);
        }
    }

    private async Task<ScanResultDto> RunScanStepAsync(
        string operation,
        string folder,
        bool hash,
        bool allowMissingAsEmpty,
        string status,
        bool trackPreparationProgress,
        CancellationToken ct)
    {
        try
        {
            var task = await StartScanStepAsync(operation, folder, hash, allowMissingAsEmpty, status, ct);
            return await WaitForScanTaskAsync(task, operation, trackPreparationProgress, status, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(FormatStepFailure(operation, folder, ex), ex);
        }
    }

    private async Task<(ScanResultDto Left, ScanResultDto Right)> RunPairedScanStepsAsync(
        WizardPair pair,
        bool hash,
        CancellationToken ct)
    {
        var leftStart = StartScanStepAsync(
            "Source scan",
            pair.LeftPath,
            hash,
            allowMissingAsEmpty: false,
            "Scanning left side...",
            ct);
        var rightStart = StartScanStepAsync(
            "Destination scan",
            pair.RightPath,
            hash,
            allowMissingAsEmpty: true,
            "Scanning right side...",
            ct);

        var started = await Task.WhenAll(leftStart, rightStart);
        var leftWait = WaitForScanTaskAsync(
            started[0],
            "Source scan",
            trackPreparationProgress: true,
            "Scanning left side...",
            ct);
        var rightWait = WaitForScanTaskAsync(
            started[1],
            "Destination scan",
            trackPreparationProgress: true,
            "Scanning right side...",
            ct);

        try
        {
            var completed = await Task.WhenAll(leftWait, rightWait);
            return (completed[0], completed[1]);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                FormatStepFailure("Source/destination scan", $"{pair.LeftPath} -> {pair.RightPath}", ex),
                ex);
        }
    }

    private async Task<WizardTaskDto> StartScanStepAsync(
        string operation,
        string folder,
        bool hash,
        bool allowMissingAsEmpty,
        string status,
        CancellationToken ct)
    {
        try
        {
            if (!_preserveDisplayUntilUsefulProgress)
                StatusMessage = NormalizeScanStageText(status);

            return await _client.StartScanTaskAsync(
                new ScanRequestDto(folder, hash, allowMissingAsEmpty),
                ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(FormatStepFailure(operation, folder, ex), ex);
        }
    }

    private async Task<ScanResultDto> WaitForScanTaskAsync(
        WizardTaskDto task,
        string operation,
        bool trackPreparationProgress,
        string status,
        CancellationToken ct)
    {
        WizardTaskDto? completedTask = null;
        try
        {
            completedTask = await WaitForTaskAsync(task, status, ct);
            if (trackPreparationProgress)
                _preparationProgress?.CompleteScan(completedTask);
            return completedTask.ScanResult
                ?? throw new InvalidOperationException($"{operation} completed without a result.");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"{operation} failed.{Environment.NewLine}{ex.Message}", ex);
        }
        finally
        {
            if (!trackPreparationProgress)
                _preparationProgress?.ForgetScan(completedTask ?? task);
        }
    }

    private async Task<PlanResultDto> RunPlanStepAsync(
        WizardPair pair,
        ScanResultDto leftManifest,
        ScanResultDto rightManifest,
        CancellationToken ct)
    {
        const string operation = "Plan build";
        var subject = $"{pair.LeftPath} -> {pair.RightPath}";

        try
        {
            if (!_suppressPairCompletionStatus && !HasShownLiveProgressDetails)
                StatusMessage = "Building plan...";

            var task = await _client.StartPlanTaskAsync(new PlanRequestDto(
                LeftManifestPath: leftManifest.ManifestPath,
                RightManifestPath: rightManifest.ManifestPath,
                SyncMode: pair.SyncMode.ToString(),
                CompareMode: pair.CompareMode.ToString()), ct);
            return (await WaitForTaskAsync(task, "Building plan...", ct)).PlanResult
                ?? throw new InvalidOperationException("Plan task completed without a result.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(FormatStepFailure(operation, subject, ex), ex);
        }
    }

    private static string FormatStepFailure(string operation, string subject, Exception ex)
    {
        var message = ex.Message;
        return string.IsNullOrWhiteSpace(subject)
            ? $"{operation} failed.{Environment.NewLine}{message}"
            : $"{operation} failed for {subject}.{Environment.NewLine}{message}";
    }

    private static string FormatPreflightIssueFailure(
        string operation,
        string subject,
        IReadOnlyList<PreflightIssueDto> issues)
    {
        var details = string.Join(
            Environment.NewLine,
            issues.Select(issue =>
            {
                var subjectText = string.IsNullOrWhiteSpace(issue.Subject)
                    ? ""
                    : $" ({issue.Subject})";
                return $"{issue.Code}{subjectText}: {issue.Message}";
            }));

        return string.IsNullOrWhiteSpace(subject)
            ? $"{operation} failed.{Environment.NewLine}{details}"
            : $"{operation} failed for {subject}.{Environment.NewLine}{details}";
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
        CancellationToken ct)
    {
        AddActiveTask(task.TaskId);
        try
        {
            UpdateFromTask(task, fallbackStage);

            while (task.Status is "Queued" or "Running" or "Cancelling")
            {
                await Task.Delay(TimeSpan.FromMilliseconds(300), ct);
                task = await _client.GetWizardTaskAsync(task.TaskId, ct)
                    ?? throw new InvalidOperationException($"Wizard task '{task.TaskId}' was not found.");
                UpdateFromTask(task, fallbackStage);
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
        lock (_progressUpdateGate)
        {
            UpdateFromTaskCore(task, fallbackStage);
        }
    }

    private void UpdateFromTaskCore(WizardTaskDto task, string fallbackStage)
    {
        if (_suppressPairCompletionStatus && !IsScanTask(task))
            return;

        var now = DateTimeOffset.UtcNow;
        _preparationProgress?.UpdateScan(task);
        var progress = _preparationProgress?.Project(task) ?? task.Progress;
        var stage = string.IsNullOrWhiteSpace(progress.Stage) ||
            string.Equals(progress.Stage, "Scanning...", StringComparison.OrdinalIgnoreCase)
                ? fallbackStage
                : progress.Stage;
        stage = NormalizeScanStage(task, stage);
        var startedAt = _preparationProgress?.StartedAt ?? task.StartedAt ?? task.CreatedAt;
        var isActiveTask = task.Status is "Queued" or "Running" or "Cancelling";
        var forceRender = !isActiveTask;
        var hasVisibleProgress = progress.FilesProcessed > 0 || progress.BytesProcessed > 0 || progress.ErrorCount > 0;
        var rollingBytesPerSecond = RecordScanProgressSample(task, progress, startedAt, now);
        if (ShouldRender(ref _lastProgressRenderAt, now, ProgressRenderInterval, forceRender))
        {
            if (hasVisibleProgress && !CanShowProgressFrame(progress))
            {
                if (!ShowLiveProgressDetails)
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

        var etaText = BuildEtaText(progress, progress.BytesProcessed, rollingBytesPerSecond);
        var forceTextRender = forceRender || (hasVisibleProgress && !IsLiveReadStatus(StatusMessage));
        if (!ShouldRender(ref _lastTextRenderAt, now, TextRenderInterval, forceTextRender))
            return;

        ShowScanWorkloadGrowthHint = isActiveTask && !HasKnownScanWorkload(progress);

        if (progress.FilesProcessed > 0 || progress.BytesProcessed > 0 || progress.ErrorCount > 0)
        {
            if (!CanShowProgressFrame(progress))
            {
                if (HasShownLiveProgressDetails || _preserveDisplayUntilUsefulProgress)
                    return;

                ResetDeterminateProgressTarget();
                ActivitySummaryText = null;
                CurrentItemText = null;
                CurrentItemProgressText = null;
                StatusMessage = stage;
                return;
            }

            UpdateLiveProgress(progress, isActiveTask, rollingBytesPerSecond, now);
            _preserveDisplayUntilUsefulProgress = false;
            ActivitySummaryText = BuildActivitySummary(rollingBytesPerSecond);
            CurrentItemText = null;
            CurrentItemProgressText = null;
            StatusMessage =
                $"Read: {FormatBytes(progress.BytesProcessed)}" +
                $"{Environment.NewLine}Errors: {progress.ErrorCount:N0}" +
                $"{Environment.NewLine}{BuildEtaStatusLine(etaText)}";
            SetHasShownLiveProgressDetails(true);
        }
        else
        {
            if (_preserveDisplayUntilUsefulProgress)
                return;

            ActivitySummaryText = BuildActivitySummary(rollingBytesPerSecond);
            CurrentItemText = null;
            CurrentItemProgressText = null;
            StatusMessage = stage;
        }
    }

    private static string? BuildActivitySummary(double? rollingBytesPerSecond)
    {
        var speedText = BuildSpeedText(rollingBytesPerSecond);
        return string.IsNullOrWhiteSpace(speedText) ? null : speedText;
    }

    private static string? BuildSpeedText(double? bytesPerSecond)
    {
        if (bytesPerSecond is null or <= 0)
            return null;

        return $"Scan speed: {FormatBytes((long)bytesPerSecond.Value)}/s recent average";
    }

    private static string NormalizeScanStage(WizardTaskDto task, string stage)
    {
        if (!IsScanTask(task))
            return stage;

        return stage.Contains("left side", StringComparison.OrdinalIgnoreCase) ||
               stage.Contains("right side", StringComparison.OrdinalIgnoreCase)
            ? NormalizeScanStageText(stage)
            : stage;
    }

    private static string NormalizeScanStageText(string stage) =>
        stage.Contains("left side", StringComparison.OrdinalIgnoreCase) ||
        stage.Contains("right side", StringComparison.OrdinalIgnoreCase)
            ? "Scanning files..."
            : stage;

    private static bool HasKnownScanWorkload(WizardTaskProgressDto progress) =>
        progress.TotalFilesExpected is > 0 || progress.TotalBytesExpected is > 0;

    private static bool CanShowProgressFrame(WizardTaskProgressDto progress) =>
        progress.TotalBytesExpected is not > 0 ||
        progress.BytesProcessed <= 0 ||
        progress.ErrorCount > 0 ||
        progress.CurrentItemTotalBytes is > 0 ||
        progress.CurrentItemBytesProcessed <= 0 && progress.FilesProcessed > 0;

    private static string? BuildEtaText(
        WizardTaskProgressDto progress,
        long liveBytesProcessed,
        double? bytesPerSecond)
    {
        var adjustedBytes = CalculateAdjustedKnownTotalBytes(progress);
        if (liveBytesProcessed <= 0 ||
            adjustedBytes.TotalBytes is not { } totalBytes ||
            totalBytes <= liveBytesProcessed ||
            bytesPerSecond is null or <= 0)
        {
            return adjustedBytes.TotalBytes is > 0 ? "ETA for discovered scan work: estimating" : null;
        }

        var secondsRemaining = (totalBytes - liveBytesProcessed) / bytesPerSecond.Value;
        return $"ETA for discovered scan work: about {FormatDuration(TimeSpan.FromSeconds(secondsRemaining))}";
    }

    private static string BuildEtaStatusLine(string? etaText)
    {
        const string aboutPrefix = "ETA for discovered scan work: about ";
        const string estimatingText = "ETA for discovered scan work: estimating";

        if (string.Equals(etaText, estimatingText, StringComparison.Ordinal))
            return "ETA: estimating";

        return string.IsNullOrWhiteSpace(etaText) ||
               !etaText.StartsWith(aboutPrefix, StringComparison.Ordinal)
            ? "ETA: estimating"
            : $"ETA: ~{etaText[aboutPrefix.Length..]}";
    }

    private double? RecordScanProgressSample(
        WizardTaskDto task,
        WizardTaskProgressDto progress,
        DateTimeOffset startedAt,
        DateTimeOffset now)
    {
        if (!IsScanTask(task) || progress.BytesProcessed <= 0)
            return null;

        if (_scanProgressSamples.Count == 0 ||
            progress.BytesProcessed >= _scanProgressSamples.Last().BytesProcessed)
        {
            _scanProgressSamples.Enqueue(new ScanProgressSample(now, progress.BytesProcessed));
        }
        else
        {
            _scanProgressSamples.Clear();
            _scanProgressSamples.Enqueue(new ScanProgressSample(now, progress.BytesProcessed));
        }

        while (_scanProgressSamples.Count > 1 &&
               (now - _scanProgressSamples.Peek().RecordedAt).TotalSeconds > SpeedSampleRetentionSeconds)
        {
            _scanProgressSamples.Dequeue();
        }

        if (_scanProgressSamples.Count < 2)
            return null;

        var last = _scanProgressSamples.Last();
        ScanProgressSample? reference = null;
        foreach (var sample in _scanProgressSamples.Reverse())
        {
            if ((last.RecordedAt - sample.RecordedAt).TotalSeconds >= MinimumRollingSpeedSampleSeconds)
            {
                reference = sample;
                break;
            }
        }

        if (reference is not { } first)
            return null;

        var sampleSeconds = (last.RecordedAt - first.RecordedAt).TotalSeconds;
        var sampleBytes = last.BytesProcessed - first.BytesProcessed;
        return sampleBytes > 0 ? sampleBytes / sampleSeconds : null;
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
        if (_preparationProgress is not null && HasShownLiveProgressDetails && clampedValue < LiveProgressValue)
            clampedValue = LiveProgressValue;

        LiveProgressValue = clampedValue;
        IsLiveProgressIndeterminate = false;
    }

    private void ResetDeterminateProgressTarget()
    {
        _indeterminateProgressStartedAt = null;
        LiveProgressValue = 0;
        IsLiveProgressIndeterminate = false;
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
        _scanProgressSamples.Clear();
        _lastProgressRenderAt = null;
        _lastTextRenderAt = null;
        _indeterminateProgressStartedAt = null;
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

    private static bool IsScanTask(WizardTaskDto task) =>
        string.Equals(task.Kind, "Scan", StringComparison.OrdinalIgnoreCase);

    private static bool IsLiveReadStatus(string? statusMessage) =>
        statusMessage?.StartsWith("Read:", StringComparison.Ordinal) == true;

    private static bool IsLiveScanStageStatus(string? statusMessage) =>
        statusMessage?.StartsWith("Scanning ", StringComparison.OrdinalIgnoreCase) == true;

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
        LeftManifest = null;
        RightManifest = null;
        PlanResult = null;
        StatusMessage = null;
        ErrorMessage = null;
        ActivitySummaryText = null;
        CurrentItemText = null;
        CurrentItemProgressText = null;
        ShowScanWorkloadGrowthHint = false;
        SetHasShownLiveProgressDetails(false);
        OnPropertyChanged(nameof(HasResult));
        OnPropertyChanged(nameof(HasNoActions));
        OnPropertyChanged(nameof(HasPlannedActions));
        OnPropertyChanged(nameof(PlanStatusText));
        OnPropertyChanged(nameof(PlanGuidanceText));
        OnPropertyChanged(nameof(ShowLiveProgress));
    }
}

public partial class PlanReviewStepViewModel : ObservableObject
{
    private IPlanSafetyGuard _safetyGuard = new SuspiciousBatchPlanSafetyGuard();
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

    public IReadOnlyList<PlanActionTypeFilterOption> TypeFilters { get; } = PlanReviewFilterOptions.TypeFilters;
    public IReadOnlyList<PlanActionDecisionOption> DecisionFilters { get; } = PlanReviewFilterOptions.DecisionFilters;
    public ObservableCollection<PlanActionReasonFilterOption> ReasonFilters { get; } = [];

    public void ConfigurePlanSafety(PlanSafetyGuardOptions options)
    {
        _safetyGuard = new SuspiciousBatchPlanSafetyGuard(options);
        if (Review.HasPlan)
            SafetyWarningText = PlanReviewSafetyWarningProjector.Project(CurrentReviewSources(), _safetyGuard);
    }

    public void Load(PlanResultDto plan)
    {
        LoadCombined([new SyncPlanReviewSource(0, null, "Folder pair", plan)]);
    }

    public void LoadCombined(IReadOnlyList<SyncPlanReviewSource> sources)
    {
        Review.Load(sources);
        Plan = Review.Plans.Count == 1 ? Review.Plans[0].Plan : null;
        ClearActions();
        foreach (var action in Review.Actions)
            AddAction(action);
        _collapsedTreeFolders.Clear();
        ReloadReasonFilters();
        FilterText = null;
        TypeFilter = "All";
        ApprovalFilter = "All";
        ReasonFilter = "All";
        SafetyWarningText = PlanReviewSafetyWarningProjector.Project(sources, _safetyGuard);
        ExecutionBlockText = null;
        IsCheckingExecutionSafety = false;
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
        ReviewRows.Clear();
        _collapsedTreeFolders.Clear();
        SelectedReviewRow = null;
        ViewportReviewRow = null;
        SelectedDetails = null;
        FilterText = null;
        TypeFilter = null;
        ApprovalFilter = null;
        ReasonFilter = null;
        SafetyWarningText = null;
        ExecutionBlockText = null;
        IsCheckingExecutionSafety = false;
        _approvalRevision = 0;
        ReasonFilters.Clear();
        NotifyPlanStatsChanged();
    }

    public bool ApplyExecutionEvent(int planIndex, ActionEventDto ev)
    {
        if (string.IsNullOrWhiteSpace(ev.ActionId))
            return false;

        if (!_actionsByExecutionKey.TryGetValue(BuildExecutionKey(planIndex, ev.ActionId), out var action))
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

    public bool HasPlan => Review.HasPlan;
    public bool HasActions => Actions.Count > 0;
    public bool HasNoActions => HasPlan && Actions.Count == 0;
    public bool CanAdvance => HasPlan && !HasExecutionBlock && !IsCheckingExecutionSafety;
    public bool HasSafetyWarning => !string.IsNullOrWhiteSpace(SafetyWarningText);
    public bool HasExecutionBlock => !string.IsNullOrWhiteSpace(ExecutionBlockText);
    public int ApprovalRevision => _approvalRevision;
    public string PlanPath => Review.PlanPathDisplay;
    public string ReviewStatusText => !HasPlan
        ? ""
        : HasNoActions
            ? "No changes found."
            : "Review the planned actions before continuing.";
    public string ReviewGuidanceText => !HasPlan
        ? ""
        : HasNoActions
            ? "This run is already up to date. There is nothing to change or run."
            : "Choose which actions to include, then press Run to start.";
    public string RunDirectionText => Review.RunDirectionText;
    public PlanApprovalRequestDto? ToApprovalRequest() => Plan is null
        ? null
        : new PlanApprovalRequestDto(
            Plan.PlanPath,
            Actions.Select(a => new PlanActionApprovalDto(a.ActionId, a.Approval)).ToArray());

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
    public int ReportCount => CountType("Report");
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
        if (SelectedReviewRow is not FolderTreeHeaderRowViewModel header)
            return false;

        if (!header.IsExpanded)
            return false;

        _collapsedTreeFolders.Add(header.FolderKey);
        RebuildReviewRows(FilteredActions.ToArray());
        return true;
    }

    public bool ExpandSelectedFolderAndDescendants()
    {
        if (SelectedReviewRow is not FolderTreeHeaderRowViewModel header)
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

    public void ApplyApprovalToRows(IEnumerable<SyncPlanRowViewModel> rows, string approval)
    {
        if (string.IsNullOrWhiteSpace(approval))
            return;

        var normalizedApproval = string.Equals(approval, "Ignore", StringComparison.OrdinalIgnoreCase)
            ? "Ignore"
            : "Process";
        var actions = rows
            .Select(row => row.Action)
            .Where(action => action is not null)
            .Cast<PlanActionReviewViewModel>()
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

    partial void OnFilterTextChanged(string? value) => ApplyFilters();
    partial void OnTypeFilterChanged(string? value) => ApplyFilters();
    partial void OnApprovalFilterChanged(string? value) => ApplyFilters();
    partial void OnReasonFilterChanged(string? value) => ApplyFilters();
    partial void OnSafetyWarningTextChanged(string? value) => OnPropertyChanged(nameof(HasSafetyWarning));
    partial void OnExecutionBlockTextChanged(string? value)
    {
        OnPropertyChanged(nameof(HasExecutionBlock));
        OnPropertyChanged(nameof(CanAdvance));
    }

    partial void OnIsCheckingExecutionSafetyChanged(bool value) => OnPropertyChanged(nameof(CanAdvance));

    partial void OnSelectedReviewRowChanged(SyncPlanRowViewModel? value)
    {
        SelectedDetails = SyncDecisionDetailsViewModel.FromRow(value);
        OnPropertyChanged(nameof(CurrentReviewContextText));
        NotifyViewportHeaderPropertiesChanged();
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
        Review.Plans
            .Select(p => new SyncPlanReviewSource(
                p.PlanIndex,
                p.FolderPairId,
                p.FolderPairDisplayName,
                p.Plan))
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
        _approvalRevision++;
        OnPropertyChanged(nameof(ApprovalRevision));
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
        ReviewRows.Clear();

        RebuildTreeRows(actions);

        SelectedReviewRow = selectedKey?.Find(ReviewRows);
        UpdateDefaultViewportReviewRow();
    }

    private void RebuildTreeRows(IReadOnlyList<PlanActionReviewViewModel> actions)
    {
        foreach (var planActions in actions
            .GroupBy(a => new PlanReviewTreeKey(a.PlanIndex, a.PlanPath, a.LeftRoot, a.RightRoot))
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
            node.RelativeFolderPath);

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
            new FolderSummary(node.DirectActions, descendants, node.Children.Count),
            ToggleTreeFolder));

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

    private static string BuildExecutionKey(int planIndex, string actionId) =>
        $"{planIndex}\u001F{actionId}";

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
            CountIncludedType("Report"),
            IncludedBytes);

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
        OnPropertyChanged(nameof(ReportCount));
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

public partial class PlanActionReviewViewModel : ObservableObject
{
    private readonly string _fileName;
    private readonly string _parentPath;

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
        PlanIndex = identity?.PlanIndex ?? 0;
        PlanPath = identity?.PlanPath ?? "";
        FolderPairId = identity?.FolderPairId;
        FolderPairDisplayName = identity?.FolderPairDisplayName ?? "Folder pair";
        LeftRoot = identity?.LeftRoot ?? "";
        RightRoot = identity?.RightRoot ?? "";
        _fileName = GetFileName(action.RelativePath);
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
    public int PlanIndex { get; }
    public string PlanPath { get; }
    public string? FolderPairId { get; }
    public string FolderPairDisplayName { get; }
    public string LeftRoot { get; }
    public string RightRoot { get; }
    public string FileName => _fileName;
    public string ParentPath => _parentPath;
    public string LeftFullPath => LeftFileExists ? CombineForDisplay(LeftRoot, RelativePath) : "<not present>";
    public string RightFullPath => RightFileExists ? CombineForDisplay(RightRoot, RelativePath) : "<not present>";
    public string PlannedLeftFullPath => CombineForDisplay(LeftRoot, RelativePath);
    public string PlannedRightFullPath => CombineForDisplay(RightRoot, RelativePath);
    public string FileKindLabel => GetFileKindLabel(_fileName);
    public bool LeftFileExists => !string.Equals(Reason, "OnlyInRight", StringComparison.OrdinalIgnoreCase) &&
        !IsNameConflictOnSide("right");
    public bool RightFileExists => !string.Equals(Reason, "OnlyInLeft", StringComparison.OrdinalIgnoreCase) &&
        !IsNameConflictOnSide("left");
    public string LeftFileName => LeftFileExists ? _fileName : "";
    public string RightFileName => RightFileExists ? _fileName : "";
    public string LeftDetail => LeftFileExists ? _parentPath : "<not present>";
    public string RightDetail => RightFileExists ? _parentPath : "<not present>";
    public string ReviewFolderPathText => BuildReviewFolderPathText(LeftRoot, ParentPath);
    public string ReviewRightFolderPathText => BuildReviewFolderPathText(RightRoot, ParentPath);
    public long? LeftSizeBytes => LeftFileExists ? ExpectedSizeBytes : null;
    public long? RightSizeBytes => !RightFileExists
        ? null
        : !LeftFileExists
            ? ExpectedSizeBytes
            : ExpectedDestinationSizeBytes;
    public string LeftSubtext => BuildSideSubtext(LeftDetail, LeftSizeBytes);
    public string RightSubtext => BuildSideSubtext(RightDetail, RightSizeBytes);
    public string LeftSizeText => FormatDisplayBytes(LeftSizeBytes);
    public string RightSizeText => FormatDisplayBytes(RightSizeBytes);
    public string ReasonLabel => ToReasonLabel(Reason);
    public string ReasonHoverInfoText => BuildReasonHoverInfoText();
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

    public string BuildHoverInfoText(string containingFolderDisplayName)
    {
        var decision = IsIncluded ? "Included in this run" : "Skipped for this run";
        var containing = string.IsNullOrWhiteSpace(containingFolderDisplayName)
            ? (string.IsNullOrWhiteSpace(ParentPath) ? "Root folder" : ParentPath)
            : containingFolderDisplayName;

        var sourceStatus = LeftFileExists ? "" : $"{Environment.NewLine}Source status: not present";
        var targetStatus = RightFileExists ? "" : $"{Environment.NewLine}Target status: not present";

        return
            $"{FileName}{Environment.NewLine}" +
            $"Containing folder: {containing}{Environment.NewLine}{Environment.NewLine}" +
            $"Decision: {decision}{Environment.NewLine}" +
            $"Planned action: {OperationLabel}{Environment.NewLine}" +
            $"Reason: {ReasonLabel}{Environment.NewLine}{Environment.NewLine}" +
            $"Source: {PlannedLeftFullPath}{sourceStatus}{Environment.NewLine}" +
            $"Target: {PlannedRightFullPath}{targetStatus}";
    }

    private string BuildReasonHoverInfoText()
    {
        var explanation = Reason switch
        {
            "OnlyInLeft" =>
                "This file exists on the left/source side, but no matching file was found on the right/destination side.",
            "OnlyInRight" =>
                "This file exists on the right/destination side, but no matching file was found on the left/source side.",
            "Different" =>
                "This file exists on both sides, but the compare step found that the two versions are different.",
            "Unstable" =>
                "This file changed while AegisSync was scanning it, so it is not safe to treat the scan result as stable.",
            "NameConflict" =>
                string.IsNullOrWhiteSpace(Message)
                    ? ManifestNameConflictClassifier.BaseMessage
                    : Message,
            "Same" =>
                "This file appears to match on both sides. It is shown because the current plan includes verification or reporting for matching files.",
            _ =>
                $"The compare step classified this file as: {ReasonLabel}."
        };

        var consequence = Reason switch
        {
            "OnlyInRight" when string.Equals(Type, "Report", StringComparison.OrdinalIgnoreCase) =>
                "In a left-to-right run, AegisSync does not delete destination-only files by default; this is reported for review.",
            "OnlyInRight" =>
                "AegisSync will not modify the left/source side for this reason.",
            "Unstable" =>
                "Review or rerun the plan after the file stops changing.",
            "NameConflict" =>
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
            Message);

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
        ExecutionState = ev.ToState;
        ExecutionMessage = ev.Message;
        ExecutionRelativePath = ev.RelativePath;
    }

    private void NotifyExecutionStateChanged()
    {
        OnPropertyChanged(nameof(HasExecutionState));
        OnPropertyChanged(nameof(ExecutionStateText));
        OnPropertyChanged(nameof(ExecutionStateTone));
        OnPropertyChanged(nameof(ExecutionToolTip));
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

public sealed record PlanActionTypeFilterOption(string Value, string Label);

public sealed record PlanActionDecisionOption(string Value, string Label);

public sealed record PlanActionReasonFilterOption(string Value, string Label);
