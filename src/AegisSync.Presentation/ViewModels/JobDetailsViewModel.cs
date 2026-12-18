namespace AegisSync.Presentation;

// Projects one launch's progress, recent file activity and report commands.
public partial class JobDetailsViewModel : ObservableObject
{
    private const int LiveActivityLimit = 256;
    private readonly IOrchestratorControlClient _client;
    private readonly IFileOpener? _fileOpener;
    private readonly Dictionary<string, long> _groupLastEventIndexes = new(StringComparer.Ordinal);
    private long _eventPosition;
    private bool _hasMoreEvents;
    private bool _observedLiveRunInCurrentLoad;
    private string? _notifiedTerminalRunId;
    private CancellationTokenSource? _activeRefresh;
    private IReadOnlyList<JobFolderPairRowViewModel> _folderPairs = [];
    private bool _hasGroupActionProgress;

    [ObservableProperty]
    private string? _runId;

    [ObservableProperty]
    private JobStatusDto? _status;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string? _reportOpenError;

    [ObservableProperty]
    private WizardTaskDto? _deepVerificationTask;

    private string? _deepVerificationDisplayName;

    public ObservableCollection<ActionEventDto> Events { get; } = [];
    public ObservableCollection<RunActionEventRowViewModel> LiveFileEvents { get; } = [];
    [ObservableProperty]
    private IReadOnlyList<JobGroupChildRowViewModel> _groupChildren = [];
    public event EventHandler<string>? RunAgainRequested;
    public event EventHandler<string>? ReviewPlanRequested;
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

    public Task LoadAsync(string runId, CancellationToken ct = default) => LoadAsync(runId, [], ct);

    internal async Task LoadAsync(string runId, IReadOnlyList<JobFolderPairRowViewModel> pairs, CancellationToken ct)
    {
        Clear();
        _folderPairs = pairs;
        RunId = runId;
        await RefreshAsync(ct);
    }

    public async Task LoadGroupAsync(string groupId, CancellationToken ct = default)
    {
        Clear();
        RunId = groupId;
        IsGroup = true;
        await RefreshAsync(ct);
    }

    public async Task LoadDeepVerificationAsync(
        string taskId,
        string? displayName = null,
        CancellationToken ct = default)
    {
        Clear();
        RunId = taskId;
        IsDeepVerification = true;
        _deepVerificationDisplayName = displayName;
        await RefreshAsync(ct);
    }

    private long _selectionVersion;

    public void Clear()
    {
        _selectionVersion++;
        CancelRefresh();
        IsLoading = false;
        RunId = null;
        Status = null;
        IsGroup = false;
        IsDeepVerification = false;
        DeepVerificationTask = null;
        _deepVerificationDisplayName = null;
        Events.Clear();
        ClearLiveFileEvents();
        _groupLastEventIndexes.Clear();
        GroupChildren = [];
        _folderPairs = [];
        _hasGroupActionProgress = false;
        LastEventIndex = 0;
        _eventPosition = 0;
        _hasMoreEvents = false;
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

    // A new selection or poll supersedes the older request before it can apply progress to the current view.
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (RunId is not { } runId) return;
        CancelRefresh();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _activeRefresh = request;
        var refresh = request.Token;
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            if (IsDeepVerification)
            {
                await RefreshDeepVerificationAsync(runId, refresh);
                return;
            }

            if (IsGroup)
            {
                var group = await _client.GetJobGroupAsync(runId, refresh, includeExecutionProgress: true);
                refresh.ThrowIfCancellationRequested();
                if (group is null)
                {
                    GroupChildren = [];
                    JobFolder = null;
                    _hasMoreEvents = false;
                    Status = null;
                    ErrorMessage = "Job group was not found.";
                }
                else
                {
                    JobFolder = group.GroupFolder;
                    var children = group.Children.Select(child => new JobGroupChildRowViewModel(
                        child.RunId, DisplayGroupEventLabel(child), child.Status, child.SubmissionFailure,
                        OpenChildReportCommand)).ToArray();
                    // Keep the open submenu stable while polling unchanged pairs.
                    if (!GroupChildren.SequenceEqual(children))
                        GroupChildren = children;
                    var childStatuses = await RefreshGroupChildrenAsync(group, refresh);
                    refresh.ThrowIfCancellationRequested();
                    _hasGroupActionProgress = childStatuses.Count > 0;
                    Status = ToStatus(group, childStatuses);
                    ErrorMessage = string.Join(Environment.NewLine, group.Children.Where(c => c.SubmissionFailure is not null)
                        .Select(c => $"{c.DisplayName ?? c.RunId} — {c.SubmissionFailure}"));
                    if (ErrorMessage.Length == 0) ErrorMessage = null;
                }
                return;
            }

            var status = await _client.GetJobAsync(runId, refresh);
            refresh.ThrowIfCancellationRequested();
            Status = status;
            if (Status is null)
            {
                _hasMoreEvents = false;
                Report = null;
                return;
            }

            if (status?.SubmissionFailure is { } failure)
            {
                _hasMoreEvents = false;
                ErrorMessage = failure;
                return;
            }

            var page = await _client.GetEventPageAsync(runId, _eventPosition, 128, refresh);
            refresh.ThrowIfCancellationRequested();
            if (page.ResetRequired)
            {
                page = await _client.GetEventPageAsync(runId, 0, 128, refresh);
                refresh.ThrowIfCancellationRequested();
                Events.Clear();
                ClearLiveFileEvents();
                LastEventIndex = 0;
            }
            _eventPosition = page.NextPosition;
            _hasMoreEvents = page.HasMore;
            var newEvents = page.Events;
            var pairId = status?.FolderPairId;
            var pairName = _folderPairs.FirstOrDefault(pair => pair.Id == pairId)?.DisplayName;
            foreach (var ev in newEvents)
            {
                AddRecentEvent(ev);
                UpsertLiveFileEvent(runId, ev, string.IsNullOrWhiteSpace(pairName) ? pairId : pairName);
            }
            LastEventIndex += newEvents.Count;
            if (newEvents.Count > 0)
            {
                LiveFileEventsChanged?.Invoke(this, EventArgs.Empty);
                NotifyStatusProjectionChanged();
            }

            if (Report is null && Status is not null && JobStatuses.IsTerminal(Status.Status))
            {
                var report = await _client.GetReportAsync(runId, refresh);
                refresh.ThrowIfCancellationRequested();
                Report = report;
            }
        }
        catch (OperationCanceledException) when (refresh.IsCancellationRequested && !ct.IsCancellationRequested) { }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            if (!refresh.IsCancellationRequested)
                ErrorMessage = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_activeRefresh, request))
            {
                _activeRefresh = null;
                IsLoading = false;
            }
        }
        PauseCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    private void CancelRefresh() => _activeRefresh?.Cancel();

    [RelayCommand(CanExecute = nameof(CanPause))]
    public Task PauseAsync(CancellationToken ct = default) => ApplyControlAsync(JobControlMode.Pause, ct);

    [RelayCommand(CanExecute = nameof(CanResume))]
    public Task ResumeAsync(CancellationToken ct = default) => ApplyControlAsync(JobControlMode.Resume, ct);

    [RelayCommand(CanExecute = nameof(CanCancel))]
    public Task CancelAsync(CancellationToken ct = default) => ApplyControlAsync(JobControlMode.Cancel, ct);

    private async Task ApplyControlAsync(JobControlMode mode, CancellationToken ct)
    {
        var version = _selectionVersion;
        var group = IsGroup;
        var verification = IsDeepVerification;
        if (RunId is not { } target || !Allowed() || !await PrepareUserActionAsync(ct) ||
            !StillSelected() || !Allowed())
            return;

        if (verification)
        {
            var result = await _client.CancelWizardTaskAsync(target, ct);
            if (StillSelected())
                DeepVerificationTask = result;
            return;
        }

        await (mode switch
        {
            JobControlMode.Pause => group ? _client.PauseGroupAsync(target, ct) : _client.PauseAsync(target, ct),
            JobControlMode.Resume => group ? _client.ResumeGroupAsync(target, ct) : _client.ResumeAsync(target, ct),
            JobControlMode.Cancel => group ? _client.CancelGroupAsync(target, ct) : _client.CancelAsync(target, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        });
        if (StillSelected())
            await RefreshAsync(ct);

        bool StillSelected() => version == _selectionVersion && target == RunId &&
            group == IsGroup && verification == IsDeepVerification;

        bool Allowed() => mode switch
        {
            JobControlMode.Pause => CanPause,
            JobControlMode.Resume => CanResume,
            JobControlMode.Cancel => CanCancel,
            _ => false
        };
    }

    public bool HasRunId => RunId is not null;

    [ObservableProperty]
    private bool _isGroup;

    [ObservableProperty]
    private bool _isDeepVerification;

    public bool CanPause => !IsDeepVerification && Status is { IsPaused: false, ControlPhase: not "Cancelling" } s &&
        !JobStatuses.IsTerminal(s.Status);
    public bool CanResume => !IsDeepVerification && Status is { IsPaused: true, ControlPhase: not "Cancelling" } s &&
        !JobStatuses.IsTerminal(s.Status);
    public bool CanCancel => IsDeepVerification
        ? DeepVerificationTask is { Status: "Queued" or "Running" or "Cancelling" }
        : Status is { } s && !JobStatuses.IsTerminal(s.Status);
    public bool CanRunAgain => !IsDeepVerification && !string.IsNullOrWhiteSpace(RunId);
    public bool CanReviewPlan => !IsDeepVerification && !string.IsNullOrWhiteSpace(RunId);

    public bool IsRunning => IsDeepVerification
        ? DeepVerificationTask is { Status: "Queued" or "Running" or "Cancelling" }
        : Status is { } s && !JobStatuses.IsTerminal(s.Status);

    // A terminal status proves the journal is settled, and HasMore tells us whether we have consumed it.
    public bool NeedsActivityPolling => IsRunning || _hasMoreEvents;
    public bool HasProgress => IsDeepVerification
        ? DeepVerificationTask is not null
        : Status is { TotalActions: > 0 };
    public bool IsProgressIndeterminate => IsDeepVerification
        ? IsRunning &&
          HasProgress &&
          ProgressPercent <= 0 &&
          DeepVerificationTask?.Progress.TotalBytesExpected is null or <= 0
        : IsRunning && HasProgress && (MissingLiveProgress || ProgressPercent <= 0 && ActiveActions > 0);
    private bool MissingLiveProgress => Status is { ExecutionProgress.IsTelemetryUnavailable: true } status &&
        !JobStatuses.IsTerminal(status.Status);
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
        : ExecutionProgressDisplayFormatter.HashProofProgressPercent(status.ExecutionProgress) is { } hashProgress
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
    public string ProgressText => Status?.ExecutionProgress?.FileWait ??
        (MissingLiveProgress && Status?.ExecutionProgress?.IsWritingFinalReports == true
            ? "Writing final reports" : MissingLiveProgress ? "Progress temporarily unavailable" : ActionProgressText);
    private string ActionProgressText => IsDeepVerification
        ? DeepVerificationProgressText()
        : Status is null
        ? RunId is null ? "" : "Waiting for live run status..."
        : IsGroup
            ? _hasGroupActionProgress
                ? $"{CompletedActions:N0} of {FormatCount(Status.TotalActions, "job action", "job actions")} complete"
                : $"{Status.Finalized:N0} of {FormatCount(Status.TotalActions, "folder-pair run", "folder-pair runs")} complete"
            : $"{CompletedActions:N0} of {FormatCount(Status.TotalActions, "job action", "job actions")} complete ({ProgressPercent:N0}%)";
    public string PipelineText => IsDeepVerification
        ? DeepVerificationStageText()
        : MissingLiveProgress
        ? "Action progress temporarily unavailable"
        : Status is null
        ? ""
        : IsGroup && !_hasGroupActionProgress
            ? $"Running={Status.CopyingToStaging + Status.Finalizing:N0}  Complete={Status.Finalized:N0}"
            : $"Pending={PendingActions:N0}  Copying={Status.CopyingToStaging:N0}  Verifying={Status.DestinationVerifying:N0}  Finishing={Status.Finalizing:N0}  Finalized={Status.Finalized:N0}  Skipped={Status.Skipped:N0}  Failed={Status.Failed:N0}  Verification failed={Status.VerificationFailed:N0}";
    public string TransferProgressText => Status?.ExecutionProgress is not { TotalCopyBytes: > 0 } progress
        ? ""
        : ExecutionProgressDisplayFormatter.FormatTransferProgress(progress, Status.IsPaused);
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
        : status.Status == JobStatus.Unverified ? JobEvidenceText.Unverified
        : IsFailedOutcome(status)
            ? FormatFailedTerminalStatus(status)
            : status.Status == JobStatus.Completed
                ? FormatSuccessfulTerminalStatus(status)
                : "";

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

    private async Task RefreshDeepVerificationAsync(string taskId, CancellationToken ct)
    {
        var task = await _client.GetWizardTaskAsync(taskId, ct);
        ct.ThrowIfCancellationRequested();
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
            foreach (var issue in issues.Take(LiveActivityLimit))
                UpsertDeepVerificationIssue(task, issue);
            LiveFileEventsChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var activities = task.Activity ?? [];
        foreach (var activity in activities.TakeLast(LiveActivityLimit))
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
                scope: string.IsNullOrWhiteSpace(activity.FolderPairDisplayName)
                    ? activity.FolderPairId : activity.FolderPairDisplayName,
                displayStateOverride: DeepVerificationActivityDisplayState(activity.State),
                moveUpdatedRowToTail: false);
        }
        if (activities.Count > 0)
            LiveFileEventsChanged?.Invoke(this, EventArgs.Empty);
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
            "Waiting for access" => "Waiting for access",
            "Hashing" => "Hashing",
            "Checked" => "OK",
            "Failed" => "Failed",
            _ => null
        };

    [RelayCommand(CanExecute = nameof(CanRunAgain))]
    public async Task RunAgainAsync(CancellationToken ct = default)
    {
        var selected = RunId;
        if (!CanRunAgain || !await PrepareUserActionAsync(ct) || selected != RunId || !CanRunAgain)
            return;

        RunAgainRequested?.Invoke(this, selected!);
    }

    [RelayCommand(CanExecute = nameof(CanReviewPlan))]
    public void ReviewPlan()
    {
        if (string.IsNullOrWhiteSpace(RunId))
            return;

        ReviewPlanRequested?.Invoke(this, RunId);
    }

    [RelayCommand(CanExecute = nameof(HasJobFolder))]
    public Task OpenJobFolderAsync(CancellationToken ct = default) => OpenFolderAsync(JobFolder, ct);

    [RelayCommand(CanExecute = nameof(HasJobFolder))]
    public Task OpenReportFolderAsync(CancellationToken ct = default) =>
        OpenFolderAsync(IsGroup || IsDeepVerification || !HasJobFolder
            ? JobFolder
            : Path.Combine(JobFolder!, "reports"), ct);

    private async Task OpenFolderAsync(string? folder, CancellationToken ct)
    {
        if (_fileOpener is null || string.IsNullOrWhiteSpace(folder) || !await PrepareUserActionAsync(ct))
            return;

        ReportOpenError = null;
        try
        {
            if (!_fileOpener.RevealInFolder(folder))
                ReportOpenError = "The folder is unavailable. Check that it exists and that you have permission to open it.";
        }
        catch (Exception ex)
        {
            ReportOpenError = $"Could not open the folder. {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(HasReportFile))]
    public async Task OpenReportFileAsync(CancellationToken ct = default)
    {
        if (IsGroup || !HasReportFile || !await PrepareUserActionAsync(ct))
            return;

        await OpenDownloadedReportAsync(RunId!, IsDeepVerification, ct);
    }

    public bool HasJobFolder => !string.IsNullOrWhiteSpace(JobFolder);
    public bool HasReportFile => IsGroup
        ? GroupChildren.Any(child => child.SubmissionFailure is null && JobStatuses.IsTerminal(child.Status))
        : !string.IsNullOrWhiteSpace(RunId) && (IsDeepVerification
            ? DeepVerificationTask is { Status: "Succeeded", DeepVerificationResult: not null }
            : Status is { SubmissionFailure: null } status && JobStatuses.IsTerminal(status.Status));

    [RelayCommand(CanExecute = nameof(CanOpenChildReport))]
    public async Task OpenChildReportAsync(JobGroupChildRowViewModel? child, CancellationToken ct = default)
    {
        if (CanOpenChildReport(child) && await PrepareUserActionAsync(ct))
            await OpenDownloadedReportAsync(child!.RunId, deepVerification: false, ct);
    }

    private bool CanOpenChildReport(JobGroupChildRowViewModel? child) =>
        _fileOpener is not null && IsGroup && child is { SubmissionFailure: null } &&
        JobStatuses.IsTerminal(child.Status) && GroupChildren.Contains(child);

    private async Task OpenDownloadedReportAsync(string id, bool deepVerification, CancellationToken ct)
    {
        if (_fileOpener is null)
            return;

        var selectedRun = RunId;
        ReportOpenError = null;
        try
        {
            if (deepVerification)
            {
                await _fileOpener.OpenDownloadedReportAsync("deep-verification.md",
                    (stream, token) => _client.DownloadDeepVerificationMarkdownAsync(id, stream, token), ct);
            }
            else
            {
                await _fileOpener.OpenDownloadedReportAsync("report.md",
                    (stream, token) => _client.DownloadRunMarkdownAsync(id, stream, token), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            if (RunId == selectedRun)
                ReportOpenError = $"Could not open the report. {ex.Message}";
        }
    }

    partial void OnJobFolderChanged(string? value)
    {
        OpenJobFolderCommand.NotifyCanExecuteChanged();
        OpenReportFolderCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasJobFolder));
    }

    partial void OnGroupChildrenChanged(IReadOnlyList<JobGroupChildRowViewModel> value)
    {
        OpenChildReportCommand.NotifyCanExecuteChanged();
        NotifyReportAvailabilityChanged();
    }

    private void NotifyReportAvailabilityChanged()
    {
        OpenReportFileCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasReportFile));
    }

    partial void OnRunIdChanged(string? value)
    {
        ReportOpenError = null;
        NotifyReportAvailabilityChanged();
        CancelRefresh();
        RefreshUserActionCommand.NotifyCanExecuteChanged();
        RunAgainCommand.NotifyCanExecuteChanged();
        ReviewPlanCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasRunId));
        OnPropertyChanged(nameof(CanRunAgain));
        OnPropertyChanged(nameof(CanReviewPlan));
        OnPropertyChanged(nameof(RunIdText));
    }

    private async Task<bool> PrepareUserActionAsync(CancellationToken ct)
    {
        // A save can outlive the selection, even when the operator returns to the same run.
        var version = _selectionVersion;
        return (BeforeUserActionAsync is null || await BeforeUserActionAsync(ct)) &&
            !ct.IsCancellationRequested && version == _selectionVersion;
    }

    partial void OnStatusChanged(JobStatusDto? value)
    {
        NotifyReportAvailabilityChanged();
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
        NotifyReportAvailabilityChanged();
        PauseCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        RunAgainCommand.NotifyCanExecuteChanged();
        ReviewPlanCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanRunAgain));
        OnPropertyChanged(nameof(CanReviewPlan));
    }

    partial void OnIsDeepVerificationChanged(bool value)
    {
        NotifyReportAvailabilityChanged();
        PauseCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        RunAgainCommand.NotifyCanExecuteChanged();
        ReviewPlanCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanRunAgain));
        OnPropertyChanged(nameof(CanReviewPlan));
        NotifyStatusProjectionChanged();
    }

    partial void OnDeepVerificationTaskChanged(WizardTaskDto? value)
    {
        NotifyReportAvailabilityChanged();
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
            IsPaused: group.IsPaused,
            IsCancelRequested: false,
            DisplayName: group.DisplayName,
            JobDefinitionName: group.JobDefinitionName,
            ExecutionProgress: group.ExecutionProgress,
            Finalizing: 0,
            EndpointObservation: group.EndpointObservation);

    private async Task<IReadOnlyList<JobStatusDto>> RefreshGroupChildrenAsync(
        JobGroupSummaryDto group,
        CancellationToken ct)
    {
        var statuses = new List<JobStatusDto>(group.Children.Count);
        var nextEventIndex = LastEventIndex;
        var requests = group.Children
            .Select(child => (Child: child, Since: _groupLastEventIndexes.GetValueOrDefault(child.RunId)))
            .ToArray();
        using var throttle = new SemaphoreSlim(initialCount: 4);
        var childRefreshTasks = requests.Select(RefreshChildAsync).ToArray();
        var childRefreshes = await Task.WhenAll(childRefreshTasks);
        ct.ThrowIfCancellationRequested();

        if (childRefreshes.Any(child => child.ResetRequired))
        {
            // Group activity interleaves child rows, so rebuild its bounded window from consistent cursors.
            _groupLastEventIndexes.Clear();
            Events.Clear();
            ClearLiveFileEvents();
            LastEventIndex = nextEventIndex = 0;
            childRefreshes = await Task.WhenAll(requests.Select(request => RefreshChildAsync((request.Child, 0))));
            ct.ThrowIfCancellationRequested();
            LiveFileEventsChanged?.Invoke(this, EventArgs.Empty);
        }

        _hasMoreEvents = childRefreshes.Any(child => child.HasMore);
        foreach (var refresh in childRefreshes)
        {
            if (refresh.Status is null)
                continue;

            statuses.Add(refresh.Status);

            _groupLastEventIndexes[refresh.Child.RunId] = refresh.NextPosition;
            foreach (var ev in refresh.NewEvents)
            {
                var rowEvent = ev with { Index = nextEventIndex++ };
                AddRecentEvent(rowEvent with { Message = PrefixGroupEventMessage(refresh.Child, ev.Message) });
                UpsertLiveFileEvent(refresh.Child.RunId, rowEvent, DisplayGroupEventLabel(refresh.Child));
            }
        }

        if (nextEventIndex != LastEventIndex)
        {
            LastEventIndex = nextEventIndex;
            LiveFileEventsChanged?.Invoke(this, EventArgs.Empty);
            NotifyStatusProjectionChanged();
        }

        return statuses;

        async Task<(JobGroupChildDto Child, JobStatusDto? Status, long NextPosition, IReadOnlyList<ActionEventDto> NewEvents,
            bool HasMore, bool ResetRequired)> RefreshChildAsync(
            (JobGroupChildDto Child, long Since) request)
        {
            await throttle.WaitAsync(ct);
            try
            {
                var status = await _client.GetJobAsync(request.Child.RunId, ct);
                if (status is null)
                    return (request.Child, null, request.Since, [], false, false);

                if (status.SubmissionFailure is not null)
                    return (request.Child, status, request.Since, [], false, false);
                var page = await _client.GetEventPageAsync(request.Child.RunId, request.Since, 128, ct);
                return (request.Child, status, page.NextPosition, page.Events, page.HasMore, page.ResetRequired);
            }
            finally
            {
                throttle.Release();
            }
        }
    }

    private static JobStatusDto ToStatus(
        JobGroupSummaryDto group,
        IReadOnlyList<JobStatusDto> childStatuses)
    {
        if (childStatuses.Count == 0)
            return ToStatus(group);

        var executionProgress = group.ExecutionProgress ?? JobExecutionProgressAggregator.Aggregate(
            childStatuses.Select(s => s.ExecutionProgress), group.Children.Count);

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
            ExecutionProgress: executionProgress,
            DestinationFreeSpace: CombineDestinationFreeSpace(childStatuses),
            Finalizing: childStatuses.Sum(s => s.Finalizing),
            ControlPhase: group.ControlPhase,
            EndpointObservation: group.EndpointObservation);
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

    private void AddRecentEvent(ActionEventDto ev)
    {
        if (Events.Count == LiveActivityLimit)
            Events.RemoveAt(0);
        Events.Add(ev);
    }

    private void UpsertLiveFileEvent(
        string runId,
        ActionEventDto ev,
        string? scope = null,
        string? displayStateOverride = null,
        bool moveUpdatedRowToTail = true)
    {
        var key = BuildLiveFileEventKey(runId, ev.RelativePath, ev.ActionId, ev.Index);
        if (!_liveFileEventsByKey.TryGetValue(key, out var row))
        {
            if (LiveFileEvents.Count == LiveActivityLimit)
            {
                var oldest = LiveFileEvents[0];
                _liveFileEventsByKey.Remove(BuildLiveFileEventKey(oldest.RunId, oldest.RelativePath, oldest.ActionId, oldest.Index));
                LiveFileEvents.RemoveAt(0);
            }

            row = new RunActionEventRowViewModel(runId, scope, ev, displayStateOverride);
            _liveFileEventsByKey[key] = row;
            LiveFileEvents.Add(row);
        }
        else
        {
            row.Update(scope, ev, displayStateOverride);
            if (moveUpdatedRowToTail && LiveFileEvents[^1] != row)
                LiveFileEvents.Move(LiveFileEvents.IndexOf(row), LiveFileEvents.Count - 1);
        }
    }

    private string BuildLiveFileEventKey(string runId, string? relativePath, string actionId, int index)
    {
        // Verification tasks share one run ID across pairs and assign each row a stable index.
        var actionKey = !IsDeepVerification && !string.IsNullOrWhiteSpace(relativePath)
            ? relativePath
            : !string.IsNullOrWhiteSpace(actionId)
                ? actionId
                : index.ToString("D8");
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
        if (rawMessage is "Endpoint finalized." or "Endpoint-coordinated copy finalized." or
            "Reconciled from endpoint-work destination item result.")
            return "Copied and verified.";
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
        if (rawMessage.Equals("Finalizing verified file.", StringComparison.Ordinal))
            return "Putting the verified file into place.";
        if (rawMessage.StartsWith("Finalized; hash=", StringComparison.Ordinal))
            return "Copied and verified.";
        if (rawMessage.Equals("Hashing destination.", StringComparison.Ordinal))
            return "Checking the destination file.";
        if (rawMessage.StartsWith("Verified; hash=", StringComparison.Ordinal))
            return "Destination file verified.";
        if (rawMessage.Equals("Reconciled source endpoint staging progress.", StringComparison.Ordinal))
            return "Copying the file to the destination staging area.";
        if (rawMessage.Equals("Reconciled from endpoint-work source item state.", StringComparison.Ordinal))
            return "File copied to staging. Waiting for destination verification.";
        if (rawMessage.Equals("Reconciled destination endpoint progress after source staging.", StringComparison.Ordinal))
            return "File copied to staging. Waiting for the destination to finish.";
        if (rawMessage.Equals("Reconciled destination endpoint verification progress.", StringComparison.Ordinal))
            return "Checking the copied file on the destination.";
        if (rawMessage.Equals("Reconciled destination endpoint finalization progress.", StringComparison.Ordinal))
            return "Putting the verified file into place.";
        if (rawMessage.Equals("Reconciled destination endpoint verification failure.", StringComparison.Ordinal))
            return "The destination file did not pass verification.";
        if (rawMessage.Equals("Reconciled endpoint-work item failure.", StringComparison.Ordinal))
            return "The endpoint reported a failure.";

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
        if (!JobStatuses.IsTerminal(status.Status) && status.ControlPhase is { } phase)
            return phase;
        if (JobEvidenceText.Describe(status.Status, status.EndpointObservation) is { } evidence)
            return evidence;
        if (status.Status == JobStatus.Cancelled)
            return "Cancelled";
        if (HasFailureCounts(status))
            return "Failed";

        return status.Status switch
        {
            JobStatus.Completed => "Succeeded",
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

// Projects run action event into a row for WPF binding.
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

    // Jobs has a dedicated Pair column. The focused run view includes the pair in the path.
    public string FilePath => string.IsNullOrWhiteSpace(RelativePath) ? ActionId : RelativePath;

    public string DisplayPath
    {
        get
        {
            var subject = FilePath;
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

    partial void OnActionIdChanged(string value) => NotifyPathChanged();
    partial void OnRelativePathChanged(string? value) => NotifyPathChanged();
    private void NotifyPathChanged()
    {
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(DisplayPath));
    }
    partial void OnScopeChanged(string? value) => OnPropertyChanged(nameof(DisplayPath));
    partial void OnDisplayStateOverrideChanged(string? value) => OnPropertyChanged(nameof(DisplayState));
    partial void OnToStateChanged(ActionState value)
    {
        OnPropertyChanged(nameof(DisplayState));
        OnPropertyChanged(nameof(DisplayMessage));
    }
    partial void OnMessageChanged(string? value) => OnPropertyChanged(nameof(DisplayMessage));
}

// One choice under More > Open report for the current launch.
public sealed record JobGroupChildRowViewModel(
    string RunId, string DisplayName, JobStatus Status, string? SubmissionFailure,
    IAsyncRelayCommand<JobGroupChildRowViewModel?> OpenReportCommand);
