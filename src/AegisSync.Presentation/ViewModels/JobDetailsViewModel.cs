namespace AegisSync.Presentation;

// One job's detail view. Holds the current status snapshot and exposes pause/resume/cancel
// commands. Tabs (summary / actions / events / report) are projected through the same view
// model by the WPF view; for Phase 8 first cut we keep everything flat on this single VM.
public partial class JobDetailsViewModel : ObservableObject
{
    private readonly IMasterControlClient _client;
    private readonly IFileOpener? _fileOpener;
    private readonly Dictionary<string, int> _groupLastEventIndexes = new(StringComparer.Ordinal);

    [ObservableProperty]
    private string? _runId;

    [ObservableProperty]
    private JobStatusDto? _status;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _errorMessage;

    public ObservableCollection<ActionEventDto> Events { get; } = [];
    public ObservableCollection<RunActionEventRowViewModel> LiveFileEvents { get; } = [];
    public ObservableCollection<JobGroupChildRowViewModel> GroupChildren { get; } = [];
    public event EventHandler<string>? RunAgainRequested;
    public event EventHandler? LiveFileEventsChanged;

    private readonly Dictionary<string, RunActionEventRowViewModel> _liveFileEventsByKey = new(StringComparer.Ordinal);

    [ObservableProperty]
    private RunReport? _report;

    [ObservableProperty]
    private int _lastEventIndex;

    [ObservableProperty]
    private string? _jobFolder;     // populated from the job list; used by Open-folder.

    public JobDetailsViewModel(IMasterControlClient client, IFileOpener? fileOpener = null)
    {
        _client = client;
        _fileOpener = fileOpener;
    }

    public async Task LoadAsync(string runId, CancellationToken ct = default)
    {
        RunId = runId;
        IsGroup = false;
        GroupChildren.Clear();
        _groupLastEventIndexes.Clear();
        Events.Clear();
        ClearLiveFileEvents();
        LastEventIndex = 0;
        Report = null;
        NotifyStatusProjectionChanged();
        await RefreshAsync(ct);
    }

    public async Task LoadGroupAsync(string groupId, CancellationToken ct = default)
    {
        RunId = groupId;
        IsGroup = true;
        Events.Clear();
        ClearLiveFileEvents();
        _groupLastEventIndexes.Clear();
        LastEventIndex = 0;
        Report = null;
        NotifyStatusProjectionChanged();
        await RefreshAsync(ct);
    }

    public void Clear()
    {
        RunId = null;
        Status = null;
        IsGroup = false;
        Events.Clear();
        ClearLiveFileEvents();
        _groupLastEventIndexes.Clear();
        GroupChildren.Clear();
        LastEventIndex = 0;
        Report = null;
        JobFolder = null;
        ErrorMessage = null;
        NotifyStatusProjectionChanged();
    }

    [RelayCommand(CanExecute = nameof(HasRunId))]
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (RunId is null) return;
        IsLoading = true;
        ErrorMessage = null;
        try
        {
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
                    JobFolder = group.GroupFolder;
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
        await _client.PauseAsync(RunId, ct);
        await RefreshAsync(ct);
    }

    [RelayCommand(CanExecute = nameof(CanResume))]
    public async Task ResumeAsync(CancellationToken ct = default)
    {
        if (RunId is null) return;
        await _client.ResumeAsync(RunId, ct);
        await RefreshAsync(ct);
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    public async Task CancelAsync(CancellationToken ct = default)
    {
        if (RunId is null) return;
        await _client.CancelAsync(RunId, ct);
        await RefreshAsync(ct);
    }

    public bool HasRunId => RunId is not null;

    [ObservableProperty]
    private bool _isGroup;

    public bool CanPause => !IsGroup && Status is { } s && !JobStatuses.IsTerminal(s.Status) && !s.IsPaused;
    public bool CanResume => !IsGroup && Status is { IsPaused: true };
    public bool CanCancel => !IsGroup && Status is { } s && !JobStatuses.IsTerminal(s.Status);
    public bool CanRunAgain => !string.IsNullOrWhiteSpace(RunId);

    public bool IsRunning => Status is { } s && !JobStatuses.IsTerminal(s.Status);
    public bool HasProgress => Status is { TotalActions: > 0 };
    public bool HasEvents => Events.Count > 0;
    public bool HasLiveFileEvents => LiveFileEvents.Count > 0;
    public int CompletedActions => Status is null
        ? 0
        : Status.Finalized + Status.Skipped + Status.Failed + Status.VerificationFailed;
    public int ActiveActions => Status is null
        ? 0
        : Status.CopyingToStaging + Status.DestinationVerifying;
    public int PendingActions => Status is null
        ? 0
        : Math.Max(0, Status.TotalActions - CompletedActions - ActiveActions);
    public double ProgressPercent => Status is not { TotalActions: > 0 } status
        ? 0
        : Math.Clamp(CompletedActions / (double)status.TotalActions * 100.0, 0.0, 100.0);
    public string StatusText => Status is null
        ? RunId is null
            ? "Status: no job selected"
            : "Status: waiting for master to start this run"
        : $"Status: {DisplayRunOutcome(Status)}";
    public string DisplayNameText => Status is { DisplayName: { Length: > 0 } name }
        ? name
        : RunId is null
            ? "No job selected"
            : IsGroup
                ? "Job group"
                : "Unnamed job";
    public string RunIdText => string.IsNullOrWhiteSpace(RunId)
        ? ""
        : $"Run id: {RunId}";
    public string LastUpdatedText => Status?.LastUpdatedAt is { } updated
        ? $"Updated: {updated.LocalDateTime:G}"
        : "";
    public string ProgressText => Status is null
        ? RunId is null ? "" : "Waiting for live run status..."
        : IsGroup
            ? HasGroupActionProgress
                ? $"{CompletedActions:N0} of {FormatCount(Status.TotalActions, "action", "actions")} complete across {FormatCount(GroupChildren.Count, "folder-pair run", "folder-pair runs")}"
                : $"{Status.Finalized:N0} of {FormatCount(Status.TotalActions, "folder-pair run", "folder-pair runs")} complete"
            : $"{CompletedActions:N0} of {FormatCount(Status.TotalActions, "action", "actions")} complete ({ProgressPercent:N0}%)";
    public string PipelineText => Status is null
        ? ""
        : IsGroup
            ? HasGroupActionProgress
                ? $"Pending={PendingActions:N0}  Copying={Status.CopyingToStaging:N0}  Verifying={Status.DestinationVerifying:N0}  Finalized={Status.Finalized:N0}  Skipped={Status.Skipped:N0}  Failed={Status.Failed:N0}  Verification failed={Status.VerificationFailed:N0}"
                : $"Running={Status.CopyingToStaging:N0}  Complete={Status.Finalized:N0}"
            : $"Pending={PendingActions:N0}  Copying={Status.CopyingToStaging:N0}  Verifying={Status.DestinationVerifying:N0}  Finalized={Status.Finalized:N0}  Skipped={Status.Skipped:N0}  Failed={Status.Failed:N0}  Verification failed={Status.VerificationFailed:N0}";
    public string LatestActivityText => Events.LastOrDefault() is { } latest
        ? $"Latest: #{latest.Index:N0} {DisplayEventSubject(latest)} {DisplayState(latest.ToState)} - {DisplayMessage(latest.ToState, latest.Message)}"
        : IsGroup
            ? "Latest: folder-pair status is shown below."
            : RunId is null
                ? "Latest: no action events yet."
                : "Latest: waiting for file activity...";

    private bool HasGroupActionProgress =>
        IsGroup &&
        GroupChildren.Count > 0 &&
        Status is { TotalActions: > 0 } &&
        Status.TotalActions != GroupChildren.Count;

    [RelayCommand(CanExecute = nameof(CanRunAgain))]
    public void RunAgain()
    {
        if (string.IsNullOrWhiteSpace(RunId))
            return;

        RunAgainRequested?.Invoke(this, RunId);
    }

    [RelayCommand(CanExecute = nameof(HasJobFolder))]
    public void OpenJobFolder()
    {
        if (_fileOpener is null || string.IsNullOrWhiteSpace(JobFolder)) return;
        _fileOpener.RevealInFolder(JobFolder);
    }

    [RelayCommand(CanExecute = nameof(HasJobFolder))]
    public void OpenReportFile()
    {
        if (_fileOpener is null || string.IsNullOrWhiteSpace(JobFolder)) return;
        var report = Path.Combine(JobFolder, "reports", "report.md");
        _fileOpener.OpenFile(report);
    }

    public bool HasJobFolder => !string.IsNullOrWhiteSpace(JobFolder);

    partial void OnJobFolderChanged(string? value)
    {
        OpenJobFolderCommand.NotifyCanExecuteChanged();
        OpenReportFileCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasJobFolder));
    }

    partial void OnRunIdChanged(string? value)
    {
        RefreshCommand.NotifyCanExecuteChanged();
        RunAgainCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasRunId));
        OnPropertyChanged(nameof(CanRunAgain));
        OnPropertyChanged(nameof(RunIdText));
    }

    partial void OnStatusChanged(JobStatusDto? value)
    {
        NotifyStatusProjectionChanged();
    }

    partial void OnIsGroupChanged(bool value)
    {
        PauseCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        RunAgainCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanRunAgain));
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
            JobDefinitionName: group.JobDefinitionName);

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
            JobDefinitionName: group.JobDefinitionName);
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

    private void UpsertLiveFileEvent(string runId, ActionEventDto ev, string? scope = null)
    {
        var key = BuildLiveFileEventKey(runId, ev);
        if (!_liveFileEventsByKey.TryGetValue(key, out var row))
        {
            row = new RunActionEventRowViewModel(runId, scope, ev);
            _liveFileEventsByKey[key] = row;
            LiveFileEvents.Add(row);
        }
        else
        {
            row.Update(scope, ev);
            var currentIndex = LiveFileEvents.IndexOf(row);
            if (currentIndex >= 0 && currentIndex < LiveFileEvents.Count - 1)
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
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(HasProgress));
        OnPropertyChanged(nameof(HasEvents));
        OnPropertyChanged(nameof(HasLiveFileEvents));
        OnPropertyChanged(nameof(CompletedActions));
        OnPropertyChanged(nameof(ActiveActions));
        OnPropertyChanged(nameof(PendingActions));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(DisplayNameText));
        OnPropertyChanged(nameof(RunIdText));
        OnPropertyChanged(nameof(LastUpdatedText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(PipelineText));
        OnPropertyChanged(nameof(LatestActivityText));
    }

    private static string FormatCount(long count, string singular, string plural) =>
        $"{count:N0} {(count == 1 ? singular : plural)}";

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

    public RunActionEventRowViewModel(string runId, string? scope, ActionEventDto ev)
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

    public string DisplayState => JobDetailsViewModel.DisplayState(ToState);

    public string DisplayMessage => JobDetailsViewModel.DisplayMessage(ToState, Message);

    public void Update(string? scope, ActionEventDto ev)
    {
        Index = ev.Index;
        ActionId = ev.ActionId;
        Timestamp = ev.Timestamp;
        FromState = ev.FromState;
        ToState = ev.ToState;
        Message = ev.Message;
        RelativePath = ev.RelativePath;
        Scope = scope;
        OnPropertyChanged(nameof(DisplayPath));
        OnPropertyChanged(nameof(DisplayState));
        OnPropertyChanged(nameof(DisplayMessage));
    }

    partial void OnActionIdChanged(string value) => OnPropertyChanged(nameof(DisplayPath));
    partial void OnRelativePathChanged(string? value) => OnPropertyChanged(nameof(DisplayPath));
    partial void OnScopeChanged(string? value) => OnPropertyChanged(nameof(DisplayPath));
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
