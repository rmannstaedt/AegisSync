namespace AegisSync.Presentation;

// Jobs page — list of running + recent jobs (UIConcept §6).
public partial class JobsListViewModel : ObservableObject
{
    private readonly IMasterControlClient _client;
    private int _selectionLoadVersion;
    private CancellationTokenSource? _selectionLoadCts;
    private bool _isRefreshingRows;

    public JobDetailsViewModel? Details { get; }
    public WizardTasksViewModel? WizardTasks { get; }
    public ObservableCollection<JobRowViewModel> Running { get; } = [];
    public ObservableCollection<JobRowViewModel> Recent { get; } = [];

    [ObservableProperty]
    private JobRowViewModel? _selectedJob;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _errorMessage;

    public JobsListViewModel(
        IMasterControlClient client,
        JobDetailsViewModel? details = null,
        WizardTasksViewModel? wizardTasks = null)
    {
        _client = client;
        Details = details;
        WizardTasks = wizardTasks;
    }

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            var selectedRunId = SelectedJob?.RunId;
            var selectedIsGroup = SelectedJob?.IsGroup;
            var jobs = await _client.ListJobsAsync(ct);
            var groups = await _client.ListJobGroupsAsync(ct);
            var groupedRunIds = groups
                .SelectMany(g => g.Children.Select(c => c.RunId))
                .ToHashSet(StringComparer.Ordinal);

            _isRefreshingRows = true;
            try
            {
                Running.Clear();
                Recent.Clear();
                foreach (var g in groups.OrderByDescending(g => g.CreatedAt))
                {
                    AddRow(new JobRowViewModel(g));
                }

                foreach (var j in jobs.OrderByDescending(j => j.CreatedAt))
                {
                    if (!groupedRunIds.Contains(j.RunId))
                        AddRow(new JobRowViewModel(j));
                }

                if (selectedRunId is not null && selectedIsGroup is not null)
                {
                    SelectedJob = Running.Concat(Recent).FirstOrDefault(row =>
                        row.IsGroup == selectedIsGroup.Value &&
                        string.Equals(row.RunId, selectedRunId, StringComparison.Ordinal));
                }
            }
            finally
            {
                _isRefreshingRows = false;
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
    }

    partial void OnSelectedJobChanged(JobRowViewModel? value)
    {
        if (_isRefreshingRows)
            return;

        var version = ++_selectionLoadVersion;
        _selectionLoadCts?.Cancel();

        if (value is null || Details is null)
            return;

        var cts = new CancellationTokenSource();
        _selectionLoadCts = cts;
        _ = LoadSelectedJobAsync(value, version, cts);
    }

    private async Task LoadSelectedJobAsync(
        JobRowViewModel selected,
        int version,
        CancellationTokenSource cts)
    {
        try
        {
            if (selected.IsGroup)
                await Details!.LoadGroupAsync(selected.RunId, cts.Token);
            else
                await Details!.LoadAsync(selected.RunId, cts.Token);

            if (IsCurrentSelection(selected, version) && !cts.IsCancellationRequested)
                Details.JobFolder = selected.JobFolder;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (IsCurrentSelection(selected, version))
                ErrorMessage = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_selectionLoadCts, cts))
                _selectionLoadCts = null;
            cts.Dispose();
        }
    }

    private bool IsCurrentSelection(JobRowViewModel selected, int version) =>
        version == _selectionLoadVersion &&
        ReferenceEquals(SelectedJob, selected);

    private void AddRow(JobRowViewModel row)
    {
        if (JobStatuses.IsTerminal(row.Status))
            Recent.Add(row);
        else
            Running.Add(row);
    }
}

public partial class JobRowViewModel : ObservableObject
{
    public JobRowViewModel(JobSummaryDto summary)
    {
        RunId = summary.RunId;
        CreatedAt = summary.CreatedAt;
        LastUpdatedAt = summary.LastUpdatedAt;
        Status = summary.Status;
        JobFolder = summary.JobFolder;
        DisplayName = string.IsNullOrWhiteSpace(summary.DisplayName) ? "Unnamed job" : summary.DisplayName;
        JobDefinitionName = summary.JobDefinitionName;
    }

    public JobRowViewModel(JobGroupSummaryDto summary)
    {
        RunId = summary.GroupId;
        CreatedAt = summary.CreatedAt;
        LastUpdatedAt = summary.LastUpdatedAt;
        Status = summary.Status;
        JobFolder = summary.GroupFolder;
        IsGroup = true;
        ChildCount = summary.Children.Count;
        DisplayName = string.IsNullOrWhiteSpace(summary.DisplayName)
            ? $"Job group ({ChildCount})"
            : summary.DisplayName;
        JobDefinitionName = summary.JobDefinitionName;
    }

    public string RunId { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset? LastUpdatedAt { get; }
    public JobStatus Status { get; }
    public string JobFolder { get; }
    public string DisplayName { get; } = "";
    public string? JobDefinitionName { get; }
    public bool IsGroup { get; }
    public int ChildCount { get; }
    public string Kind => IsGroup ? $"Group ({ChildCount})" : "Run";
}
