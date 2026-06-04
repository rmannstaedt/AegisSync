namespace AegisSync.Presentation;

// Reports page (UIConcept §7.3). Lists per-job report.json artifacts via the master control
// channel — there is no separate report-history API surface yet, so we list all jobs and
// fetch each report. Phase 8.1 wires Open-file / Open-folder.
public partial class ReportsListViewModel : ObservableObject
{
    private readonly IOrchestratorControlClient _client;
    private readonly IFileOpener? _fileOpener;

    public ObservableCollection<ReportRowViewModel> Reports { get; } = [];

    [ObservableProperty]
    private ReportRowViewModel? _selectedReport;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _errorMessage;

    public ReportsListViewModel(IOrchestratorControlClient client, IFileOpener? fileOpener = null)
    {
        _client = client;
        _fileOpener = fileOpener;
    }

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            Reports.Clear();
            var jobs = await _client.ListJobsAsync(ct);
            foreach (var summary in jobs
                .Where(j => JobStatuses.IsTerminal(j.Status))
                .OrderByDescending(j => j.CreatedAt))
            {
                var report = await _client.GetReportAsync(summary.RunId, ct);
                if (report is not null)
                    Reports.Add(new ReportRowViewModel(summary, report));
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

    [RelayCommand(CanExecute = nameof(HasSelectedReport))]
    public void OpenSelectedReport()
    {
        if (SelectedReport is null || _fileOpener is null) return;
        var path = System.IO.Path.Combine(SelectedReport.Summary.JobFolder, "reports", "report.md");
        _fileOpener.OpenFile(path);
    }

    [RelayCommand(CanExecute = nameof(HasSelectedReport))]
    public void OpenSelectedFolder()
    {
        if (SelectedReport is null || _fileOpener is null) return;
        _fileOpener.RevealInFolder(SelectedReport.Summary.JobFolder);
    }

    public bool HasSelectedReport => SelectedReport is not null && _fileOpener is not null;

    partial void OnSelectedReportChanged(ReportRowViewModel? value)
    {
        OpenSelectedReportCommand.NotifyCanExecuteChanged();
        OpenSelectedFolderCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasSelectedReport));
    }
}

public sealed class ReportRowViewModel
{
    public ReportRowViewModel(JobSummaryDto summary, RunReport report)
    {
        Summary = summary;
        Report = report;
    }

    public JobSummaryDto Summary { get; }
    public RunReport Report { get; }
    public string RunId => Summary.RunId;
    public int Finalized => Report.Summary.Finalized;
    public int Failed => Report.Summary.Failed;
    public int Abandoned => Report.Summary.Abandoned;
    public string Outcome =>
        Report.Summary.Failed == 0 && Report.Summary.VerificationFailed == 0
            ? Report.Summary.Skipped > 0 ? "Succeeded (with warnings)" : "Succeeded"
            : "Failed";
}
