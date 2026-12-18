using System.ComponentModel;

namespace AegisSync.Presentation;

// Application root VM. Owns the navigation state and exposes sub-VMs for each page.
public partial class MainWindowViewModel : ObservableObject
{
    private AppPage _newJobReturnPage = AppPage.Jobs;
    private Task _newJobStartupInitialization = Task.CompletedTask;

    [ObservableProperty]
    private AppPage _currentPage = AppPage.Jobs;

    public ServiceStatusViewModel ServiceStatus { get; }
    public JobsListViewModel JobsList { get; }
    public JobDetailsViewModel JobDetails { get; }
    public NewJobWizardViewModel NewJob { get; }
    public WizardTasksViewModel WizardTasks { get; }
    public ProfilesViewModel Profiles { get; }
    public ReportsListViewModel Reports { get; }
    public SettingsViewModel Settings { get; }

    public MainWindowViewModel(
        ServiceStatusViewModel serviceStatus,
        JobsListViewModel jobsList,
        JobDetailsViewModel jobDetails,
        NewJobWizardViewModel newJob,
        WizardTasksViewModel wizardTasks,
        ProfilesViewModel profiles,
        ReportsListViewModel reports,
        SettingsViewModel settings)
    {
        ServiceStatus = serviceStatus;
        JobsList = jobsList;
        JobDetails = jobDetails;
        NewJob = newJob;
        WizardTasks = wizardTasks;
        Profiles = profiles;
        Reports = reports;
        Settings = settings;
        JobsList.RunRequested += OnRunRequested;
        JobsList.RunWithDeepVerifyRequested += OnRunWithDeepVerifyRequested;
        NewJob.JobDefinitionSaved += OnJobDefinitionSaved;
        NewJob.ReturnToJobsRequested += (_, _) => CurrentPage = _newJobReturnPage;
        NewJob.RunSubmitted += OnRunSubmitted;
        NewJob.PropertyChanged += OnNewJobPropertyChanged;
        JobDetails.RunAgainRequested += OnRunAgainRequested;
        JobsList.ReviewPlanRequested += OnReviewPlanRequested;
        JobsList.DeepVerificationDetailsRequested += OnDeepVerificationDetailsRequested;
        Profiles.RunWithDeepVerifyRequested += OnRunWithDeepVerifyRequested;
        Settings.DataCleared += OnDataCleared;
        var updates = new RuntimeConfigurationUpdates(ApplyConfiguration);
        Settings.ConfigurationChanged += updates.SettingsChanged;
        ServiceStatus.ConfigurationUpdates = updates;
        NewJob.ConfigurationUpdates = updates;
        // A terminal update can arrive before health does. Wait for the saved preference.
        ApplySoundPreference(false);
    }

    public bool ShowShellChrome => CurrentPage != AppPage.NewJob || !NewJob.UseFocusedRunShell;
    public bool ShouldNavigateToJobsForWindowClose => CurrentPage == AppPage.NewJob && NewJob.UseFocusedRunShell;

    public async Task InitializeStartupAsync(CancellationToken ct = default)
    {
        _newJobStartupInitialization = InitializeNewJobForStartupAsync();

        await Task.WhenAll(
            RefreshServiceStatusForStartupAsync(ct),
            RefreshJobsForStartupAsync(ct));
    }

    public async Task<bool> TryNavigateToJobsForWindowCloseAsync(CancellationToken ct = default)
    {
        if (!ShouldNavigateToJobsForWindowClose)
            return false;

        await NewJob.CloseFocusedSurfaceAsync(ct);
        if (ShouldNavigateToJobsForWindowClose) return true;
        CurrentPage = AppPage.Jobs;
        try { await JobsList.RefreshAsync(ct); }
        catch
        {
            // JobsList exposes refresh errors on the Jobs page; close-as-navigation should still land there.
        }

        return true;
    }

    private async Task RefreshServiceStatusForStartupAsync(CancellationToken ct)
    {
        try { await ServiceStatus.RefreshAsync(ct); }
        catch
        {
            // ServiceStatus owns connection state and error text for user-visible startup failures.
        }
    }

    private async Task RefreshJobsForStartupAsync(CancellationToken ct)
    {
        try { await JobsList.RefreshAsync(ct); }
        catch
        {
            // JobsList exposes refresh errors on the Jobs page.
        }
    }

    private async Task InitializeNewJobForStartupAsync()
    {
        try { await NewJob.InitializeFreshDefinitionAsync(); }
        catch
        {
            // Loading profile defaults are best effort; the Jobs page must remain usable.
        }
    }

    [RelayCommand]
    public void NavigateTo(AppPage page)
    {
        if (page == AppPage.NewJob && !NewJob.IsDefinitionInProgress)
            NewJob.BeginFreshDefinition();

        CurrentPage = page;
    }

    [RelayCommand]
    public async Task RefreshStatusAsync()
    {
        await ServiceStatus.RefreshAsync();

        switch (CurrentPage)
        {
            case AppPage.Jobs:
                await JobsList.RefreshAsync();
                break;
            case AppPage.WizardTasks:
                await WizardTasks.RefreshAsync();
                break;
            case AppPage.Profiles:
                await Profiles.RefreshAsync();
                break;
            case AppPage.Reports:
                await Reports.RefreshAsync();
                break;
        }
    }

    private async void OnRunAgainRequested(object? sender, string runId)
    {
        _newJobReturnPage = AppPage.Jobs;
        CurrentPage = AppPage.NewJob;
        await LoadNewJobViewAsync(
            () => NewJob.LoadJobDefinitionAsync(runId),
            $"Could not load run '{runId}' for rerun");
    }

    private async void OnReviewPlanRequested(object? sender, string runId)
    {
        _newJobReturnPage = AppPage.Jobs;
        CurrentPage = AppPage.NewJob;
        await LoadNewJobViewAsync(
            () => NewJob.LoadReviewedRunAsync(runId),
            $"Could not load retained review plan for run '{runId}'");
    }

    private async void OnDeepVerificationDetailsRequested(
        object? sender,
        DeepVerificationDetailsRequestedEventArgs e)
    {
        _newJobReturnPage = AppPage.Jobs;
        CurrentPage = AppPage.NewJob;
        await LoadNewJobViewAsync(
            () => NewJob.LoadDeepVerificationDetailsAsync(e.TaskId, e.DisplayName),
            $"Could not load deep verification details for task '{e.TaskId}'");
    }

    private async void OnRunRequested(object? sender, ProfileSummaryDto definition)
    {
        await StartRunFromProfileRequestAsync(definition);
    }

    private async void OnRunWithDeepVerifyRequested(object? sender, ProfileSummaryDto definition)
    {
        await StartRunFromProfileRequestAsync(definition, forceChecksumCompare: true);
    }

    public async Task StartRunFromProfileRequestAsync(
        ProfileSummaryDto definition,
        bool forceChecksumCompare = false,
        CancellationToken ct = default)
    {
        _newJobReturnPage = AppPage.Jobs;
        try
        {
            await EnsureNewJobStartupInitializedAsync(ct);
            CurrentPage = AppPage.NewJob;

            if (forceChecksumCompare)
                await NewJob.StartRunFromProfileWithDeepVerifyAsync(definition, ct);
            else
                await NewJob.StartRunFromProfileAsync(definition, ct);
        }
        catch (OperationCanceledException)
        {
            NewJob.WizardStatusText = "Run preparation was cancelled.";
            NewJob.NotifyAllCanExecute();
        }
        catch (Exception ex)
        {
            var name = string.IsNullOrWhiteSpace(definition.DisplayName)
                ? definition.Name
                : definition.DisplayName;
            NewJob.WizardStatusText = $"Could not start run '{name}': {ex.Message}";
            NewJob.NotifyAllCanExecute();
        }
    }

    private async Task LoadNewJobViewAsync(Func<Task> loadAsync, string failurePrefix)
    {
        try
        {
            await EnsureNewJobStartupInitializedAsync(CancellationToken.None);
            await loadAsync();
        }
        catch (OperationCanceledException)
        {
            NewJob.WizardStatusText = "Operation cancelled.";
            NewJob.NotifyAllCanExecute();
        }
        catch (Exception ex)
        {
            NewJob.WizardStatusText = $"{failurePrefix}: {ex.Message}";
            NewJob.NotifyAllCanExecute();
        }
    }

    private async Task EnsureNewJobStartupInitializedAsync(CancellationToken ct)
    {
        var initialization = _newJobStartupInitialization;
        if (initialization.IsCompleted)
            return;

        await initialization.WaitAsync(ct);
    }

    private async void OnRunSubmitted(object? sender, SubmittedRunEventArgs run)
    {
        _newJobReturnPage = AppPage.Jobs;
        JobsList.TrackSubmittedRun(run);

        try { await JobsList.RefreshAsync(); }
        catch
        {
            // Refresh errors are surfaced in the Jobs page view model.
        }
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
        await Profiles.RefreshAsync();
        await Reports.RefreshAsync();
        CurrentPage = AppPage.Jobs;
    }

    private void ApplyConfiguration(RuntimeConfigurationDto configuration)
    {
        var normalized = configuration.Validate();
        ApplySoundPreference(normalized.UserInterface.PlayCompletionSounds);
        NewJob.ApplyRuntimeConfiguration(normalized);
    }

    private void ApplySoundPreference(bool enabled)
    {
        JobsList.PlayCompletionSounds = enabled;
        JobDetails.PlayCompletionSounds = enabled;
        NewJob.PlayCompletionSounds = enabled;
    }

    partial void OnCurrentPageChanged(AppPage value) =>
        OnPropertyChanged(nameof(ShowShellChrome));

    private void OnNewJobPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NewJobWizardViewModel.UseFocusedRunShell) or nameof(NewJobWizardViewModel.CurrentStep))
            OnPropertyChanged(nameof(ShowShellChrome));
    }
}
