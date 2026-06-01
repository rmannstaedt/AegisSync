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
        RunAsync(pair, retainedIssues: null, ct);

    public async Task RunAsync(
        WizardPair pair,
        IReadOnlyList<PreflightIssueDto>? retainedIssues,
        CancellationToken ct = default)
    {
        IsRunning = true;
        ErrorMessage = null;
        Issues.Clear();
        if (retainedIssues is not null)
        {
            foreach (var issue in retainedIssues)
                Issues.Add(issue);
        }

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
            ScanResultDto? knownEmptyRightManifest = null;

            if (hash && pair.SyncMode == SyncMode.OneWayLeftToRight)
            {
                knownEmptyRightManifest = await TryRunEmptyDestinationCapacityGateAsync(pair, ct);
            }

            LeftManifest = await RunScanStepAsync(
                "Source scan",
                pair.LeftPath,
                hash,
                allowMissingAsEmpty: false,
                "Scanning left side...",
                ct);

            RightManifest = knownEmptyRightManifest ?? await RunScanStepAsync(
                    "Destination scan",
                    pair.RightPath,
                    hash,
                    allowMissingAsEmpty: true,
                    "Scanning right side...",
                    ct);

            PlanResult = await RunPlanStepAsync(pair, LeftManifest, RightManifest, ct);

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

    private static string FormatCount(long count, string singular, string plural) =>
        $"{count:N0} {(count == 1 ? singular : plural)}";

    private async Task<ScanResultDto?> TryRunEmptyDestinationCapacityGateAsync(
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
                ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return rightSizing;
        }

        if (leftSizing.ErrorCount > 0 || leftSizing.TotalBytes <= 0)
            return rightSizing;

        await RunEmptyDestinationCapacityPreflightAsync(pair, leftSizing.TotalBytes, ct);
        return rightSizing;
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
        CancellationToken ct)
    {
        try
        {
            StatusMessage = status;
            var task = await _client.StartScanTaskAsync(
                new ScanRequestDto(folder, hash, allowMissingAsEmpty),
                ct);
            return (await WaitForTaskAsync(task, status, ct)).ScanResult
                ?? throw new InvalidOperationException($"{operation} completed without a result.");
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
            StatusMessage =
                $"{stage} {FormatCount(progress.FilesProcessed, "file", "files")}, " +
                $"{FormatCount(progress.BytesProcessed, "byte", "bytes")}, " +
                $"{FormatCount(progress.ErrorCount, "error", "errors")}";
        }
        else
        {
            StatusMessage = stage;
        }
    }

    partial void OnStatusMessageChanged(string? value) =>
        OnPropertyChanged(nameof(DisplayStatusText));

    partial void OnErrorMessageChanged(string? value)
    {
        OnPropertyChanged(nameof(HasErrorMessage));
        OnPropertyChanged(nameof(DisplayStatusText));
        OnPropertyChanged(nameof(ErrorSummaryText));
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
    private IPlanSafetyGuard _safetyGuard = new SuspiciousBatchPlanSafetyGuard();
    private bool _suspendActionFilterRefresh;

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

    public IReadOnlyList<PlanActionTypeFilterOption> TypeFilters { get; } =
    [
        new("All", "All"),
        new("CopyNew", "Copy new"),
        new("CopyOverwrite", "Overwrite"),
        new("Verify", "Verify"),
        new("Report", "Report only")
    ];
    public IReadOnlyList<PlanActionDecisionOption> DecisionFilters { get; } =
    [
        new("All", "All decisions"),
        new("Process", "Include (process)"),
        new("Ignore", "Skip (ignore)")
    ];
    public ObservableCollection<PlanActionReasonFilterOption> ReasonFilters { get; } = [];

    public void ConfigurePlanSafety(PlanSafetyGuardOptions options)
    {
        _safetyGuard = new SuspiciousBatchPlanSafetyGuard(options);
        if (Review.HasPlan)
            SafetyWarningText = BuildSafetyWarning(CurrentReviewSources());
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
        SafetyWarningText = BuildSafetyWarning(sources);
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
        : $"Showing {FilteredCount:N0} of {FormatCount(AllCount, "action", "actions")}  ·  data≈{FormatDisplayBytes(FilteredBytes)}  ·  include={ProcessCount:N0}  ·  skip={IgnoreCount:N0}";
    public string ExecutionSummary => !HasPlan
        ? ""
        : HasNoActions
            ? "Nothing will be run because no changes were found."
            : $"Ready to run: {FormatCount(IncludedActionCount, "included action", "included actions")}, {FormatCount(SkippedActionCount, "skipped action", "skipped actions")}, data≈{FormatDisplayBytes(IncludedBytes)}.";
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

    private string? BuildSafetyWarning(IReadOnlyList<SyncPlanReviewSource> sources)
    {
        var warnings = sources
            .Select(source => new
            {
                source.FolderPairDisplayName,
                Warning = BuildSafetyWarning(source.Plan)
            })
            .Where(item => !string.IsNullOrWhiteSpace(item.Warning))
            .Select(item => sources.Count == 1
                ? item.Warning!
                : $"{item.FolderPairDisplayName}: {item.Warning}")
            .ToArray();

        return warnings.Length == 0 ? null : string.Join(Environment.NewLine, warnings);
    }

    private string? BuildSafetyWarning(PlanResultDto plan)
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

        var assessment = _safetyGuard.Assess(syncPlan);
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
        Approval = ParseOrDefault(action.Approval, PlanActionApproval.Process),
        Message = action.Message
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
                a.ActionId.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                a.FolderPairDisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                a.ParentPath.Contains(needle, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(TypeFilter) && TypeFilter != "All")
            query = query.Where(a => string.Equals(a.Type, TypeFilter, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(ApprovalFilter) && ApprovalFilter != "All")
            query = query.Where(a => string.Equals(a.Approval, ApprovalFilter, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(ReasonFilter) && ReasonFilter != "All")
            query = query.Where(a => string.Equals(a.Reason, ReasonFilter, StringComparison.OrdinalIgnoreCase));

        FilteredActions.Clear();
        var filtered = query.ToArray();

        foreach (var action in filtered)
            FilteredActions.Add(action);
        RebuildReviewRows(filtered);
        NotifyPlanStatsChanged();
    }

    private void RebuildReviewRows(IReadOnlyList<PlanActionReviewViewModel> actions)
    {
        var selectedKey = ReviewRowSelectionKey.From(SelectedReviewRow);
        ReviewRows.Clear();

        RebuildTreeRows(actions);

        SelectedReviewRow = selectedKey?.Find(ReviewRows);
        UpdateDefaultViewportReviewRow();
    }

    private void RebuildTreeRows(IReadOnlyList<PlanActionReviewViewModel> actions)
    {
        foreach (var planActions in actions
            .GroupBy(a => new PlanTreeKey(a.PlanIndex, a.PlanPath, a.LeftRoot, a.RightRoot))
            .OrderBy(g => g.Key.PlanIndex))
        {
            var root = BuildTree(planActions.Key, planActions);
            AddTreeNodeRows(root);
        }
    }

    private TreeFolderNode BuildTree(PlanTreeKey key, IEnumerable<PlanActionReviewViewModel> actions)
    {
        var root = new TreeFolderNode(key, "", 0);
        var nodes = new Dictionary<string, TreeFolderNode>(StringComparer.OrdinalIgnoreCase)
        {
            [""] = root
        };

        foreach (var action in actions.OrderBy(a => a.RelativePath, StringComparer.OrdinalIgnoreCase))
        {
            var parentPath = NormalizeFolderPath(action.ParentPath);
            var node = EnsureNode(key, nodes, parentPath);
            node.DirectActions.Add(action);
        }

        return root;
    }

    private static TreeFolderNode EnsureNode(
        PlanTreeKey key,
        IDictionary<string, TreeFolderNode> nodes,
        string relativeFolderPath)
    {
        if (nodes.TryGetValue(relativeFolderPath, out var existing))
            return existing;

        var parentPath = GetParentFolderPath(relativeFolderPath);
        var parent = EnsureNode(key, nodes, parentPath);
        var node = new TreeFolderNode(key, relativeFolderPath, parent.Depth + 1);
        nodes[relativeFolderPath] = node;
        parent.Children.Add(node);
        return node;
    }

    private void AddTreeNodeRows(TreeFolderNode node)
    {
        var descendants = node.AllActions().ToArray();
        var isExpanded = !_collapsedTreeFolders.Contains(node.FolderKey);
        var displayName = FormatTreeFolderDisplayName(node);
        var contextText = FormatFolderContextText(node.PlanKey.LeftRoot, node.PlanKey.RightRoot, node.RelativeFolderPath);

        ReviewRows.Add(new FolderTreeHeaderRowViewModel(
            node.FolderKey,
            node.RelativeFolderPath,
            displayName,
            contextText,
            FormatReviewFolderPathText(node.PlanKey.LeftRoot, node.RelativeFolderPath),
            FormatReviewFolderPathText(node.PlanKey.RightRoot, node.RelativeFolderPath),
            node.Depth,
            isExpanded,
            new FolderSummary(node.DirectActions, descendants, node.Children.Count),
            ToggleTreeFolder));

        if (!isExpanded)
            return;

        AddDirectFileRows(node, displayName);
        AddChildFolderRows(node);
    }

    private void AddChildFolderRows(TreeFolderNode node)
    {
        foreach (var child in node.Children.OrderBy(c => c.RelativeFolderPath, StringComparer.OrdinalIgnoreCase))
            AddTreeNodeRows(child);
    }

    private void AddDirectFileRows(TreeFolderNode node, string containingFolderDisplayName)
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

    private static string FormatTreeFolderDisplayName(TreeFolderNode node)
    {
        if (!string.IsNullOrWhiteSpace(node.RelativeFolderPath))
        {
            var segment = node.RelativeFolderPath.Split('/').LastOrDefault();
            return string.IsNullOrWhiteSpace(segment) ? node.RelativeFolderPath : segment;
        }

        var rootName = GetRootFolderName(node.PlanKey.LeftRoot);
        return string.IsNullOrWhiteSpace(rootName) ? "Root folder" : rootName;
    }

    private static string GetRootFolderName(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";

        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? trimmed : name;
    }

    private static string FormatFolderDisplayName(string relativeFolderPath) =>
        string.IsNullOrWhiteSpace(relativeFolderPath)
            ? "Root folder"
            : relativeFolderPath.Replace('/', Path.DirectorySeparatorChar);

    private static string FormatFolderContextText(string leftRoot, string rightRoot, string relativeFolderPath)
    {
        var left = CombineForDisplay(leftRoot, relativeFolderPath);
        var right = CombineForDisplay(rightRoot, relativeFolderPath);

        return string.IsNullOrWhiteSpace(right)
            ? left
            : $"{left} -> {right}";
    }

    private static string FormatReviewFolderPathText(string leftRoot, string relativeFolderPath)
    {
        var rootName = GetRootFolderName(leftRoot);
        var relative = relativeFolderPath.Replace('/', Path.DirectorySeparatorChar);

        if (string.IsNullOrWhiteSpace(relative))
            return string.IsNullOrWhiteSpace(rootName) ? "Root folder" : rootName;

        return string.IsNullOrWhiteSpace(rootName)
            ? relative
            : Path.Combine(rootName, relative);
    }

    private static string CombineForDisplay(string root, string relativeFolderPath)
    {
        if (string.IsNullOrWhiteSpace(root))
            return relativeFolderPath.Replace('/', Path.DirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(relativeFolderPath))
            return root;

        return Path.Combine(root, relativeFolderPath.Replace('/', Path.DirectorySeparatorChar));
    }

    private static string NormalizeFolderPath(string folderPath) =>
        string.IsNullOrWhiteSpace(folderPath)
            ? ""
            : folderPath.Replace('\\', '/').Trim('/');

    private static string GetParentFolderPath(string relativeFolderPath)
    {
        var normalized = NormalizeFolderPath(relativeFolderPath);
        if (string.IsNullOrWhiteSpace(normalized))
            return "";

        var index = normalized.LastIndexOf('/');
        return index < 0 ? "" : normalized[..index];
    }

    private int CountType(string type) =>
        Actions.Count(a => string.Equals(a.Type, type, StringComparison.OrdinalIgnoreCase));

    private int CountIncludedType(string type) =>
        Actions.Count(a => a.IsIncluded && string.Equals(a.Type, type, StringComparison.OrdinalIgnoreCase));

    private string BuildSummaryText()
    {
        var decisionText = SkippedActionCount > 0
            ? $"  ·  {IncludedActionCount:N0} included  ·  {SkippedActionCount:N0} skipped"
            : "";

        return $"{FormatCount(AllCount, "action", "actions")}{decisionText}  ·  " +
            $"Copy new={CountIncludedType("CopyNew"):N0}  ·  " +
            $"Overwrite={CountIncludedType("CopyOverwrite"):N0}  ·  " +
            $"Verify={CountIncludedType("Verify"):N0}  ·  " +
            $"Report={CountIncludedType("Report"):N0}  ·  " +
            $"data≈{FormatDisplayBytes(IncludedBytes)}";
    }

    private string BuildSummaryToolTip()
    {
        var lines = new List<string>
        {
            $"Included action data total: {FormatDisplayBytes(IncludedBytes)}.",
            "This is the total across all selected folder pairs; it is not a single-drive free-space requirement.",
            "Sizes use the file-manager convention: 1 GB = 1024 MB.",
            "",
            "Included copy data by destination drive:"
        };

        var groups = Actions
            .Where(a => a.IsIncluded && IsCopyAction(a))
            .GroupBy(a => DestinationDriveLabel(a.RightRoot), StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                Destination = g.Key,
                Count = g.Count(),
                Bytes = g.Sum(a => a.ExpectedSizeBytes ?? 0L),
                Roots = g.Select(a => a.RightRoot)
                    .Where(root => !string.IsNullOrWhiteSpace(root))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToArray()
            })
            .ToArray();

        if (groups.Length == 0)
        {
            lines.Add("None. No included copy-new or overwrite actions are currently selected.");
            return string.Join(Environment.NewLine, lines);
        }

        foreach (var group in groups)
        {
            var roots = group.Roots.Length == 0
                ? ""
                : $" ({string.Join(", ", group.Roots)})";
            lines.Add($"{group.Destination} - {FormatDisplayBytes(group.Bytes)} across {FormatCount(group.Count, "copy action", "copy actions")}{roots}.");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static bool IsCopyAction(PlanActionReviewViewModel action) =>
        string.Equals(action.Type, "CopyNew", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(action.Type, "CopyOverwrite", StringComparison.OrdinalIgnoreCase);

    private static string DestinationDriveLabel(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
            return "Unknown destination";

        try
        {
            var drive = Path.GetPathRoot(root);
            return string.IsNullOrWhiteSpace(drive) ? root : drive;
        }
        catch (ArgumentException)
        {
            return root;
        }
    }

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

    private static string FormatCount(long count, string singular, string plural) =>
        $"{count:N0} {(count == 1 ? singular : plural)}";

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

    private sealed record PlanTreeKey(
        int PlanIndex,
        string PlanPath,
        string LeftRoot,
        string RightRoot);

    private sealed record ReviewRowSelectionKey(
        SyncPlanRowKind Kind,
        string PlanPath,
        string ActionId,
        string RelativePath,
        string ContextText)
    {
        public static ReviewRowSelectionKey? From(SyncPlanRowViewModel? row)
        {
            if (row is null)
                return null;

            if (row.Action is { } action)
            {
                return new ReviewRowSelectionKey(
                    row.Kind,
                    action.PlanPath,
                    action.ActionId,
                    row.RelativePath,
                    "");
            }

            return new ReviewRowSelectionKey(
                row.Kind,
                "",
                "",
                row.RelativePath,
                row.FolderContextText);
        }

        public SyncPlanRowViewModel? Find(IEnumerable<SyncPlanRowViewModel> rows) =>
            rows.FirstOrDefault(Matches);

        private bool Matches(SyncPlanRowViewModel row)
        {
            if (row.Kind != Kind)
                return false;

            if (row.Action is { } action)
            {
                return string.Equals(action.PlanPath, PlanPath, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(action.ActionId, ActionId, StringComparison.OrdinalIgnoreCase);
            }

            return string.Equals(row.RelativePath, RelativePath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(row.FolderContextText, ContextText, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class TreeFolderNode
    {
        public TreeFolderNode(PlanTreeKey planKey, string relativeFolderPath, int depth)
        {
            PlanKey = planKey;
            RelativeFolderPath = relativeFolderPath;
            Depth = depth;
            FolderKey = $"{planKey.PlanIndex}|{planKey.PlanPath}|{relativeFolderPath}";
        }

        public PlanTreeKey PlanKey { get; }
        public string RelativeFolderPath { get; }
        public int Depth { get; }
        public string FolderKey { get; }
        public List<TreeFolderNode> Children { get; } = [];
        public List<PlanActionReviewViewModel> DirectActions { get; } = [];

        public IEnumerable<PlanActionReviewViewModel> AllActions()
        {
            foreach (var action in DirectActions)
                yield return action;

            foreach (var child in Children)
            {
                foreach (var action in child.AllActions())
                    yield return action;
            }
        }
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

        return
            $"{FileName}{Environment.NewLine}" +
            $"Containing folder: {containing}{Environment.NewLine}{Environment.NewLine}" +
            $"Decision: {decision}{Environment.NewLine}" +
            $"Planned action: {OperationLabel}{Environment.NewLine}" +
            $"Reason: {ReasonLabel}{Environment.NewLine}{Environment.NewLine}" +
            $"Source: {LeftFullPath}{Environment.NewLine}" +
            $"Target: {RightFullPath}";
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
