namespace AegisSync.Presentation;

// Jobs page — list of running + recent jobs (UIConcept §6).
public partial class JobsListViewModel : ObservableObject
{
    private readonly IMasterControlClient _client;

    public JobDetailsViewModel? Details { get; }
    public ObservableCollection<JobRowViewModel> Running { get; } = [];
    public ObservableCollection<JobRowViewModel> Recent { get; } = [];

    [ObservableProperty]
    private JobRowViewModel? _selectedJob;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _errorMessage;

    public JobsListViewModel(IMasterControlClient client, JobDetailsViewModel? details = null)
    {
        _client = client;
        Details = details;
    }

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            var jobs = await _client.ListJobsAsync(ct);
            Running.Clear();
            Recent.Clear();
            foreach (var j in jobs.OrderByDescending(j => j.CreatedAt))
            {
                var row = new JobRowViewModel(j);
                if (JobStatuses.IsTerminal(j.Status))
                    Recent.Add(row);
                else
                    Running.Add(row);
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
            await Details!.LoadAsync(runId);
            // Phase 8.1: surface the job folder so Open-folder / Open-report commands work.
            Details.JobFolder = SelectedJob?.JobFolder;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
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

    public string RunId { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset? LastUpdatedAt { get; }
    public JobStatus Status { get; }
    public string JobFolder { get; }
}
