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
    public ProfilesViewModel Profiles { get; }
    public ReportsListViewModel Reports { get; }

    public MainWindowViewModel(
        ServiceStatusViewModel serviceStatus,
        JobsListViewModel jobsList,
        JobDetailsViewModel jobDetails,
        NewJobWizardViewModel newJob,
        ProfilesViewModel profiles,
        ReportsListViewModel reports)
    {
        ServiceStatus = serviceStatus;
        JobsList = jobsList;
        JobDetails = jobDetails;
        NewJob = newJob;
        Profiles = profiles;
        Reports = reports;

        JobsList.PropertyChanged += async (_, e) =>
        {
            if (e.PropertyName == nameof(JobsListViewModel.SelectedJob) && JobsList.SelectedJob is not null)
                await JobDetails.LoadAsync(JobsList.SelectedJob.RunId);
        };
    }

    [RelayCommand]
    public void NavigateTo(AppPage page) => CurrentPage = page;
}
