namespace AegisSync.Presentation;

// Jobs page — list of running + recent jobs (UIConcept §6).
public partial class JobsListViewModel : ObservableObject
{
    private readonly IMasterControlClient _client;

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
            var jobs = await _client.ListJobsAsync(ct);
            var groups = await _client.ListJobGroupsAsync(ct);
            var groupedRunIds = groups
                .SelectMany(g => g.Children.Select(c => c.RunId))
                .ToHashSet(StringComparer.Ordinal);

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
        if (value is not null && Details is not null)
            _ = LoadSelectedJobAsync(value.RunId);
    }

    private async Task LoadSelectedJobAsync(string runId)
    {
        try
        {
            if (SelectedJob?.IsGroup == true)
                await Details!.LoadGroupAsync(runId);
            else
                await Details!.LoadAsync(runId);

            Details.JobFolder = SelectedJob?.JobFolder;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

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
    }

    public string RunId { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset? LastUpdatedAt { get; }
    public JobStatus Status { get; }
    public string JobFolder { get; }
    public bool IsGroup { get; }
    public int ChildCount { get; }
    public string Kind => IsGroup ? $"Group ({ChildCount})" : "Run";
}
