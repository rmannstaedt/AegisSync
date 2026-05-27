namespace AegisSync.Presentation;

// Application root VM. Owns the navigation state and exposes sub-VMs for each page.
public partial class MainWindowViewModel : ObservableObject
{
    [ObservableProperty]
    private AppPage _currentPage = AppPage.Jobs;

    public ServiceStatusViewModel ServiceStatus { get; }
    public JobsListViewModel JobsList { get; }
    public JobDetailsViewModel JobDetails { get; }
    public NewJobWizardViewModel NewJob { get; }
    public DraftsViewModel Drafts { get; }
    public WizardTasksViewModel WizardTasks { get; }
    public ProfilesViewModel Profiles { get; }
    public ReportsListViewModel Reports { get; }

    public MainWindowViewModel(
        ServiceStatusViewModel serviceStatus,
        JobsListViewModel jobsList,
        JobDetailsViewModel jobDetails,
        NewJobWizardViewModel newJob,
        DraftsViewModel drafts,
        WizardTasksViewModel wizardTasks,
        ProfilesViewModel profiles,
        ReportsListViewModel reports)
    {
        ServiceStatus = serviceStatus;
        JobsList = jobsList;
        JobDetails = jobDetails;
        NewJob = newJob;
        Drafts = drafts;
        WizardTasks = wizardTasks;
        Profiles = profiles;
        Reports = reports;
        Drafts.DraftLoaded += (_, _) => CurrentPage = AppPage.NewJob;
        JobDetails.RunAgainRequested += OnRunAgainRequested;
    }

    [RelayCommand]
    public void NavigateTo(AppPage page)
    {
        if (page == AppPage.NewJob && !NewJob.IsDefinitionInProgress)
            NewJob.BeginFreshDefinition();

        CurrentPage = page;
    }

    private async void OnRunAgainRequested(object? sender, string runId)
    {
        await NewJob.LoadJobDefinitionAsync(runId);
        CurrentPage = AppPage.NewJob;
    }
}
