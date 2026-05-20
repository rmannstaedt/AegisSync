namespace AegisSync.Presentation;

// Jobs page — list of running + recent jobs (UIConcept §6).
public partial class JobsListViewModel : ObservableObject
{
    private readonly IMasterControlClient _client;

    public ObservableCollection<JobRowViewModel> Running { get; } = [];
    public ObservableCollection<JobRowViewModel> Recent { get; } = [];

    [ObservableProperty]
    private JobRowViewModel? _selectedJob;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _errorMessage;

    public JobsListViewModel(IMasterControlClient client) => _client = client;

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
