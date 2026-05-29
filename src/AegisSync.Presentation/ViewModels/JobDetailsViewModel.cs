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
    public ObservableCollection<JobGroupChildRowViewModel> GroupChildren { get; } = [];
    public event EventHandler<string>? RunAgainRequested;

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
            var newEvents = await _client.GetEventsAsync(RunId, since: LastEventIndex, ct);
            foreach (var ev in newEvents) Events.Add(ev);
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
        : $"Status: {Status.Status}";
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
        ? $"Latest: #{latest.Index:N0} {DisplayEventSubject(latest)} {latest.ToState} - {latest.Message}"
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
                Events.Add(new ActionEventDto(
                    Events.Count,
                    ev.ActionId,
                    ev.Timestamp,
                    ev.FromState,
                    ev.ToState,
                    PrefixGroupEventMessage(child, ev.Message),
                    RelativePath: ev.RelativePath));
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
        var label = !string.IsNullOrWhiteSpace(child.DisplayName)
            ? child.DisplayName!
            : !string.IsNullOrWhiteSpace(child.FolderPairId)
                ? child.FolderPairId!
                : child.RunId;
        return string.IsNullOrWhiteSpace(message)
            ? $"[{label}]"
            : $"[{label}] {message}";
    }

    private void NotifyStatusProjectionChanged()
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(HasProgress));
        OnPropertyChanged(nameof(HasEvents));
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
