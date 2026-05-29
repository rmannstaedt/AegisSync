namespace AegisSync.Presentation;

// One job's detail view. Holds the current status snapshot and exposes pause/resume/cancel
// commands. Tabs (summary / actions / events / report) are projected through the same view
// model by the WPF view; for Phase 8 first cut we keep everything flat on this single VM.
public partial class JobDetailsViewModel : ObservableObject
{
    private readonly IMasterControlClient _client;
    private readonly IFileOpener? _fileOpener;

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
                    Status = ToStatus(group);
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
        ? "Status: no job selected"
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
        ? ""
        : IsGroup
            ? $"{Status.Finalized:N0} of {FormatCount(Status.TotalActions, "folder-pair run", "folder-pair runs")} complete"
            : $"{CompletedActions:N0} of {FormatCount(Status.TotalActions, "action", "actions")} complete ({ProgressPercent:N0}%)";
    public string PipelineText => Status is null
        ? ""
        : IsGroup
            ? $"Running={Status.CopyingToStaging:N0}  Complete={Status.Finalized:N0}"
            : $"Pending={PendingActions:N0}  Copying={Status.CopyingToStaging:N0}  Verifying={Status.DestinationVerifying:N0}  Finalized={Status.Finalized:N0}  Skipped={Status.Skipped:N0}  Failed={Status.Failed:N0}  Verification failed={Status.VerificationFailed:N0}";
    public string LatestActivityText => Events.LastOrDefault() is { } latest
        ? $"Latest: #{latest.Index:N0} {latest.ActionId} {latest.ToState} - {latest.Message}"
        : IsGroup
            ? "Latest: folder-pair status is shown below."
            : "Latest: no action events yet.";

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
