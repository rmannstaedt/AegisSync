namespace AegisSync.Presentation;

// One job's detail view. Holds the current status snapshot and exposes pause/resume/cancel
// commands. Tabs (summary / actions / events / report) are projected through the same view
// model by the WPF view.
public partial class JobDetailsViewModel : ObservableObject
{
    private readonly IOrchestratorControlClient _client;
    private readonly IFileOpener? _fileOpener;
    private readonly Dictionary<string, int> _groupLastEventIndexes = new(StringComparer.Ordinal);
    private bool _observedLiveRunInCurrentLoad;
    private string? _notifiedTerminalRunId;

    [ObservableProperty]
    private string? _runId;

    [ObservableProperty]
    private JobStatusDto? _status;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private WizardTaskDto? _deepVerificationTask;

    private string? _deepVerificationDisplayName;

    public ObservableCollection<ActionEventDto> Events { get; } = [];
    public ObservableCollection<RunActionEventRowViewModel> LiveFileEvents { get; } = [];
    public ObservableCollection<JobGroupChildRowViewModel> GroupChildren { get; } = [];
    public event EventHandler<string>? RunAgainRequested;
    public event EventHandler<string>? ReviewPlanRequested;
    public event EventHandler<string>? RunDetailsRequested;
    public event EventHandler? LiveFileEventsChanged;
    public event EventHandler? LiveRunTerminalStatusReached;
    public Func<CancellationToken, Task<bool>>? BeforeUserActionAsync { get; set; }

    private readonly Dictionary<string, RunActionEventRowViewModel> _liveFileEventsByKey = new(StringComparer.Ordinal);

    [ObservableProperty]
    private RunReport? _report;

    [ObservableProperty]
    private int _lastEventIndex;

    [ObservableProperty]
    private string? _jobFolder;     // populated from the job list; used by Open-folder.

    [ObservableProperty]
    private string? _reportFilePath;

    [ObservableProperty]
    private bool _playCompletionSounds = true;

    public JobDetailsViewModel(IOrchestratorControlClient client, IFileOpener? fileOpener = null)
    {
        _client = client;
        _fileOpener = fileOpener;
    }

    public async Task LoadAsync(string runId, CancellationToken ct = default)
    {
        RunId = runId;
        IsGroup = false;
        IsDeepVerification = false;
        DeepVerificationTask = null;
        _deepVerificationDisplayName = null;
        GroupChildren.Clear();
        _groupLastEventIndexes.Clear();
        Events.Clear();
        ClearLiveFileEvents();
        LastEventIndex = 0;
        Report = null;
        ReportFilePath = null;
        ResetTerminalNotificationTracking();
        NotifyStatusProjectionChanged();
        await RefreshAsync(ct);
    }

    public async Task LoadGroupAsync(string groupId, CancellationToken ct = default)
    {
        RunId = groupId;
        IsGroup = true;
        IsDeepVerification = false;
        DeepVerificationTask = null;
        _deepVerificationDisplayName = null;
        Events.Clear();
        ClearLiveFileEvents();
        _groupLastEventIndexes.Clear();
        LastEventIndex = 0;
        Report = null;
        ReportFilePath = null;
        ResetTerminalNotificationTracking();
        NotifyStatusProjectionChanged();
        await RefreshAsync(ct);
    }

    public async Task LoadDeepVerificationAsync(
        string taskId,
        string? displayName = null,
        CancellationToken ct = default)
    {
        RunId = taskId;
        IsGroup = false;
        IsDeepVerification = true;
        _deepVerificationDisplayName = displayName;
        Status = null;
        Events.Clear();
        ClearLiveFileEvents();
        _groupLastEventIndexes.Clear();
        GroupChildren.Clear();
        LastEventIndex = 0;
        Report = null;
        JobFolder = null;
        ReportFilePath = null;
        ResetTerminalNotificationTracking();
        NotifyStatusProjectionChanged();
        await RefreshAsync(ct);
    }

    public void Clear()
    {
        RunId = null;
        Status = null;
        IsGroup = false;
        IsDeepVerification = false;
        DeepVerificationTask = null;
        _deepVerificationDisplayName = null;
        Events.Clear();
        ClearLiveFileEvents();
        _groupLastEventIndexes.Clear();
        GroupChildren.Clear();
        LastEventIndex = 0;
        Report = null;
        JobFolder = null;
        ReportFilePath = null;
        ErrorMessage = null;
        ResetTerminalNotificationTracking();
        NotifyStatusProjectionChanged();
    }

    [RelayCommand(CanExecute = nameof(HasRunId))]
    public async Task RefreshUserActionAsync(CancellationToken ct = default)
    {
        if (!await PrepareUserActionAsync(ct))
            return;

        await RefreshAsync(ct);
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (RunId is null) return;
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            if (IsDeepVerification)
            {
                await RefreshDeepVerificationAsync(ct);
                return;
            }

            if (IsGroup)
            {
                var group = await _client.GetJobGroupAsync(RunId, ct);
                GroupChildren.Clear();
                if (group is null)
                {
                    Status = null;
                    ErrorMessage = "Job group was not found.";
                }
                else
                {
                    foreach (var child in group.Children)
                        GroupChildren.Add(new JobGroupChildRowViewModel(child));
                    var childStatuses = await RefreshGroupChildrenAsync(group, ct);
                    Status = ToStatus(group, childStatuses);
                    ApplyGroupArtifactPaths(group);
                }
                return;
            }

            Status = await _client.GetJobAsync(RunId, ct);
            if (Status is null)
            {
                Report = null;
                return;
            }

            var newEvents = await _client.GetEventsAsync(RunId, since: LastEventIndex, ct);
            foreach (var ev in newEvents)
            {
                Events.Add(ev);
                UpsertLiveFileEvent(RunId, ev);
            }
            LastEventIndex += newEvents.Count;
            if (newEvents.Count > 0)
                NotifyStatusProjectionChanged();

            if (Status is not null && JobStatuses.IsTerminal(Status.Status))
            {
                Report = await _client.GetReportAsync(RunId, ct);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
        PauseCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanPause))]
    public async Task PauseAsync(CancellationToken ct = default)
    {
        if (RunId is null) return;
        if (!await PrepareUserActionAsync(ct))
            return;

        if (IsGroup)
            await _client.PauseGroupAsync(RunId, ct);
        else
            await _client.PauseAsync(RunId, ct);
        await RefreshAsync(ct);
    }

    [RelayCommand(CanExecute = nameof(CanResume))]
    public async Task ResumeAsync(CancellationToken ct = default)
    {
        if (RunId is null) return;
        if (!await PrepareUserActionAsync(ct))
            return;

        if (IsGroup)
            await _client.ResumeGroupAsync(RunId, ct);
        else
            await _client.ResumeAsync(RunId, ct);
        await RefreshAsync(ct);
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    public async Task CancelAsync(CancellationToken ct = default)
    {
        if (RunId is null) return;
        if (!await PrepareUserActionAsync(ct))
            return;

        if (IsDeepVerification)
        {
            DeepVerificationTask = await _client.CancelWizardTaskAsync(RunId, ct);
            NotifyStatusProjectionChanged();
            return;
        }

        if (IsGroup)
            await _client.CancelGroupAsync(RunId, ct);
        else
            await _client.CancelAsync(RunId, ct);
        await RefreshAsync(ct);
    }

    public bool HasRunId => RunId is not null;

    [ObservableProperty]
    private bool _isGroup;

    [ObservableProperty]
    private bool _isDeepVerification;

    public bool CanPause => !IsDeepVerification && Status is { } s && !JobStatuses.IsTerminal(s.Status) && !s.IsPaused;
    public bool CanResume => !IsDeepVerification && Status is { IsPaused: true };
    public bool CanCancel => IsDeepVerification
        ? DeepVerificationTask is { Status: "Queued" or "Running" or "Cancelling" }
        : Status is { } s && !JobStatuses.IsTerminal(s.Status);
    public bool CanRunAgain => !IsDeepVerification && !string.IsNullOrWhiteSpace(RunId);
    public bool CanReviewPlan => !IsDeepVerification && !string.IsNullOrWhiteSpace(RunId);
    public bool CanOpenRunDetails => !IsDeepVerification && !string.IsNullOrWhiteSpace(RunId);
    public string OpenJobFolderButtonText => IsGroup ? "Open artifact folders" : "Open artifact folder";
    public string OpenReportButtonText => IsGroup ? "Open report folder" : "Open report";

    public bool IsRunning => IsDeepVerification
        ? DeepVerificationTask is { Status: "Queued" or "Running" or "Cancelling" }
        : Status is { } s && !JobStatuses.IsTerminal(s.Status);
    public bool HasProgress => IsDeepVerification
        ? DeepVerificationTask is not null
        : Status is { TotalActions: > 0 };
    public bool IsProgressIndeterminate => IsDeepVerification
        ? IsRunning &&
          HasProgress &&
          ProgressPercent <= 0 &&
          DeepVerificationTask?.Progress.TotalBytesExpected is null or <= 0
        : IsRunning &&
          HasProgress &&
          ProgressPercent <= 0 &&
          ActiveActions > 0;
    public bool HasTransferProgress => !IsDeepVerification && Status?.ExecutionProgress is { TotalCopyBytes: > 0 };
    public bool HasEvents => Events.Count > 0;
    public bool HasLiveFileEvents => LiveFileEvents.Count > 0;
    public int CompletedActions => IsDeepVerification
        ? DeepVerificationTask is { Status: "Succeeded" or "Failed" or "Cancelled" } ? 1 : 0
        : Status is null
        ? 0
        : Status.Finalized + Status.Skipped + Status.Failed + Status.VerificationFailed;
    public int ActiveActions => IsDeepVerification
        ? IsRunning ? 1 : 0
        : Status is null
        ? 0
        : Status.CopyingToStaging + Status.DestinationVerifying + Status.Finalizing;
    public int PendingActions => IsDeepVerification
        ? DeepVerificationTask is { Status: "Queued" } ? 1 : 0
        : Status is null
        ? 0
        : Math.Max(0, Status.TotalActions - CompletedActions - ActiveActions);
    public double ProgressPercent => IsDeepVerification
        ? DeepVerificationProgressPercent()
        : Status is not { TotalActions: > 0 } status
        ? 0
        : HashProofProgressPercent(status) is { } hashProgress
        ? hashProgress
        : Math.Clamp(CompletedActions / (double)status.TotalActions * 100.0, 0.0, 100.0);
    public string StatusText => IsDeepVerification
        ? $"Status: {DisplayDeepVerificationStatus(DeepVerificationTask)}"
        : Status is null
        ? RunId is null
            ? "Status: no job selected"
            : "Status: waiting for orchestrator to start this run"
        : $"Status: {DisplayRunOutcome(Status)}";
    public string DisplayNameText => IsDeepVerification
        ? string.IsNullOrWhiteSpace(_deepVerificationDisplayName)
            ? "Deep verification"
            : $"Deep verification - {_deepVerificationDisplayName}"
        : Status is { DisplayName: { Length: > 0 } name }
        ? name
        : RunId is null
            ? "No job selected"
            : IsGroup
                ? "Job group"
                : "Unnamed job";
    public string RunIdText => string.IsNullOrWhiteSpace(RunId)
        ? ""
        : IsDeepVerification
            ? $"Task id: {RunId}"
        : $"Run id: {RunId}";
    public string LastUpdatedText => IsDeepVerification
        ? DeepVerificationLastUpdatedText()
        : "";
    public bool HasLastUpdatedText => !string.IsNullOrWhiteSpace(LastUpdatedText);
    public string ProgressText => IsDeepVerification
        ? DeepVerificationProgressText()
        : Status is null
        ? RunId is null ? "" : "Waiting for live run status..."
        : IsGroup
            ? HasGroupActionProgress
                ? $"{CompletedActions:N0} of {FormatCount(Status.TotalActions, "job action", "job actions")} complete"
                : $"{Status.Finalized:N0} of {FormatCount(Status.TotalActions, "folder-pair run", "folder-pair runs")} complete"
            : $"{CompletedActions:N0} of {FormatCount(Status.TotalActions, "job action", "job actions")} complete ({ProgressPercent:N0}%)";
    public string PipelineText => IsDeepVerification
        ? DeepVerificationStageText()
        : Status is null
        ? ""
        : IsGroup
            ? HasGroupActionProgress
                ? $"Pending={PendingActions:N0}  Copying={Status.CopyingToStaging:N0}  Verifying={Status.DestinationVerifying:N0}  Finishing={Status.Finalizing:N0}  Finalized={Status.Finalized:N0}  Skipped={Status.Skipped:N0}  Failed={Status.Failed:N0}  Verification failed={Status.VerificationFailed:N0}"
                : $"Running={Status.CopyingToStaging + Status.Finalizing:N0}  Complete={Status.Finalized:N0}"
            : $"Pending={PendingActions:N0}  Copying={Status.CopyingToStaging:N0}  Verifying={Status.DestinationVerifying:N0}  Finishing={Status.Finalizing:N0}  Finalized={Status.Finalized:N0}  Skipped={Status.Skipped:N0}  Failed={Status.Failed:N0}  Verification failed={Status.VerificationFailed:N0}";
    public string TransferProgressText => Status?.ExecutionProgress is not { TotalCopyBytes: > 0 } progress
        ? ""
        : FormatTransferProgress(progress, Status.IsPaused);
    public string LatestActivityText => IsDeepVerification
        ? DeepVerificationActivityText()
        : Status is { } status && JobStatuses.IsTerminal(status.Status)
        ? ""
        : Events.LastOrDefault() is { } latest
        ? $"Latest: {DisplayEventSubject(latest)} {DisplayState(latest.ToState)} - {DisplayMessage(latest.ToState, latest.Message)}"
        : IsGroup
            ? "Latest: waiting for job activity..."
            : RunId is null
                ? "Latest: no action events yet."
                : "Latest: waiting for file activity...";
    public bool HasLatestActivity => !string.IsNullOrWhiteSpace(LatestActivityText);
    public bool HasTerminalStatus => !string.IsNullOrWhiteSpace(TerminalStatusText);
    public bool IsTerminalFailure => Status is { } status && JobStatuses.IsTerminal(status.Status) && IsFailedOutcome(status);
    public bool IsTerminalSuccess => Status is { } status && status.Status == JobStatus.Completed && !HasFailureCounts(status);
    public string TerminalStatusText => Status is not { } status || !JobStatuses.IsTerminal(status.Status)
        ? ""
        : IsFailedOutcome(status)
            ? FormatFailedTerminalStatus(status)
            : status.Status == JobStatus.Completed
                ? FormatSuccessfulTerminalStatus(status)
                : "";

    private bool HasGroupActionProgress =>
        IsGroup &&
        GroupChildren.Count > 0 &&
        Status is { TotalActions: > 0 } &&
        Status.TotalActions != GroupChildren.Count;

    private static double? HashProofProgressPercent(JobStatusDto status)
    {
        if (status.ExecutionProgress is not { } progress)
            return null;

        var totalCopyBytes = Math.Max(0, progress.TotalCopyBytes);
        var totalVerifyBytes = Math.Max(0, progress.TotalVerifyBytes);
        var totalBytes = totalCopyBytes + totalVerifyBytes;
        if (totalBytes <= 0)
            return null;

        var hashedBytes = Math.Clamp(progress.CopiedBytes, 0, totalCopyBytes) +
            Math.Clamp(progress.VerifiedBytes, 0, totalVerifyBytes);
        return Math.Clamp(hashedBytes / (double)totalBytes * 100.0, 0.0, 100.0);
    }

    private double DeepVerificationProgressPercent()
    {
        if (DeepVerificationTask is null)
            return 0.0;

        if (DeepVerificationTask.Status is "Succeeded" or "Failed" or "Cancelled")
            return 100.0;

        var totalBytes = DeepVerificationTask.Progress.TotalBytesExpected.GetValueOrDefault();
        if (totalBytes <= 0)
            return 0.0;

        return Math.Clamp(DeepVerificationTask.Progress.BytesProcessed / (double)totalBytes * 100.0, 0.0, 100.0);
    }

    private static string DisplayDeepVerificationStatus(WizardTaskDto? task)
    {
        if (task is null)
            return "waiting for task status";

        if (string.Equals(task.Status, "Succeeded", StringComparison.OrdinalIgnoreCase))
        {
            return task.DeepVerificationResult is { Problems: > 0 }
                ? "Problems found"
                : "Verified";
        }

        return task.Status switch
        {
            "Queued" => "Queued",
            "Running" => "Running",
            "Cancelling" => "Cancelling",
            "Cancelled" => "Cancelled",
            "Failed" => "Failed",
            _ => task.Status
        };
    }

    private string DeepVerificationLastUpdatedText()
    {
        var updated = DeepVerificationTask?.CompletedAt ??
            DeepVerificationTask?.StartedAt ??
            DeepVerificationTask?.CreatedAt;
        return updated is { } value ? $"Updated: {value.LocalDateTime:G}" : "";
    }

    private string DeepVerificationProgressText()
    {
        if (DeepVerificationTask is null)
            return "Waiting for deep verification status...";

        var files = DeepVerificationTask.DeepVerificationResult?.TotalEntries ??
            DeepVerificationTask.Progress.FilesProcessed;
        var errors = DeepVerificationTask.DeepVerificationResult?.Errors ??
            DeepVerificationTask.Progress.ErrorCount;
        var problems = DeepVerificationTask.DeepVerificationResult?.Problems;
        var parts = new List<string>
        {
            $"{files:N0} {Plural(files, "file", "files")} checked",
            $"{errors:N0} {Plural(errors, "error", "errors")}"
        };

        if (problems is { } problemCount)
            parts.Add($"{problemCount:N0} {Plural(problemCount, "problem", "problems")}");
        if (DeepVerificationTask.Progress.BytesProcessed > 0)
            parts.Add($"{FormatBytes(DeepVerificationTask.Progress.BytesProcessed)} processed");

        return string.Join(", ", parts);
    }

    private string DeepVerificationStageText()
    {
        if (DeepVerificationTask is null)
            return "";

        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(DeepVerificationTask.Progress.Stage))
            lines.Add($"Stage: {DeepVerificationTask.Progress.Stage}");
        if (!string.IsNullOrWhiteSpace(DeepVerificationTask.Progress.CurrentPath))
            lines.Add($"Current: {DeepVerificationTask.Progress.CurrentPath}");
        return string.Join("  ", lines);
    }

    private string DeepVerificationActivityText()
    {
        if (DeepVerificationTask is null)
            return "Latest: waiting for deep verification task status...";

        if (DeepVerificationTask.DeepVerificationResult is { } result)
            return $"Result: {result.MarkdownReportPath}";

        if (!string.IsNullOrWhiteSpace(DeepVerificationTask.Progress.CurrentPath))
            return $"Latest: {DeepVerificationTask.Progress.CurrentPath}";

        return string.IsNullOrWhiteSpace(DeepVerificationTask.Progress.Stage)
            ? $"Latest: {DeepVerificationTask.Status}"
            : $"Latest: {DeepVerificationTask.Progress.Stage}";
    }

    private async Task RefreshDeepVerificationAsync(CancellationToken ct)
    {
        var task = await _client.GetWizardTaskAsync(RunId!, ct);
        if (task is null)
        {
            DeepVerificationTask = null;
            JobFolder = null;
            ReportFilePath = null;
            ClearLiveFileEvents();
            ErrorMessage = "Deep verification task was not found.";
            NotifyStatusProjectionChanged();
            return;
        }

        DeepVerificationTask = task;
        JobFolder = task.DeepVerificationResult?.OutputFolder;
        ReportFilePath = task.DeepVerificationResult?.MarkdownReportPath;
        ApplyDeepVerificationActivity(task);
        NotifyStatusProjectionChanged();
    }

    private void ApplyDeepVerificationActivity(WizardTaskDto task)
    {
        if (task.DeepVerificationResult?.Issues is { Count: > 0 } issues)
        {
            ClearLiveFileEvents();
            foreach (var issue in issues)
                UpsertDeepVerificationIssue(task, issue);
            return;
        }

        foreach (var activity in task.Activity ?? [])
        {
            var ev = new ActionEventDto(
                activity.Index,
                $"deep-verify-{activity.Index:D8}",
                activity.Timestamp,
                ActionState.Approved,
                DeepVerificationActivityState(activity.State),
                activity.Message,
                activity.RelativePath);
            UpsertLiveFileEvent(
                RunId ?? task.TaskId,
                ev,
                displayStateOverride: DeepVerificationActivityDisplayState(activity.State),
                moveUpdatedRowToTail: false);
        }
    }

    private void UpsertDeepVerificationIssue(WizardTaskDto task, DeepVerificationIssueDto issue)
    {
        var timestamp = task.CompletedAt ?? task.StartedAt ?? task.CreatedAt;
        var ev = new ActionEventDto(
            issue.Index,
            $"deep-verify-issue-{issue.Index:D8}",
            timestamp,
            ActionState.DestinationVerifying,
            ActionState.DestinationVerificationFailed,
            DeepVerificationIssueMessage(issue),
            issue.RelativePath);
        UpsertLiveFileEvent(
            RunId ?? task.TaskId,
            ev,
            scope: DeepVerificationIssueScope(issue),
            displayStateOverride: DeepVerificationIssueDisplayState(issue.Status),
            moveUpdatedRowToTail: false);
    }

    private static string? DeepVerificationIssueScope(DeepVerificationIssueDto issue) =>
        !string.IsNullOrWhiteSpace(issue.DisplayName)
            ? issue.DisplayName
            : !string.IsNullOrWhiteSpace(issue.PairId)
                ? issue.PairId
                : null;

    private static string DeepVerificationIssueMessage(DeepVerificationIssueDto issue)
    {
        var sizeText = issue is { LeftSizeBytes: { } left, RightSizeBytes: { } right } &&
            left != right
                ? $" Left size: {FormatBytes(left)}; right size: {FormatBytes(right)}."
                : "";
        return string.IsNullOrWhiteSpace(issue.Message)
            ? DeepVerificationIssueFallbackMessage(issue.Status) + sizeText
            : issue.Message + sizeText;
    }

    private static string DeepVerificationIssueFallbackMessage(string status) =>
        status switch
        {
            "Mismatched" => "File content or size differs.",
            "OnlyInLeft" => "File exists only on the left side.",
            "OnlyInRight" => "File exists only on the right side.",
            "Unstable" => "At least one side changed while it was being checked.",
            "Error" => "Unable to read or hash file.",
            _ => "Deep verification issue."
        };

    private static string DeepVerificationIssueDisplayState(string status) =>
        status switch
        {
            "Mismatched" => "Mismatch",
            "OnlyInLeft" => "Only in left",
            "OnlyInRight" => "Only in right",
            "Unstable" => "Unstable",
            "Error" => "Error",
            _ => status
        };

    private static ActionState DeepVerificationActivityState(string state) =>
        state switch
        {
            "Hashing" => ActionState.DestinationVerifying,
            "Checked" => ActionState.Finalized,
            "Failed" => ActionState.Failed,
            _ => ActionState.DestinationVerifying
        };

    private static string? DeepVerificationActivityDisplayState(string state) =>
        state switch
        {
            "Hashing" => "Hashing",
            "Checked" => "OK",
            "Failed" => "Failed",
            _ => null
        };

    [RelayCommand(CanExecute = nameof(CanRunAgain))]
    public void RunAgain()
    {
        if (string.IsNullOrWhiteSpace(RunId))
            return;

        RunAgainRequested?.Invoke(this, RunId);
    }

    [RelayCommand(CanExecute = nameof(CanReviewPlan))]
    public void ReviewPlan()
    {
        if (string.IsNullOrWhiteSpace(RunId))
            return;

        ReviewPlanRequested?.Invoke(this, RunId);
    }

    [RelayCommand(CanExecute = nameof(CanOpenRunDetails))]
    public void OpenRunDetails()
    {
        if (string.IsNullOrWhiteSpace(RunId))
            return;

        RunDetailsRequested?.Invoke(this, RunId);
    }

    [RelayCommand(CanExecute = nameof(HasJobFolder))]
    public async Task OpenJobFolderAsync(CancellationToken ct = default)
    {
        if (!await PrepareUserActionAsync(ct))
            return;

        if (_fileOpener is null || string.IsNullOrWhiteSpace(JobFolder)) return;
        _fileOpener.RevealInFolder(JobFolder);
    }

    [RelayCommand(CanExecute = nameof(HasReportFile))]
    public async Task OpenReportFileAsync(CancellationToken ct = default)
    {
        if (!await PrepareUserActionAsync(ct))
            return;

        if (_fileOpener is null) return;
        var report = ResolveReportFilePath();
        if (string.IsNullOrWhiteSpace(report)) return;
        if (IsGroup)
        {
            _fileOpener.RevealInFolder(report);
            return;
        }

        _fileOpener.OpenFile(report);
    }

    public bool HasJobFolder => !string.IsNullOrWhiteSpace(JobFolder);
    public bool HasReportFile => !string.IsNullOrWhiteSpace(ResolveReportFilePath());

    private string? ResolveReportFilePath() =>
        !string.IsNullOrWhiteSpace(ReportFilePath)
            ? ReportFilePath
            : string.IsNullOrWhiteSpace(JobFolder)
                ? null
                : Path.Combine(JobFolder, "reports", "report.md");

    partial void OnJobFolderChanged(string? value)
    {
        OpenJobFolderCommand.NotifyCanExecuteChanged();
        OpenReportFileCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasJobFolder));
        OnPropertyChanged(nameof(HasReportFile));
    }

    partial void OnReportFilePathChanged(string? value)
    {
        OpenReportFileCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasReportFile));
    }

    partial void OnRunIdChanged(string? value)
    {
        RefreshUserActionCommand.NotifyCanExecuteChanged();
        RunAgainCommand.NotifyCanExecuteChanged();
        ReviewPlanCommand.NotifyCanExecuteChanged();
        OpenRunDetailsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasRunId));
        OnPropertyChanged(nameof(CanRunAgain));
        OnPropertyChanged(nameof(CanReviewPlan));
        OnPropertyChanged(nameof(CanOpenRunDetails));
        OnPropertyChanged(nameof(RunIdText));
    }

    private async Task<bool> PrepareUserActionAsync(CancellationToken ct) =>
        BeforeUserActionAsync is null || await BeforeUserActionAsync(ct);

    partial void OnStatusChanged(JobStatusDto? value)
    {
        TrackTerminalNotification(value);
        NotifyStatusProjectionChanged();
    }

    private void TrackTerminalNotification(JobStatusDto? value)
    {
        if (IsDeepVerification || value is null)
            return;

        if (!JobStatuses.IsTerminal(value.Status))
        {
            _observedLiveRunInCurrentLoad = true;
            return;
        }

        if (!_observedLiveRunInCurrentLoad)
            return;

        var runId = string.IsNullOrWhiteSpace(RunId) ? value.RunId : RunId;
        if (string.IsNullOrWhiteSpace(runId) ||
            string.Equals(_notifiedTerminalRunId, runId, StringComparison.Ordinal))
        {
            return;
        }

        _notifiedTerminalRunId = runId;
        LiveRunTerminalStatusReached?.Invoke(this, EventArgs.Empty);
    }

    private void ResetTerminalNotificationTracking()
    {
        _observedLiveRunInCurrentLoad = false;
        _notifiedTerminalRunId = null;
    }

    partial void OnIsGroupChanged(bool value)
    {
        PauseCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        RunAgainCommand.NotifyCanExecuteChanged();
        ReviewPlanCommand.NotifyCanExecuteChanged();
        OpenRunDetailsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanRunAgain));
        OnPropertyChanged(nameof(CanReviewPlan));
        OnPropertyChanged(nameof(CanOpenRunDetails));
        OnPropertyChanged(nameof(OpenJobFolderButtonText));
        OnPropertyChanged(nameof(OpenReportButtonText));
    }

    partial void OnIsDeepVerificationChanged(bool value)
    {
        PauseCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        RunAgainCommand.NotifyCanExecuteChanged();
        ReviewPlanCommand.NotifyCanExecuteChanged();
        OpenRunDetailsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanRunAgain));
        OnPropertyChanged(nameof(CanReviewPlan));
        OnPropertyChanged(nameof(CanOpenRunDetails));
        NotifyStatusProjectionChanged();
    }

    partial void OnDeepVerificationTaskChanged(WizardTaskDto? value)
    {
        PauseCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        NotifyStatusProjectionChanged();
    }

    private static JobStatusDto ToStatus(JobGroupSummaryDto group) =>
        new(
            RunId: group.GroupId,
            Status: group.Status,
            CreatedAt: group.CreatedAt,
            LastUpdatedAt: group.LastUpdatedAt,
            TotalActions: group.Children.Count,
            Approved: 0,
            CopyingToStaging: group.Children.Count(c => c.Status == JobStatus.Running),
            DestinationVerifying: 0,
            Finalized: group.Children.Count(c => c.Status == JobStatus.Completed),
            Skipped: 0,
            Failed: 0,
            VerificationFailed: 0,
            IsPaused: false,
            IsCancelRequested: false,
            DisplayName: group.DisplayName,
            JobDefinitionName: group.JobDefinitionName,
            ExecutionProgress: group.ExecutionProgress,
            Finalizing: 0);

    private async Task<IReadOnlyList<JobStatusDto>> RefreshGroupChildrenAsync(
        JobGroupSummaryDto group,
        CancellationToken ct)
    {
        var statuses = new List<JobStatusDto>(group.Children.Count);
        var hasNewEvents = false;

        foreach (var child in group.Children)
        {
            var status = await _client.GetJobAsync(child.RunId, ct);
            if (status is null)
                continue;

            statuses.Add(status);

            var since = _groupLastEventIndexes.GetValueOrDefault(child.RunId);
            var newEvents = await _client.GetEventsAsync(child.RunId, since, ct);
            _groupLastEventIndexes[child.RunId] = since + newEvents.Count;
            foreach (var ev in newEvents)
            {
                var rowEvent = new ActionEventDto(
                    Events.Count,
                    ev.ActionId,
                    ev.Timestamp,
                    ev.FromState,
                    ev.ToState,
                    PrefixGroupEventMessage(child, ev.Message),
                    RelativePath: ev.RelativePath);
                Events.Add(rowEvent);
                UpsertLiveFileEvent(child.RunId, rowEvent, DisplayGroupEventLabel(child));
                hasNewEvents = true;
            }
        }

        if (hasNewEvents)
            NotifyStatusProjectionChanged();

        return statuses;
    }

    private static JobStatusDto ToStatus(
        JobGroupSummaryDto group,
        IReadOnlyList<JobStatusDto> childStatuses)
    {
        if (childStatuses.Count == 0)
            return ToStatus(group);

        return new JobStatusDto(
            RunId: group.GroupId,
            Status: group.Status,
            CreatedAt: group.CreatedAt,
            LastUpdatedAt: childStatuses
                .Select(s => s.LastUpdatedAt)
                .Where(d => d is not null)
                .DefaultIfEmpty(group.LastUpdatedAt)
                .Max(),
            TotalActions: childStatuses.Sum(s => s.TotalActions),
            Approved: childStatuses.Sum(s => s.Approved),
            CopyingToStaging: childStatuses.Sum(s => s.CopyingToStaging),
            DestinationVerifying: childStatuses.Sum(s => s.DestinationVerifying),
            Finalized: childStatuses.Sum(s => s.Finalized),
            Skipped: childStatuses.Sum(s => s.Skipped),
            Failed: childStatuses.Sum(s => s.Failed),
            VerificationFailed: childStatuses.Sum(s => s.VerificationFailed),
            IsPaused: childStatuses.All(s => s.IsPaused),
            IsCancelRequested: childStatuses.Any(s => s.IsCancelRequested),
            DisplayName: group.DisplayName,
            JobDefinitionName: group.JobDefinitionName,
            ExecutionProgress: group.ExecutionProgress,
            DestinationFreeSpace: CombineDestinationFreeSpace(childStatuses),
            Finalizing: childStatuses.Sum(s => s.Finalizing));
    }

    private static string PrefixGroupEventMessage(JobGroupChildDto child, string? message)
    {
        var label = DisplayGroupEventLabel(child);
        return string.IsNullOrWhiteSpace(message)
            ? $"[{label}]"
            : $"[{label}] {message}";
    }

    private static string DisplayGroupEventLabel(JobGroupChildDto child) =>
        !string.IsNullOrWhiteSpace(child.DisplayName)
            ? child.DisplayName!
            : !string.IsNullOrWhiteSpace(child.FolderPairId)
                ? child.FolderPairId!
                : child.RunId;

    private void ClearLiveFileEvents()
    {
        _liveFileEventsByKey.Clear();
        LiveFileEvents.Clear();
        LiveFileEventsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpsertLiveFileEvent(
        string runId,
        ActionEventDto ev,
        string? scope = null,
        string? displayStateOverride = null,
        bool moveUpdatedRowToTail = true)
    {
        var key = BuildLiveFileEventKey(runId, ev);
        if (!_liveFileEventsByKey.TryGetValue(key, out var row))
        {
            row = new RunActionEventRowViewModel(runId, scope, ev, displayStateOverride);
            _liveFileEventsByKey[key] = row;
            LiveFileEvents.Add(row);
        }
        else
        {
            row.Update(scope, ev, displayStateOverride);
            var currentIndex = LiveFileEvents.IndexOf(row);
            if (moveUpdatedRowToTail && currentIndex >= 0 && currentIndex < LiveFileEvents.Count - 1)
                LiveFileEvents.Move(currentIndex, LiveFileEvents.Count - 1);
        }

        LiveFileEventsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string BuildLiveFileEventKey(string runId, ActionEventDto ev)
    {
        var actionKey = !string.IsNullOrWhiteSpace(ev.RelativePath)
            ? ev.RelativePath
            : !string.IsNullOrWhiteSpace(ev.ActionId)
                ? ev.ActionId
                : ev.Index.ToString("D8");
        return $"{runId}\u001F{actionKey}";
    }

    private void NotifyStatusProjectionChanged()
    {
        NotifyRunControlStateChanged();
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(HasProgress));
        OnPropertyChanged(nameof(HasTransferProgress));
        OnPropertyChanged(nameof(HasEvents));
        OnPropertyChanged(nameof(HasLiveFileEvents));
        OnPropertyChanged(nameof(CompletedActions));
        OnPropertyChanged(nameof(ActiveActions));
        OnPropertyChanged(nameof(PendingActions));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(IsProgressIndeterminate));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(DisplayNameText));
        OnPropertyChanged(nameof(RunIdText));
        OnPropertyChanged(nameof(LastUpdatedText));
        OnPropertyChanged(nameof(HasLastUpdatedText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(PipelineText));
        OnPropertyChanged(nameof(TransferProgressText));
        OnPropertyChanged(nameof(LatestActivityText));
        OnPropertyChanged(nameof(HasLatestActivity));
        OnPropertyChanged(nameof(TerminalStatusText));
        OnPropertyChanged(nameof(HasTerminalStatus));
        OnPropertyChanged(nameof(IsTerminalFailure));
        OnPropertyChanged(nameof(IsTerminalSuccess));
    }

    private void NotifyRunControlStateChanged()
    {
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(CanCancel));
        PauseCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    private void ApplyGroupArtifactPaths(JobGroupSummaryDto group)
    {
        var childFolders = group.Children
            .Select(c => c.JobFolder)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .ToArray();
        var commonParent = CommonParentDirectory(childFolders);

        JobFolder = commonParent ?? group.GroupFolder;
        ReportFilePath = Status is { } status && JobStatuses.IsTerminal(status.Status)
            ? commonParent
            : null;
    }

    private static string? CommonParentDirectory(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
            return null;

        var parents = paths
            .Select(Path.GetDirectoryName)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return parents.Length == 1 ? parents[0] : paths[0];
    }

    private static string FormatCount(long count, string singular, string plural) =>
        $"{count:N0} {(count == 1 ? singular : plural)}";

    private static string Plural(long count, string singular, string plural) =>
        count == 1 ? singular : plural;

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes:N0} {units[unit]}"
            : $"{value:N1} {units[unit]}";
    }

    private static string FormatRate(double? megabytesPerSecond) =>
        megabytesPerSecond is { } value && value > 0
            ? $"{value:N1} MB/s"
            : "estimating";

    private static string FormatTransferProgress(JobExecutionProgressDto progress, bool isPaused)
    {
        var verifyText = progress.TotalVerifyBytes > 0
            ? $"  Verify: {FormatBytes(progress.VerifiedBytes)} of {FormatBytes(progress.TotalVerifyBytes)} checked ({FormatBytes(progress.RemainingVerifyBytes)} remaining)"
            : "";
        var verifyRate = progress.TotalVerifyBytes > 0
            ? $", verify now {FormatRate(progress.CurrentVerifyMegabytesPerSecond)}, verify last minute {FormatRate(progress.OneMinuteVerifyMegabytesPerSecond)}"
            : "";
        return $"Transfer: {FormatBytes(progress.CopiedBytes)} of {FormatBytes(progress.TotalCopyBytes)} copied ({FormatBytes(progress.RemainingCopyBytes)} remaining){verifyText}  Speed: copy now {FormatCurrentRate(progress)}, {FormatAverageRate(progress)}{verifyRate}  Run ETA: {FormatEta(progress, isPaused)}";
    }

    private static string FormatCurrentRate(JobExecutionProgressDto progress)
    {
        var rate = FormatRate(progress.CurrentMegabytesPerSecond);
        if (progress.CurrentMegabytesPerSecond is > 0)
        {
            return progress.IsProgressStale && progress.RemainingCopyBytes > 0
                ? $"{rate} (some progress stale)"
                : rate;
        }

        return progress.IsProgressStale && progress.RemainingCopyBytes > 0
            ? "idle"
            : rate;
    }

    private static string FormatAverageRate(JobExecutionProgressDto progress)
    {
        var rate = FormatRate(progress.OneMinuteAverageMegabytesPerSecond);
        return $"Last minute average {rate}";
    }

    private static string FormatEta(JobExecutionProgressDto progress, bool isPaused) =>
        progress.IsProgressStale && progress.RemainingCopyBytes > 0 && !isPaused
            ? "unknown"
            : FormatEta(
                progress.CautiousEtaSeconds,
                progress.CautiousEtaLowerBoundSeconds,
                progress.CautiousEtaUpperBoundSeconds,
                progress.EtaConfidence,
                isPaused);

    private static string FormatEta(
        double? seconds,
        double? lowerSeconds,
        double? upperSeconds,
        EstimateConfidence confidence,
        bool isPaused = false)
    {
        if (seconds is null)
            return isPaused ? "estimating (paused)" : "estimating";
        var value = seconds.Value;
        if (value <= 0)
            return isPaused ? "complete (paused)" : "complete";

        var text = ShouldShowEtaRange(lowerSeconds, upperSeconds, confidence)
            ? $"about {FormatEtaDuration(lowerSeconds!.Value)}-{FormatEtaDuration(upperSeconds!.Value)}"
            : $"about {FormatEtaDuration(value)}";
        text = confidence switch
        {
            EstimateConfidence.Low => $"{text} (low confidence)",
            EstimateConfidence.Medium => $"{text} (medium confidence)",
            _ => text
        };
        return isPaused ? $"{text} (paused)" : text;
    }

    private static bool ShouldShowEtaRange(
        double? lowerSeconds,
        double? upperSeconds,
        EstimateConfidence confidence) =>
        confidence != EstimateConfidence.High &&
        lowerSeconds is { } low &&
        upperSeconds is { } high &&
        high > low;

    private static string FormatEtaDuration(double seconds)
    {
        var value = Math.Max(0, seconds);
        if (value < 60)
            return $"{Math.Ceiling(value):N0} sec";
        if (value < 3600)
            return $"{Math.Ceiling(value / 60):N0} min";

        var hours = Math.Floor(value / 3600);
        var minutes = Math.Ceiling((value - hours * 3600) / 60);
        return minutes <= 0
            ? $"{hours:N0} h"
            : $"{hours:N0} h {minutes:N0} min";
    }

    private static string DisplayEventSubject(ActionEventDto ev) =>
        string.IsNullOrWhiteSpace(ev.RelativePath) ? ev.ActionId : ev.RelativePath!;

    internal static string DisplayState(ActionState state) =>
        state switch
        {
            ActionState.Approved => "Queued",
            ActionState.CopyingToStaging => "Copying",
            ActionState.CopiedToStaging => "Copied",
            ActionState.DestinationVerifying => "Verifying",
            ActionState.DestinationVerificationFailed => "Verification failed",
            ActionState.Finalizing => "Finishing",
            ActionState.Finalized => "Done",
            ActionState.Skipped => "Skipped",
            ActionState.Failed => "Failed",
            _ => state.ToString()
        };

    internal static string DisplayMessage(ActionState state, string? rawMessage)
    {
        if (string.IsNullOrWhiteSpace(rawMessage))
            return state switch
            {
                ActionState.Approved => "Waiting to run.",
                ActionState.CopyingToStaging => "Copying the file.",
                ActionState.CopiedToStaging => "File copied; waiting for destination verification.",
                ActionState.DestinationVerifying => "Checking the copied file on the destination.",
                ActionState.DestinationVerificationFailed => "The destination file did not pass verification.",
                ActionState.Finalizing => "Putting the verified file into place.",
                ActionState.Finalized => "File completed and verified.",
                ActionState.Skipped => "This file was skipped.",
                ActionState.Failed => "This file failed.",
                _ => ""
            };

        if (rawMessage.Equals("Streaming source to destination-volume staging.", StringComparison.Ordinal))
            return "Copying the file to the destination staging area.";
        if (rawMessage.StartsWith("Staged ", StringComparison.Ordinal))
            return ReplaceStagedMessage(rawMessage);
        if (rawMessage.Equals("Awaiting endpoint result.", StringComparison.Ordinal))
            return "Waiting for the destination computer to verify and finish the file.";
        if (rawMessage.Equals("Endpoint finalized.", StringComparison.Ordinal))
            return "File copied to the destination and verified.";
        if (rawMessage.StartsWith("Endpoint hash mismatch:", StringComparison.Ordinal))
            return "Destination verification failed: " + rawMessage["Endpoint hash mismatch:".Length..].TrimStart();
        if (rawMessage.Equals("Endpoint rejected by policy.", StringComparison.Ordinal))
            return "The destination computer rejected this file because of its path policy.";
        if (rawMessage.StartsWith("Endpoint failure:", StringComparison.Ordinal))
            return "The destination computer reported a failure: " + rawMessage["Endpoint failure:".Length..].TrimStart();
        if (rawMessage.Equals("Timed out waiting for endpoint result.", StringComparison.Ordinal))
            return "Timed out while waiting for the destination computer.";
        if (rawMessage.Equals("Skipped by user during plan review.", StringComparison.Ordinal))
            return "Skipped by you during plan review.";
        if (rawMessage.Equals("Source missing at execution time.", StringComparison.Ordinal) ||
            rawMessage.Equals("Source file missing at execution time.", StringComparison.Ordinal))
            return "Skipped because the source file was missing when the run reached it.";
        if (rawMessage.StartsWith("Source drifted from plan", StringComparison.Ordinal) ||
            rawMessage.StartsWith("Source file drifted from plan", StringComparison.Ordinal))
            return "Skipped because the source file changed after the plan was prepared.";
        if (rawMessage.Equals("Source changed during copy (unstable).", StringComparison.Ordinal))
            return "Skipped because the source file changed while it was being copied.";
        if (rawMessage.Equals("Destination changed during verify (unstable).", StringComparison.Ordinal))
            return "Skipped because the destination file changed during verification.";
        if (rawMessage.Equals("Copying to staging.", StringComparison.Ordinal))
            return "Copying the file to a temporary destination file.";
        if (rawMessage.StartsWith("Copied ", StringComparison.Ordinal))
            return rawMessage.Replace("Copied ", "Copied ", StringComparison.Ordinal);
        if (rawMessage.Equals("Verifying destination hash.", StringComparison.Ordinal))
            return "Checking that the copied file matches the plan.";
        if (rawMessage.Equals("Finalizing (atomic move).", StringComparison.Ordinal))
            return "Putting the verified file into place.";
        if (rawMessage.StartsWith("Finalized; hash=", StringComparison.Ordinal))
            return "File copied to the destination and verified.";
        if (rawMessage.Equals("Hashing destination.", StringComparison.Ordinal))
            return "Checking the destination file.";
        if (rawMessage.StartsWith("Verified; hash=", StringComparison.Ordinal))
            return "Destination file verified.";
        if (rawMessage.Equals("Reported; no action taken.", StringComparison.Ordinal))
            return "Recorded in the report; no file was changed.";

        return rawMessage;
    }

    private static string ReplaceStagedMessage(string rawMessage)
    {
        var hashStart = rawMessage.IndexOf("; hash=", StringComparison.Ordinal);
        if (hashStart <= 0)
            return "File copied to staging; waiting for destination verification.";

        var sizeText = rawMessage["Staged ".Length..hashStart].Trim();
        return $"Copied {sizeText} to staging; waiting for destination verification.";
    }

    private static string DisplayRunOutcome(JobStatusDto status)
    {
        if (HasFailureCounts(status))
            return "Failed";

        return status.Status switch
        {
            JobStatus.Completed => "Succeeded",
            JobStatus.Cancelled => "Cancelled",
            var value => value.ToString()
        };
    }

    private static bool HasFailureCounts(JobStatusDto status) =>
        status is { Failed: > 0 } or { VerificationFailed: > 0 };

    private static bool IsFailedOutcome(JobStatusDto status) =>
        status.Status == JobStatus.Failed || HasFailureCounts(status);

    private static string FormatFailedTerminalStatus(JobStatusDto status)
    {
        var details = new List<string>();
        if (status.Failed > 0)
            details.Add(FormatCount(status.Failed, "failed action", "failed actions"));
        if (status.VerificationFailed > 0)
            details.Add(FormatCount(status.VerificationFailed, "verification failure", "verification failures"));

        return details.Count == 0
            ? "Run failed."
            : $"Run failed: {string.Join(", ", details)}.";
    }

    private static string FormatSuccessfulTerminalStatus(JobStatusDto status)
    {
        var destinationText = FormatDestinationFreeSpace(status.DestinationFreeSpace);
        return string.IsNullOrWhiteSpace(destinationText)
            ? "Run succeeded."
            : $"Run succeeded. Destination free space: {destinationText}.";
    }

    private static string FormatDestinationFreeSpace(IReadOnlyList<DestinationVolumeFreeSpaceDto>? freeSpace)
    {
        if (freeSpace is null || freeSpace.Count == 0)
            return "";

        var parts = freeSpace
            .Where(v => !string.IsNullOrWhiteSpace(v.Volume))
            .OrderBy(v => v.Volume, StringComparer.OrdinalIgnoreCase)
            .Select(v => v.AvailableFreeBytes is { } bytes
                ? $"{v.Volume} {FormatBytes(bytes)}"
                : $"{v.Volume} unavailable")
            .ToArray();

        return string.Join("; ", parts);
    }

    private static IReadOnlyList<DestinationVolumeFreeSpaceDto> CombineDestinationFreeSpace(
        IReadOnlyList<JobStatusDto> childStatuses) =>
        childStatuses
            .SelectMany(s => s.DestinationFreeSpace ?? [])
            .Where(v => !string.IsNullOrWhiteSpace(v.Volume))
            .GroupBy(v => v.Volume, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.FirstOrDefault(v => v.AvailableFreeBytes is not null) ?? g.First())
            .OrderBy(v => v.Volume, StringComparer.OrdinalIgnoreCase)
            .ToArray();
}

public partial class RunActionEventRowViewModel : ObservableObject
{
    [ObservableProperty]
    private int _index;

    [ObservableProperty]
    private string _runId;

    [ObservableProperty]
    private string _actionId;

    [ObservableProperty]
    private DateTimeOffset _timestamp;

    [ObservableProperty]
    private ActionState _fromState;

    [ObservableProperty]
    private ActionState _toState;

    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    private string? _relativePath;

    [ObservableProperty]
    private string? _scope;

    [ObservableProperty]
    private string? _displayStateOverride;

    public RunActionEventRowViewModel(
        string runId,
        string? scope,
        ActionEventDto ev,
        string? displayStateOverride = null)
    {
        _runId = runId;
        _actionId = ev.ActionId;
        _timestamp = ev.Timestamp;
        _fromState = ev.FromState;
        _toState = ev.ToState;
        _message = ev.Message;
        _relativePath = ev.RelativePath;
        _scope = scope;
        _index = ev.Index;
        _displayStateOverride = displayStateOverride;
    }

    public string DisplayPath
    {
        get
        {
            var subject = string.IsNullOrWhiteSpace(RelativePath) ? ActionId : RelativePath!;
            if (string.IsNullOrWhiteSpace(Scope) ||
                subject.StartsWith(Scope + "/", StringComparison.OrdinalIgnoreCase) ||
                subject.StartsWith(Scope + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return subject;
            }

            return $"{Scope}: {subject}";
        }
    }

    public string DisplayState => DisplayStateOverride ?? JobDetailsViewModel.DisplayState(ToState);

    public string DisplayMessage => JobDetailsViewModel.DisplayMessage(ToState, Message);

    public void Update(string? scope, ActionEventDto ev, string? displayStateOverride = null)
    {
        Index = ev.Index;
        ActionId = ev.ActionId;
        Timestamp = ev.Timestamp;
        FromState = ev.FromState;
        ToState = ev.ToState;
        Message = ev.Message;
        RelativePath = ev.RelativePath;
        Scope = scope;
        DisplayStateOverride = displayStateOverride;
        OnPropertyChanged(nameof(DisplayPath));
        OnPropertyChanged(nameof(DisplayState));
        OnPropertyChanged(nameof(DisplayMessage));
    }

    partial void OnActionIdChanged(string value) => OnPropertyChanged(nameof(DisplayPath));
    partial void OnRelativePathChanged(string? value) => OnPropertyChanged(nameof(DisplayPath));
    partial void OnScopeChanged(string? value) => OnPropertyChanged(nameof(DisplayPath));
    partial void OnDisplayStateOverrideChanged(string? value) => OnPropertyChanged(nameof(DisplayState));
    partial void OnToStateChanged(ActionState value)
    {
        OnPropertyChanged(nameof(DisplayState));
        OnPropertyChanged(nameof(DisplayMessage));
    }
    partial void OnMessageChanged(string? value) => OnPropertyChanged(nameof(DisplayMessage));
}

public sealed class JobGroupChildRowViewModel
{
    public JobGroupChildRowViewModel(JobGroupChildDto child)
    {
        RunId = child.RunId;
        FolderPairId = child.FolderPairId;
        DisplayName = child.DisplayName;
        Status = child.Status;
        JobFolder = child.JobFolder;
        LastUpdatedAt = child.LastUpdatedAt;
    }

    public string RunId { get; }
    public string? FolderPairId { get; }
    public string? DisplayName { get; }
    public JobStatus Status { get; }
    public string? JobFolder { get; }
    public DateTimeOffset? LastUpdatedAt { get; }
}
