namespace AegisSync.Presentation;

// Refreshes the wizard task list and submits operator cancellation through the control client.
public partial class WizardTasksViewModel : ObservableObject
{
    private readonly IOrchestratorControlClient _client;

    public ObservableCollection<WizardTaskRowViewModel> Tasks { get; } = [];

    public bool HasTasks => Tasks.Count > 0;

    [ObservableProperty]
    private WizardTaskRowViewModel? _selectedTask;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _errorMessage;

    public WizardTasksViewModel(IOrchestratorControlClient client)
    {
        _client = client;
    }

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            var tasks = await _client.ListWizardTasksAsync(ct);
            ReplaceTasks(tasks);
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

    [RelayCommand(CanExecute = nameof(CanCancelSelected))]
    public async Task CancelSelectedAsync(CancellationToken ct = default)
    {
        if (SelectedTask is null)
            return;

        ErrorMessage = null;
        try
        {
            var cancelled = await _client.CancelWizardTaskAsync(SelectedTask.TaskId, ct);
            ReplaceOrInsert(cancelled);
            SelectedTask = Tasks.FirstOrDefault(t => t.TaskId == cancelled.TaskId);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public bool CanCancelSelected => SelectedTask?.CanCancel == true;

    public void ReplaceTasks(IReadOnlyList<WizardTaskDto> tasks)
    {
        Tasks.Clear();
        foreach (var task in tasks.OrderByDescending(t => t.CreatedAt))
            Tasks.Add(new WizardTaskRowViewModel(task));

        OnPropertyChanged(nameof(HasTasks));
    }

    partial void OnSelectedTaskChanged(WizardTaskRowViewModel? value)
    {
        CancelSelectedCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanCancelSelected));
    }

    private void ReplaceOrInsert(WizardTaskDto task)
    {
        var row = new WizardTaskRowViewModel(task);
        for (var i = 0; i < Tasks.Count; i++)
        {
            if (Tasks[i].TaskId == row.TaskId)
            {
                Tasks[i] = row;
                return;
            }
        }

        Tasks.Insert(0, row);
        OnPropertyChanged(nameof(HasTasks));
    }
}

// Projects wizard task into a row for WPF binding.
public sealed class WizardTaskRowViewModel
{
    public WizardTaskRowViewModel(WizardTaskDto task)
    {
        Task = task;
    }

    public WizardTaskDto Task { get; }
    public string TaskId => Task.TaskId;
    public string Kind => Task.Kind;
    public string Status => Task.Status;
    public DateTimeOffset CreatedAt => Task.CreatedAt;
    public DateTimeOffset? StartedAt => Task.StartedAt;
    public DateTimeOffset? CompletedAt => Task.CompletedAt;
    public string Stage => Task.Progress.Stage ?? "";
    public int FilesProcessed => Task.Progress.FilesProcessed;
    public int ErrorCount => Task.Progress.ErrorCount;
    public long BytesProcessed => Task.Progress.BytesProcessed;
    public string CurrentPath => Task.Progress.CurrentPath ?? "";
    public string? ErrorMessage => Task.ErrorMessage;
    public string? ResultPath =>
        Task.DeepVerificationResult?.MarkdownReportPath ??
        Task.PlanResult?.PlanPath;
    public int? DeepVerificationProblems => Task.DeepVerificationResult?.Problems;
    public bool CanCancel => Status is "Queued" or "Running" or "Cancelling";
}
