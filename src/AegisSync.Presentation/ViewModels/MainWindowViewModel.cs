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
    public SettingsViewModel Settings { get; }

    public MainWindowViewModel(
        ServiceStatusViewModel serviceStatus,
        JobsListViewModel jobsList,
        JobDetailsViewModel jobDetails,
        NewJobWizardViewModel newJob,
        DraftsViewModel drafts,
        WizardTasksViewModel wizardTasks,
        ProfilesViewModel profiles,
        ReportsListViewModel reports,
        SettingsViewModel settings)
    {
        ServiceStatus = serviceStatus;
        JobsList = jobsList;
        JobDetails = jobDetails;
        NewJob = newJob;
        Drafts = drafts;
        WizardTasks = wizardTasks;
        Profiles = profiles;
        Reports = reports;
        Settings = settings;
        Drafts.DraftLoaded += (_, _) => CurrentPage = AppPage.NewJob;
        JobsList.NewRunRequested += OnNewRunRequested;
        NewJob.JobDefinitionSaved += OnJobDefinitionSaved;
        JobDetails.RunAgainRequested += OnRunAgainRequested;
        Settings.DataCleared += OnDataCleared;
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

    private async void OnNewRunRequested(object? sender, ProfileSummaryDto definition)
    {
        NewJob.BeginFreshDefinition();
        await NewJob.ApplyProfileAsync(definition);
        CurrentPage = AppPage.NewJob;
    }

    private async void OnJobDefinitionSaved(object? sender, string definitionName)
    {
        await Profiles.RefreshAsync();
        Profiles.SelectedProfile = Profiles.Profiles.FirstOrDefault(
            p => string.Equals(p.Name, definitionName, StringComparison.OrdinalIgnoreCase));
        await JobsList.RefreshAsync();
        JobsList.SelectedDefinition = JobsList.JobDefinitions.FirstOrDefault(
            p => string.Equals(p.Key, definitionName, StringComparison.OrdinalIgnoreCase));
    }

    private async void OnDataCleared(object? sender, EventArgs e)
    {
        await JobsList.RefreshAsync();
        await Drafts.RefreshAsync();
        await Profiles.RefreshAsync();
        await Reports.RefreshAsync();
        CurrentPage = AppPage.Jobs;
    }
}
