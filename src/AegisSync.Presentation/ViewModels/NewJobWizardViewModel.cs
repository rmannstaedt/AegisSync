namespace AegisSync.Presentation;

public enum WizardStep
{
    Pairs,
    Preflight,
    Compare,
    PlanReview,
    Submit
}

public sealed class SubmittedRunEventArgs : EventArgs
{
    public SubmittedRunEventArgs(
        string runId,
        bool isGroup,
        string? jobDefinitionName,
        string? displayName)
    {
        RunId = runId;
        IsGroup = isGroup;
        JobDefinitionName = jobDefinitionName;
        DisplayName = displayName;
    }

    public string RunId { get; }
    public bool IsGroup { get; }
    public string? JobDefinitionName { get; }
    public string? DisplayName { get; }
}

internal sealed record RetainedReviewLiveRun(
    string RunId,
    IReadOnlyList<RetainedReviewLiveChild> Children);

internal sealed record RetainedReviewLiveChild(
    int PlanIndex,
    string RunId);

// Run-preparation flow (UIConcept §5).
// Phase 8.1 wires real per-step ViewModels so the UI drives the engine end-to-end
// through the master service's HTTP control channel — no CLI fallback.
//
// Step transitions:
//   Pairs       — collect or load the named job definition         → prepare all enabled folder pairs
//   Prepare     — invoke /preflight, /scan ×2, /plan for each pair → combined review ready
//   PlanReview  — show one run-level action list                   → Run submits the reviewed combined plan
public partial class NewJobWizardViewModel : ObservableObject
{
    private readonly IOrchestratorControlClient _client;
    private bool _applyingProfile;
    private bool _definitionSubmitted;
    private readonly List<WizardPair> _jobPairs = [];
    private readonly List<PlanResultDto> _reviewedPlans = [];
    private int _currentPairIndex;
    private string? _currentJobDefinitionName;
    private bool _backFromFirstPrepareReturnsToJobs;
    private CancellationTokenSource? _destinationSpaceCheckCts;
    private int _destinationSpaceCheckVersion;
    private PreparationProgressScope? _preparationProgressScope;
    private RetainedReviewLiveRun? _retainedReviewLiveRun;
    private readonly Dictionary<string, int> _retainedReviewLastEventIndexes = new(StringComparer.Ordinal);
    private bool _isRefreshingRetainedReviewExecution;

    public FolderPairsStepViewModel PairsStep { get; }
    public PreflightStepViewModel PreflightStep { get; }
    public CompareStepViewModel CompareStep { get; }
    public PlanReviewStepViewModel PlanReviewStep { get; }
    public JobDetailsViewModel RunDetails { get; }

    [ObservableProperty]
    private WizardStep _currentStep = WizardStep.Pairs;

    [ObservableProperty]
    private string? _jobName;

    // The flat fields below remain so the existing "Submit plan" form keeps working
    // for users who bring a pre-built plan.json. The wizard-produced plan path also
    // flows into PlanPath after a successful Compare step.

    [ObservableProperty]
    private string? _planPath;

    [ObservableProperty]
    private string? _endpointJobsFolder;

    [ObservableProperty]
    private string? _submitMessage;

    [ObservableProperty]
    private string? _lastSubmittedRunId;

    [ObservableProperty]
    private bool _isSubmitting;

    [ObservableProperty]
    private string? _wizardStatusText;

    [ObservableProperty]
    private bool _playCompletionSounds = true;

    public bool HasWizardStatus => !string.IsNullOrWhiteSpace(WizardStatusText);
    public bool HasSubmitMessage => !string.IsNullOrWhiteSpace(SubmitMessage);

    public bool IsDefinitionInProgress =>
        !_definitionSubmitted &&
        (CurrentStep != WizardStep.Pairs ||
         !string.IsNullOrWhiteSpace(PairsStep.LeftPath) ||
         !string.IsNullOrWhiteSpace(PairsStep.RightPath) ||
         !string.IsNullOrWhiteSpace(JobName) ||
         PairsStep.SelectedProfile is not null ||
         PairsStep.JobPairs.Count > 0 ||
         !string.IsNullOrWhiteSpace(WizardStatusText));

    public string NavigationLabel => IsDefinitionInProgress ? "Run" : "Run job";

    public string PageTitle => string.IsNullOrWhiteSpace(JobName)
        ? "Run job"
        : $"Run: {JobName}";

    public string PlanReviewTitle => string.IsNullOrWhiteSpace(JobName)
        ? "Step 2 - Plan review"
        : $"Step 2 - Plan review: {JobName}";

    public string RunProgressTitle => string.IsNullOrWhiteSpace(JobName)
        ? "Step 3 - Run"
        : $"Step 3 - Run: {JobName}";

    public string CurrentStepLabel => CurrentStep switch
    {
        WizardStep.Preflight or WizardStep.Compare => "Prepare",
        WizardStep.PlanReview => "Plan review",
        WizardStep.Submit => "Run",
        _ => CurrentStep.ToString()
    };

    public string WorkflowLabel => "(Prepare → Plan review → Run)";

    public bool IsPrepareStep => CurrentStep is WizardStep.Preflight or WizardStep.Compare;
    public bool ShouldConfirmBackFromRunningPreparation =>
        CurrentStep == WizardStep.Compare && CompareStep.IsRunning;

    public event EventHandler<string>? JobDefinitionSaved;
    public event EventHandler? ReturnToJobsRequested;
    public event EventHandler<SubmittedRunEventArgs>? RunSubmitted;
    public event EventHandler? PreparationCompleted;

    public void ApplyRuntimeConfiguration(RuntimeConfigurationDto configuration)
    {
        var normalized = configuration.Validate();
        PlayCompletionSounds = normalized.UserInterface.PlayCompletionSounds;
        RunDetails.PlayCompletionSounds = PlayCompletionSounds;
        PlanReviewStep.ConfigurePlanSafety(normalized.PlanSafety);
    }

    public string CurrentPairLabel
    {
        get
        {
            if (_jobPairs.Count == 0)
                return "";

            if (CurrentStep == WizardStep.PlanReview || IsPreparedReviewReady)
                return _jobPairs.Count == 1
                    ? _jobPairs[0].DisplayName
                    : $"{_jobPairs.Count:N0} folder pairs prepared";

            if (IsPrepareStep && _jobPairs.Count > 1)
                return $"Preparing {_currentPairIndex + 1:N0} of {_jobPairs.Count:N0}: {_jobPairs[_currentPairIndex].DisplayName}";

            return _jobPairs[0].DisplayName;
        }
    }

    public bool IsFinalPlanReview => CurrentStep == WizardStep.PlanReview;
    public bool UseFocusedRunShell => CurrentStep is WizardStep.Preflight or WizardStep.Compare or WizardStep.PlanReview or WizardStep.Submit;
    public bool ShowNextButton => CurrentStep is not (WizardStep.PlanReview or WizardStep.Submit);
    public string NextButtonText => IsPrepareStep ? "Review plan" : "Next";
    public bool ShowRunButton => IsFinalPlanReview && PlanReviewStep.HasActions && !_definitionSubmitted;
    public bool ShowBuildReviewPlanPanel => IsPrepareStep;
    public bool ShowPreflightChecksPanel =>
        IsPrepareStep;
    public bool ShowPrepareWizardStatusPanel =>
        HasWizardStatus && IsPrepareStep;
    public bool HasPreparedPlanResult =>
        IsPrepareStep &&
        !CompareStep.IsRunning &&
        _reviewedPlans.Count > 0 &&
        PlanReviewStep.HasPlan;
    public string PreparedPlanStatusText
    {
        get
        {
            if (!HasPreparedPlanResult)
                return "";

            var actionCount = _reviewedPlans.Sum(p => p.TotalActions);
            if (actionCount == 0)
                return "No changes found.";

            var pairScope = _reviewedPlans.Count == 1
                ? ""
                : $" across {FormatCount(_reviewedPlans.Count, "folder pair", "folder pairs")}";
            return $"Plan ready: {FormatCount(actionCount, "action", "actions")}{pairScope}.";
        }
    }
    public string PreparedPlanGuidanceText => !HasPreparedPlanResult
        ? ""
        : HasReviewedPlansToSubmit
            ? "Review the planned actions on the next screen before running."
            : "This job is already up to date. There is no plan review needed.";
    public bool IsPreparedReviewReady =>
        CurrentStep == WizardStep.Compare &&
        !CompareStep.IsRunning &&
        HasReviewedPlansToSubmit &&
        PlanReviewStep.HasActions;

    public NewJobWizardViewModel(
        IOrchestratorControlClient client,
        IFolderPicker? folderPicker = null)
    {
        _client = client;
        PairsStep = new FolderPairsStepViewModel(folderPicker);
        PreflightStep = new PreflightStepViewModel(client);
        CompareStep = new CompareStepViewModel(client);
        PlanReviewStep = new PlanReviewStepViewModel();
        RunDetails = new JobDetailsViewModel(client);
        PairsStep.PropertyChanged += OnPairsStepPropertyChanged;
        PreflightStep.PropertyChanged += OnPreflightStepPropertyChanged;
        CompareStep.PropertyChanged += OnCompareStepPropertyChanged;
        PlanReviewStep.PropertyChanged += OnPlanReviewStepPropertyChanged;
    }

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    public async Task NextAsync(CancellationToken ct = default)
    {
        switch (CurrentStep)
        {
            case WizardStep.Pairs:
                await StartPreparedRunAsync(
                    saveDefinition: string.IsNullOrWhiteSpace(_currentJobDefinitionName),
                    ct);
                return;

            case WizardStep.Preflight:
                return;

            case WizardStep.Compare:
                if (IsPreparedReviewReady)
                {
                    CurrentStep = WizardStep.PlanReview;
                    NotifyAllCanExecute();
                }
                return;

            case WizardStep.PlanReview:
                return;
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    public void Back()
    {
        switch (CurrentStep)
        {
            case WizardStep.Preflight:
                PreflightStep.Reset();
                CompareStep.Reset();
                PlanReviewStep.Reset();
                PlanPath = null;
                ReturnToJobsOrPairs();
                break;
            case WizardStep.Compare:
                PreflightStep.Reset();
                CompareStep.Reset();
                PlanReviewStep.Reset();
                PlanPath = null;
                ReturnToJobsOrPairs();
                break;
            case WizardStep.PlanReview:
                CurrentStep = WizardStep.Compare;
                break;
            case WizardStep.Submit:
                ReturnToJobsOrPairs();
                break;
        }
        NotifyAllCanExecute();
    }

    public async Task BackFromUserAsync(CancellationToken ct = default)
    {
        if (ShouldConfirmBackFromRunningPreparation && CompareStep.CanCancel)
            await CompareStep.CancelAsync(ct);

        Back();
    }

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    public async Task SubmitAsync(CancellationToken ct = default)
    {
        NormalizeSubmitPathInputs();
        JobName = CleanJobName(JobName);

        if ((_reviewedPlans.Count == 0 && !PlanReviewStep.HasPlan && string.IsNullOrWhiteSpace(PlanPath)) ||
            string.IsNullOrWhiteSpace(EndpointJobsFolder) ||
            string.IsNullOrWhiteSpace(JobName)) return;

        IsSubmitting = true;
        SubmitMessage = null;
        try
        {
            await SaveCurrentPlanApprovalsAsync(ct);
            await RefreshDestinationSpaceBlockAsync(ct);
            if (PlanReviewStep.HasExecutionBlock)
            {
                SubmitMessage = PlanReviewStep.ExecutionBlockText;
                AppendWizardStatus(SubmitMessage);
                NotifyAllCanExecute();
                return;
            }

            var reviewedPlansToSubmit = _reviewedPlans
                .Select((plan, index) => new { Plan = plan, PairIndex = index })
                .Where(p => p.Plan.TotalActions > 0)
                .ToArray();
            if (_reviewedPlans.Count > 0 && reviewedPlansToSubmit.Length == 0)
            {
                SubmitMessage = "No changes found in any folder pair. There is nothing to run.";
                AppendWizardStatus(SubmitMessage);
                return;
            }

            var planPaths = _reviewedPlans.Count > 0
                ? reviewedPlansToSubmit.Select(p => p.Plan.PlanPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                : [PlanPath!];
            var safetyOverrideApproved = CurrentStep == WizardStep.PlanReview && PlanReviewStep.HasActions;
            var submittedRunIsGroup = false;

            if (planPaths.Length == 1)
            {
                var result = await _client.SubmitAsync(new SubmitDto(
                    planPaths[0],
                    EndpointJobsFolder,
                    SafetyOverrideApproved: safetyOverrideApproved,
                    JobDefinitionName: _currentJobDefinitionName,
                    JobName: JobName), ct);
                LastSubmittedRunId = result.RunId;
                SubmitMessage = $"Run started: {result.RunId}.";
                AppendWizardStatus(SubmitMessage);
            }
            else
            {
                var plans = reviewedPlansToSubmit.Select(reviewed =>
                {
                    var pair = _jobPairs.ElementAtOrDefault(reviewed.PairIndex);
                    return new SubmitGroupPlanDto(
                        PlanPath: reviewed.Plan.PlanPath,
                        EndpointJobsFolder: EndpointJobsFolder!,
                        FolderPairId: pair?.Id,
                        DisplayName: pair?.DisplayName,
                        SafetyOverrideApproved: safetyOverrideApproved,
                        JobDefinitionName: _currentJobDefinitionName,
                        JobName: JobName);
                }).ToArray();

                var group = await _client.SubmitGroupAsync(new SubmitGroupDto(plans), ct);
                LastSubmittedRunId = group.GroupId;
                submittedRunIsGroup = true;
                SubmitMessage =
                    $"Run group started: {group.GroupId} with {group.Children.Count} folder-pair runs: " +
                    $"{string.Join(", ", group.Children.Select(c => c.RunId))}.";
                AppendWizardStatus(SubmitMessage);
            }
            _definitionSubmitted = true;
            CurrentStep = WizardStep.Submit;
            NotifyAllCanExecute();
            NotifyDefinitionStateChanged();
            if (!string.IsNullOrWhiteSpace(LastSubmittedRunId))
            {
                if (submittedRunIsGroup)
                    await RunDetails.LoadGroupAsync(LastSubmittedRunId, ct);
                else
                    await RunDetails.LoadAsync(LastSubmittedRunId, ct);

                RunSubmitted?.Invoke(
                    this,
                    new SubmittedRunEventArgs(
                        LastSubmittedRunId,
                        submittedRunIsGroup,
                        _currentJobDefinitionName,
                        JobName));
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            SubmitMessage = $"Run failed: {ex.Message}";
            AppendWizardStatus(SubmitMessage);
        }
        finally
        {
            IsSubmitting = false;
        }
    }

    private async Task SaveCurrentPlanApprovalsAsync(CancellationToken ct)
    {
        var requests = PlanReviewStep.ToApprovalRequests();
        if (requests.Count == 0)
            return;

        foreach (var request in requests)
        {
            var updated = await _client.SavePlanApprovalsAsync(request, ct);
            RememberReviewedPlan(updated);
        }

        LoadCombinedPlanReviewFromReviewedPlans();
        PlanPath = PlanReviewStep.PlanPath;
    }

    private void RememberReviewedPlan(PlanResultDto plan)
    {
        var existingIndex = _reviewedPlans.FindIndex(p =>
            string.Equals(p.PlanPath, plan.PlanPath, StringComparison.OrdinalIgnoreCase));
        if (existingIndex >= 0)
        {
            _reviewedPlans[existingIndex] = plan;
            return;
        }

        if (_reviewedPlans.Count > _currentPairIndex)
            _reviewedPlans[_currentPairIndex] = plan;
        else
            _reviewedPlans.Add(plan);
    }

    private void LoadCombinedPlanReviewFromReviewedPlans()
    {
        var sources = _reviewedPlans
            .Select((plan, index) => SyncPlanReviewSource.FromPair(
                index,
                _jobPairs.ElementAtOrDefault(index),
                plan))
            .ToArray();

        PlanReviewStep.LoadCombined(sources);
    }

    private void QueueDestinationSpaceBlockRefresh()
    {
        if (!PlanReviewStep.HasPlan || _reviewedPlans.Count == 0)
            return;

        _destinationSpaceCheckCts?.Cancel();
        _destinationSpaceCheckCts?.Dispose();
        _destinationSpaceCheckCts = new CancellationTokenSource();
        var version = ++_destinationSpaceCheckVersion;
        _ = RefreshDestinationSpaceBlockForVersionAsync(version, _destinationSpaceCheckCts.Token);
    }

    private async Task RefreshDestinationSpaceBlockForVersionAsync(
        int version,
        CancellationToken cancellationToken)
    {
        try
        {
            await RefreshDestinationSpaceBlockAsync(cancellationToken);
            if (version != _destinationSpaceCheckVersion)
                return;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task RefreshDestinationSpaceBlockAsync(CancellationToken ct)
    {
        var requests = PlanReviewStep.ToApprovalRequests();
        if (requests.Count == 0)
        {
            PlanReviewStep.ExecutionBlockText = null;
            PlanReviewStep.IsCheckingExecutionSafety = false;
            NotifyAllCanExecute();
            return;
        }

        PlanReviewStep.IsCheckingExecutionSafety = true;
        NotifyAllCanExecute();

        try
        {
            var result = await _client.CheckDestinationSpaceAsync(
                new DestinationSpaceCheckRequestDto(requests),
                ct);
            var errors = result.Issues
                .Where(i => string.Equals(i.Severity, "Error", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            PlanReviewStep.ExecutionBlockText = errors.Length == 0
                ? null
                : "Cannot run yet: " + string.Join(" ", errors.Select(FormatPreflightIssueForUser));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            PlanReviewStep.ExecutionBlockText =
                "Cannot run yet: destination-space safety could not be proved. " + ex.Message;
        }
        finally
        {
            PlanReviewStep.IsCheckingExecutionSafety = false;
            NotifyAllCanExecute();
        }
    }

    private static string FormatPreflightIssueForUser(PreflightIssueDto issue)
    {
        var subject = string.IsNullOrWhiteSpace(issue.Subject)
            ? ""
            : $" ({issue.Subject})";
        return $"{issue.Message}{subject}";
    }

    public bool CanGoNext => CurrentStep switch
    {
        WizardStep.Pairs => PairsStep.IsReady && !string.IsNullOrWhiteSpace(JobName),
        WizardStep.Preflight => false,
        WizardStep.Compare => IsPreparedReviewReady,
        WizardStep.PlanReview => false,
        WizardStep.Submit => false,
        _ => false
    };

    public bool CanGoBack => CurrentStep != WizardStep.Pairs;

    public bool CanSubmit => !_definitionSubmitted
        && (CurrentStep == WizardStep.Submit || IsFinalPlanReview)
        && (_reviewedPlans.Count > 0 || PlanReviewStep.HasPlan || !string.IsNullOrWhiteSpace(PlanPath))
        && HasActionsReadyToSubmit
        && !PlanReviewStep.HasExecutionBlock
        && !PlanReviewStep.IsCheckingExecutionSafety
        && !string.IsNullOrWhiteSpace(EndpointJobsFolder)
        && !string.IsNullOrWhiteSpace(JobName)
        && !IsSubmitting;

    private bool HasReviewedPlansToSubmit => _reviewedPlans.Any(p => p.TotalActions > 0);
    private bool HasActionsReadyToSubmit =>
        _reviewedPlans.Count == 0
            ? CurrentStep == WizardStep.PlanReview
                ? PlanReviewStep.HasActions
                : !string.IsNullOrWhiteSpace(PlanPath)
            : HasReviewedPlansToSubmit || (CurrentStep == WizardStep.PlanReview && PlanReviewStep.HasActions);

    private void NormalizeSubmitPathInputs()
    {
        PlanPath = CleanPathText(PlanPath);
        EndpointJobsFolder = CleanPathText(EndpointJobsFolder);
    }

    private static string? CleanPathText(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        return path.Trim();
    }

    partial void OnCurrentStepChanged(WizardStep value)
    {
        NotifyAllCanExecute();
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(PlanReviewTitle));
        OnPropertyChanged(nameof(RunProgressTitle));
        OnPropertyChanged(nameof(UseFocusedRunShell));
        NotifyDefinitionStateChanged();
    }

    partial void OnPlanPathChanged(string? value) => SubmitCommand.NotifyCanExecuteChanged();
    partial void OnEndpointJobsFolderChanged(string? value) => SubmitCommand.NotifyCanExecuteChanged();
    partial void OnIsSubmittingChanged(bool value) => SubmitCommand.NotifyCanExecuteChanged();
    partial void OnJobNameChanged(string? value)
    {
        NotifyAllCanExecute();
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(PlanReviewTitle));
        OnPropertyChanged(nameof(RunProgressTitle));
        NotifyDefinitionStateChanged();
    }
    partial void OnWizardStatusTextChanged(string? value)
    {
        OnPropertyChanged(nameof(HasWizardStatus));
        OnPropertyChanged(nameof(ShowPrepareWizardStatusPanel));
        NotifyDefinitionStateChanged();
    }
    partial void OnSubmitMessageChanged(string? value) => OnPropertyChanged(nameof(HasSubmitMessage));

    /// <summary>Forces a re-evaluation of CanGoNext etc. when sub-VM state changes.</summary>
    public void NotifyAllCanExecute()
    {
        NextCommand.NotifyCanExecuteChanged();
        BackCommand.NotifyCanExecuteChanged();
        SubmitCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanSubmit));
        OnPropertyChanged(nameof(HasPreparedPlanResult));
        OnPropertyChanged(nameof(PreparedPlanStatusText));
        OnPropertyChanged(nameof(PreparedPlanGuidanceText));
        OnPropertyChanged(nameof(IsPreparedReviewReady));
        OnPropertyChanged(nameof(CurrentPairLabel));
        OnPropertyChanged(nameof(CurrentStepLabel));
        OnPropertyChanged(nameof(WorkflowLabel));
        OnPropertyChanged(nameof(IsPrepareStep));
        OnPropertyChanged(nameof(IsFinalPlanReview));
        OnPropertyChanged(nameof(UseFocusedRunShell));
        OnPropertyChanged(nameof(ShowNextButton));
        OnPropertyChanged(nameof(NextButtonText));
        OnPropertyChanged(nameof(ShowRunButton));
        OnPropertyChanged(nameof(ShowBuildReviewPlanPanel));
        OnPropertyChanged(nameof(ShowPreflightChecksPanel));
        OnPropertyChanged(nameof(ShowPrepareWizardStatusPanel));
        OnPropertyChanged(nameof(RunProgressTitle));
        OnPropertyChanged(nameof(ShouldConfirmBackFromRunningPreparation));
    }

    /// <summary>Refreshes service-derived defaults needed while preparing a run.</summary>
    public async Task RefreshProfilesAsync(CancellationToken ct = default)
    {
        try
        {
            var profiles = await _client.ListProfilesAsync(ct);
            PairsStep.AvailableProfiles.Clear();
            foreach (var p in profiles) PairsStep.AvailableProfiles.Add(p);
        }
        catch
        {
            // Profile listing is optional; ad-hoc pairs always work.
        }

        try
        {
            var health = await _client.GetHealthAsync(ct);
            if (string.IsNullOrWhiteSpace(EndpointJobsFolder) &&
                !string.IsNullOrWhiteSpace(health.EndpointJobsFolder))
            {
                EndpointJobsFolder = health.EndpointJobsFolder;
            }
            if (health.Configuration is not null)
                ApplyRuntimeConfiguration(health.Configuration);
        }
        catch
        {
            // The wizard can still collect paths while the service connection is recovering.
        }
    }

    public async Task InitializeFreshDefinitionAsync(CancellationToken ct = default)
    {
        BeginFreshDefinition();
        try { await _client.ClearWizardTasksAsync(ct); }
        catch
        {
            // Startup cleanup is best effort; local job-definition state is still reset.
        }
        await RefreshProfilesAsync(ct);
    }

    public async Task StartRunFromProfileAsync(ProfileSummaryDto summary, CancellationToken ct = default)
    {
        BeginFreshDefinition();
        await ClearCompletedWizardTasksBestEffortAsync(ct);
        _backFromFirstPrepareReturnsToJobs = true;
        CurrentStep = WizardStep.Preflight;
        WizardStatusText = $"Loading job '{summary.DisplayName}'...";
        NotifyAllCanExecute();

        await RefreshProfilesAsync(ct);
        await ApplyProfileAsync(summary, ct);
        if (PairsStep.IsReady && !string.IsNullOrWhiteSpace(JobName))
        {
            await StartPreparedRunAsync(saveDefinition: false, ct);
            return;
        }

        WizardStatusText = PairsStep.ProfileErrorMessage ??
            $"Could not load job '{summary.DisplayName}' for run.";
    }

    private async Task ClearCompletedWizardTasksBestEffortAsync(CancellationToken ct)
    {
        try { await _client.ClearCompletedWizardTasksAsync(ct); }
        catch
        {
            // Completed-task cleanup is best effort; a fresh run can still prepare normally.
        }
    }

    public void BeginFreshDefinition()
    {
        _definitionSubmitted = false;
        _currentJobDefinitionName = null;
        _backFromFirstPrepareReturnsToJobs = false;
        _retainedReviewLiveRun = null;
        _retainedReviewLastEventIndexes.Clear();
        _jobPairs.Clear();
        _reviewedPlans.Clear();
        _currentPairIndex = 0;
        PairsStep.Reset();
        JobName = null;
        PreflightStep.Reset();
        CompareStep.Reset();
        PlanReviewStep.Reset();
        PlanPath = null;
        SubmitMessage = null;
        LastSubmittedRunId = null;
        WizardStatusText = null;
        RunDetails.Clear();
        CurrentStep = WizardStep.Pairs;
        NotifyAllCanExecute();
        NotifyDefinitionStateChanged();
    }

    private void ReturnToJobsOrPairs()
    {
        if (_backFromFirstPrepareReturnsToJobs)
        {
            BeginFreshDefinition();
            ReturnToJobsRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        CurrentStep = WizardStep.Pairs;
    }

    public async Task LoadJobDefinitionAsync(string runId, CancellationToken ct = default)
    {
        BeginFreshDefinition();
        CurrentStep = WizardStep.Preflight;
        WizardStatusText = $"Loading run '{runId}'...";
        NotifyAllCanExecute();

        try
        {
            var definition = await _client.GetJobDefinitionAsync(runId, ct);
            if (definition is null)
            {
                WizardStatusText = $"Run '{runId}' was not found.";
                return;
            }

            JobName = definition.DisplayName;
            _currentJobDefinitionName = string.IsNullOrWhiteSpace(definition.JobDefinitionName)
                ? CreateJobDefinitionStorageName(definition.DisplayName)
                : definition.JobDefinitionName;

            var pairs = definition.FolderPairs
                .Where(p => p.IsEnabled)
                .Select(ToWizardPair)
                .ToArray();
            if (pairs.Length == 0)
            {
                WizardStatusText = $"Run '{runId}' did not contain any enabled folder pairs.";
                return;
            }

            PairsStep.LoadPairs(pairs);
            _backFromFirstPrepareReturnsToJobs = true;
            await StartPreparedRunAsync(saveDefinition: false, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            WizardStatusText = $"Could not load run '{runId}' for rerun: {ex.Message}";
        }
        finally
        {
            NotifyAllCanExecute();
            NotifyDefinitionStateChanged();
        }
    }

    public async Task LoadReviewedRunAsync(string runId, CancellationToken ct = default)
    {
        BeginFreshDefinition();
        _backFromFirstPrepareReturnsToJobs = true;
        _definitionSubmitted = true;
        CurrentStep = WizardStep.Preflight;
        WizardStatusText = $"Loading retained review plan for run '{runId}'...";
        NotifyAllCanExecute();

        try
        {
            var review = await _client.GetReviewPlansAsync(runId, ct);
            if (review is null || review.Plans.Count == 0)
            {
                WizardStatusText = $"Run '{runId}' does not have a retained review plan available.";
                return;
            }

            JobName = review.DisplayName;
            _currentJobDefinitionName = review.JobDefinitionName;
            _jobPairs.Clear();
            _jobPairs.AddRange(review.Plans
                .OrderBy(p => p.PlanIndex)
                .Select(ToWizardPair));
            _reviewedPlans.Clear();
            _reviewedPlans.AddRange(review.Plans.Select(p => p.Plan));

            PlanReviewStep.LoadCombined(review.Plans
                .OrderBy(p => p.PlanIndex)
                .Select(p => new SyncPlanReviewSource(
                    p.PlanIndex,
                    p.FolderPairId,
                    p.FolderPairDisplayName,
                    p.Plan))
                .ToArray());
            PlanPath = PlanReviewStep.PlanPath;
            SubmitMessage = "Showing the retained review plan with live execution state for an already-submitted run. This view will not submit another run.";
            WizardStatusText = "Retained review plan loaded with live execution state. This view is for inspection; it will not submit another run.";
            _retainedReviewLiveRun = await BuildRetainedReviewLiveRunAsync(runId, review, ct);
            _retainedReviewLastEventIndexes.Clear();
            CurrentStep = WizardStep.PlanReview;
            await RefreshReviewedRunExecutionAsync(ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            WizardStatusText = $"Could not load retained review plan for run '{runId}': {ex.Message}";
        }
        finally
        {
            NotifyAllCanExecute();
            NotifyDefinitionStateChanged();
        }
    }

    public async Task LoadRunDetailsAsync(string runId, CancellationToken ct = default)
    {
        BeginFreshDefinition();
        _backFromFirstPrepareReturnsToJobs = true;
        _definitionSubmitted = true;
        LastSubmittedRunId = runId;
        CurrentStep = WizardStep.Submit;
        WizardStatusText = $"Loading run details for run '{runId}'...";
        NotifyAllCanExecute();

        try
        {
            var group = await _client.GetJobGroupAsync(runId, ct);
            if (group is not null)
            {
                JobName = group.DisplayName;
                _currentJobDefinitionName = group.JobDefinitionName;
                await RunDetails.LoadGroupAsync(runId, ct);
            }
            else
            {
                await RunDetails.LoadAsync(runId, ct);
                JobName = RunDetails.Status?.DisplayName;
                _currentJobDefinitionName = RunDetails.Status?.JobDefinitionName;
            }

            WizardStatusText = $"Run details loaded for run '{runId}'.";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            WizardStatusText = $"Could not load run details for run '{runId}': {ex.Message}";
        }
        finally
        {
            NotifyAllCanExecute();
            NotifyDefinitionStateChanged();
        }
    }

    public bool CanRefreshReviewedRunExecution =>
        CurrentStep == WizardStep.PlanReview && _retainedReviewLiveRun is not null;

    public async Task RefreshReviewedRunExecutionAsync(CancellationToken ct = default)
    {
        if (!CanRefreshReviewedRunExecution || _isRefreshingRetainedReviewExecution)
            return;

        var liveRun = _retainedReviewLiveRun;
        if (liveRun is null)
            return;

        _isRefreshingRetainedReviewExecution = true;
        try
        {
            foreach (var child in liveRun.Children)
            {
                var since = _retainedReviewLastEventIndexes.GetValueOrDefault(child.RunId);
                var events = await _client.GetEventsAsync(child.RunId, since, ct);
                _retainedReviewLastEventIndexes[child.RunId] = since + events.Count;

                foreach (var ev in events)
                    PlanReviewStep.ApplyExecutionEvent(child.PlanIndex, ev);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        finally
        {
            _isRefreshingRetainedReviewExecution = false;
        }
    }

    private async Task<RetainedReviewLiveRun> BuildRetainedReviewLiveRunAsync(
        string runId,
        JobReviewPlansDto review,
        CancellationToken ct)
    {
        var group = await _client.GetJobGroupAsync(runId, ct);
        if (group is not null)
        {
            var planIndexes = review.Plans
                .Select(p => p.PlanIndex)
                .ToHashSet();
            var children = group.Children
                .Select((child, index) => new RetainedReviewLiveChild(index, child.RunId))
                .Where(child => planIndexes.Contains(child.PlanIndex))
                .ToArray();

            return new RetainedReviewLiveRun(runId, children);
        }

        var singlePlanIndex = review.Plans.Count == 0
            ? 0
            : review.Plans.Min(p => p.PlanIndex);
        return new RetainedReviewLiveRun(
            runId,
            [new RetainedReviewLiveChild(singlePlanIndex, runId)]);
    }

    private async Task StartPreparedRunAsync(bool saveDefinition, CancellationToken ct)
    {
        _definitionSubmitted = false;
        PairsStep.NormalizePathInputs();
        _jobPairs.Clear();
        _jobPairs.AddRange(PairsStep.ToPairs());
        _reviewedPlans.Clear();
        _currentPairIndex = 0;
        if (_jobPairs.Count == 0) return;
        if (saveDefinition && !await SaveCurrentJobDefinitionAsync(ct)) return;
        await RunPrepareForAllPairsAsync(ct);
    }

    private async Task RunPrepareForAllPairsAsync(CancellationToken ct)
    {
        _reviewedPlans.Clear();
        PlanReviewStep.Reset();
        PreflightStep.Reset();
        CompareStep.Reset();
        PlanPath = null;
        SubmitMessage = null;
        CurrentStep = WizardStep.Compare;
        CompareStep.StatusMessage = "Preparing run...";
        AppendWizardStatus("Preparation started.");
        NotifyAllCanExecute();

        try
        {
            var result = await _client.PrepareRunAsync(
                new RunPreparationRequestDto(
                    JobName,
                    _jobPairs.Select(ToRunPreparationPair).ToArray(),
                _currentJobDefinitionName),
                ct);
            PreflightStep.LoadResult(result.Preflight.Issues);
            AppendWizardStatus(
                $"Preflight complete: {FormatCount(PreflightStep.ErrorCount, "error", "errors")}, " +
                $"{FormatCount(PreflightStep.WarningCount, "warning", "warnings")}, " +
                $"{FormatCount(PreflightStep.InfoCount, "info item", "info items")}.");
            if (!PreflightStep.CanAdvance)
            {
                CompareStep.StatusMessage = null;
                CurrentStep = WizardStep.Preflight;
                NotifyAllCanExecute();
                return;
            }

            _reviewedPlans.AddRange(result.Plans);
            _currentPairIndex = 0;
            if (_reviewedPlans.Count > 0)
            {
                var totalActions = _reviewedPlans.Sum(plan => plan.TotalActions);
                var totalBytes = _reviewedPlans.Sum(plan => plan.TotalCopyBytes);
                var pairScope = _reviewedPlans.Count == 1
                    ? ""
                    : $" across {FormatCount(_reviewedPlans.Count, "folder pair", "folder pairs")}";
                AppendWizardStatus(
                    $"Plan ready: {FormatCount(totalActions, "action", "actions")}{pairScope}, " +
                    $"{FormatCount(totalBytes, "byte", "bytes")}.");
            }

            if (!HasReviewedPlansToSubmit)
            {
                LoadCombinedPlanReviewFromReviewedPlans();
                CompareStep.StatusMessage = "Preparation complete.";
                SubmitMessage = "No changes found in any folder pair. There is nothing to run.";
                AppendWizardStatus(SubmitMessage);
                CurrentStep = WizardStep.Compare;
                NotifyAllCanExecute();
                PreparationCompleted?.Invoke(this, EventArgs.Empty);
                return;
            }

            LoadCombinedPlanReviewFromReviewedPlans();
            await RefreshDestinationSpaceBlockAsync(ct);
            PlanPath = PlanReviewStep.PlanPath;
            CompareStep.StatusMessage = "Preparation complete.";
            AppendWizardStatus("Preparation complete. Review the generated plan before running.");
            CurrentStep = WizardStep.Compare;
            NotifyAllCanExecute();
            PreparationCompleted?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            CompareStep.ErrorMessage = ex.Message;
            CompareStep.StatusMessage = null;
            AppendWizardStatus($"Preparation failed: {ex.Message}");
            NotifyAllCanExecute();
        }
        finally
        {
            _preparationProgressScope = null;
        }
    }

    private async Task<PreparationProgressScope> CreatePreparationProgressScopeAsync(CancellationToken ct)
    {
        var startedAt = DateTimeOffset.UtcNow;
        if (_jobPairs.Count == 0)
            return new PreparationProgressScope(startedAt);

        try
        {
            var estimates = await Task.WhenAll(_jobPairs.SelectMany(pair =>
                new[]
                {
                    EstimateScanWorkAsync(pair.LeftPath, allowMissingAsEmpty: false, ct),
                    EstimateScanWorkAsync(pair.RightPath, allowMissingAsEmpty: true, ct)
                }));
            var known = estimates.Where(e => e is not null).Cast<ScanEstimateDto>().ToArray();
            if (known.Length == 0)
                return new PreparationProgressScope(startedAt);

            return new PreparationProgressScope(
                startedAt,
                totalFilesExpected: known.Sum(e => e.FileCount),
                totalBytesExpected: known.Sum(e => e.TotalBytes));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return new PreparationProgressScope(startedAt);
        }
    }

    private async Task<ScanEstimateDto?> EstimateScanWorkAsync(
        string folder,
        bool allowMissingAsEmpty,
        CancellationToken ct)
    {
        try
        {
            return await _client.EstimateScanAsync(
                new ScanEstimateRequestDto(folder, allowMissingAsEmpty),
                ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<bool> RunPrepareForCurrentPairAsync(
        IReadOnlyList<PreflightIssueDto> retainedIssues,
        CancellationToken ct)
    {
        var hasPreparedPair = _reviewedPlans.Count > 0;
        if (!hasPreparedPair)
        {
            PreflightStep.LoadResult(retainedIssues, hasRun: retainedIssues.Count > 0);
            CompareStep.Reset();
        }

        var pairLabel = DescribePairForStatus(CurrentPair);
        AppendWizardStatus($"Preflight started for {pairLabel}.");
        CurrentStep = hasPreparedPair ? WizardStep.Compare : WizardStep.Preflight;
        NotifyAllCanExecute();
        await PreflightStep.RunAsync(
            CurrentPair,
            retainedIssues,
            preserveDisplayWhileRunning: hasPreparedPair,
            ct);
        AppendWizardStatus(
            $"Preflight complete for {pairLabel}: " +
            $"{FormatCount(PreflightStep.ErrorCount, "error", "errors")}, " +
            $"{FormatCount(PreflightStep.WarningCount, "warning", "warnings")}, " +
            $"{FormatCount(PreflightStep.InfoCount, "info item", "info items")}.");
        NotifyAllCanExecute();
        if (PreflightStep.CanAdvance)
            return await RunCompareForCurrentPairAsync(ct);

        return false;
    }

    private async Task<bool> RunCompareForCurrentPairAsync(CancellationToken ct)
    {
        var preserveDisplayUntilUsefulProgress = _reviewedPlans.Count > 0;
        if (!preserveDisplayUntilUsefulProgress)
        {
            CompareStep.Reset();
            CompareStep.StatusMessage = "Scanning files...";
        }
        var pairLabel = DescribePairForStatus(CurrentPair);
        AppendWizardStatus($"Compare started for {pairLabel}.");
        try
        {
            CurrentStep = WizardStep.Compare;
            NotifyAllCanExecute();
            await CompareStep.RunAsync(
                CurrentPair,
                _preparationProgressScope,
                preserveDisplayUntilUsefulProgress,
                suppressPairCompletionStatus: _jobPairs.Count > 1,
                ct);
        }
        finally
        {
            NotifyAllCanExecute();
        }

        if (CompareStep.PlanResult is not null)
        {
            PlanPath = CompareStep.PlanResult.PlanPath;
            AppendWizardStatus(
                $"Plan ready for {pairLabel}: " +
                $"{FormatCount(CompareStep.PlanResult.TotalActions, "action", "actions")}, " +
                $"{FormatCount(CompareStep.PlanResult.TotalCopyBytes, "byte", "bytes")}.");
            RememberReviewedPlan(CompareStep.PlanResult);
            NotifyAllCanExecute();
            return true;
        }
        else if (!string.IsNullOrWhiteSpace(CompareStep.ErrorMessage))
        {
            AppendWizardStatus($"Compare failed for {pairLabel}: {CompareStep.ErrorMessage}");
        }

        NotifyAllCanExecute();
        return false;
    }

    private async Task<bool> SaveCurrentJobDefinitionAsync(CancellationToken ct)
    {
        var jobName = CleanJobName(JobName);
        if (jobName is null)
        {
            AppendWizardStatus("Enter a job name before continuing.");
            NotifyAllCanExecute();
            return false;
        }

        JobName = jobName;
        var definitionName = CreateJobDefinitionStorageName(jobName);
        var pairs = _jobPairs.Count > 0 ? _jobPairs.ToArray() : PairsStep.ToPairs();
        if (pairs.Count == 0)
            return false;
        pairs = pairs.Select(WithoutProfilePath).ToArray();
        _jobPairs.Clear();
        _jobPairs.AddRange(pairs);

        var profile = new ProfileDto(
            SchemaVersion: "1",
            Id: definitionName,
            Name: jobName,
            FolderPairs: pairs.Select(ToDefinitionPair).ToArray(),
            Endpoints: []);

        try
        {
            await _client.SaveProfileAsync(new SaveProfileRequestDto(definitionName, profile), ct);
            _currentJobDefinitionName = definitionName;
            JobDefinitionSaved?.Invoke(this, definitionName);
            AppendWizardStatus(
                $"Saved named job definition '{jobName}'. It is available under Jobs.");
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppendWizardStatus($"Could not save job definition '{jobName}': {ex.Message}");
            return false;
        }
    }

    /// <summary>Pulls a saved definition's enabled folder pairs into the run state.</summary>
    public async Task ApplyProfileAsync(ProfileSummaryDto summary, CancellationToken ct = default)
    {
        try
        {
            _applyingProfile = true;
            var profile = await _client.GetProfileAsync(summary.Name, ct);
            if (profile is null)
            {
                PairsStep.SetProfileError($"Job definition '{summary.Name}' was not found.");
                return;
            }
            if (profile.FolderPairs.Count == 0)
            {
                PairsStep.SetProfileError($"Job definition '{summary.Name}' has no folder pairs.");
                return;
            }
            JobName = string.IsNullOrWhiteSpace(profile.Name) ? summary.DisplayName : profile.Name;
            _currentJobDefinitionName = summary.Name;
            PairsStep.ApplyProfilePairs(summary, profile.FolderPairs);
            NotifyAllCanExecute();
            NotifyDefinitionStateChanged();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            PairsStep.SetProfileError($"Could not load job definition '{summary.Name}': {ex.Message}");
        }
        finally
        {
            _applyingProfile = false;
        }
    }

    private WizardPair CurrentPair => _jobPairs.Count > 0
        ? _jobPairs[_currentPairIndex]
        : PairsStep.ToPair() ?? new WizardPair();

    private static FolderPairDto ToDefinitionPair(WizardPair pair) =>
        new(
            pair.Id,
            pair.DisplayName,
            IsEnabled: true,
            pair.LeftPath,
            pair.RightPath,
            pair.LeftEndpointId,
            pair.RightEndpointId,
            pair.SyncMode.ToString(),
            pair.CompareMode.ToString(),
            VerificationMode.ModifiedAndNewFilesOnly.ToString(),
            DeletePolicy.ReportOnly.ToString(),
            ConflictPolicy.LeaveUnresolved.ToString());

    private static RunPreparationFolderPairDto ToRunPreparationPair(WizardPair pair) =>
        new(
            pair.Id,
            pair.DisplayName,
            IsEnabled: true,
            pair.LeftPath,
            pair.RightPath,
            pair.LeftEndpointId,
            pair.RightEndpointId,
            pair.SyncMode.ToString(),
            pair.CompareMode.ToString());

    private static WizardPair ToWizardPair(FolderPairDto pair) =>
        new()
        {
            Id = pair.Id,
            DisplayName = string.IsNullOrWhiteSpace(pair.DisplayName) ? pair.Id : pair.DisplayName,
            LeftPath = pair.LeftPath,
            RightPath = pair.RightPath,
            LeftEndpointId = pair.LeftEndpointId,
            RightEndpointId = pair.RightEndpointId,
            SyncMode = Enum.TryParse<SyncMode>(pair.SyncMode, ignoreCase: true, out var syncMode)
                ? syncMode
                : SyncMode.OneWayLeftToRight,
            CompareMode = Enum.TryParse<CompareMode>(pair.CompareMode, ignoreCase: true, out var compareMode)
                ? compareMode
                : CompareMode.Checksum,
            ProfilePath = null
        };

    private static WizardPair ToWizardPair(JobReviewPlanDto reviewPlan) =>
        new()
        {
            Id = string.IsNullOrWhiteSpace(reviewPlan.FolderPairId)
                ? $"pair-{reviewPlan.PlanIndex + 1}"
                : reviewPlan.FolderPairId!,
            DisplayName = string.IsNullOrWhiteSpace(reviewPlan.FolderPairDisplayName)
                ? $"Pair {reviewPlan.PlanIndex + 1}"
                : reviewPlan.FolderPairDisplayName,
            LeftPath = reviewPlan.Plan.LeftRoot,
            RightPath = reviewPlan.Plan.RightRoot,
            LeftEndpointId = null,
            RightEndpointId = null,
            SyncMode = Enum.TryParse<SyncMode>(reviewPlan.Plan.SyncMode, ignoreCase: true, out var syncMode)
                ? syncMode
                : SyncMode.OneWayLeftToRight,
            CompareMode = Enum.TryParse<CompareMode>(reviewPlan.Plan.CompareMode, ignoreCase: true, out var compareMode)
                ? compareMode
                : CompareMode.Checksum,
            ProfilePath = null
        };

    private static WizardPair WithoutProfilePath(WizardPair pair) =>
        new()
        {
            Id = pair.Id,
            DisplayName = pair.DisplayName,
            LeftPath = pair.LeftPath,
            RightPath = pair.RightPath,
            LeftEndpointId = pair.LeftEndpointId,
            RightEndpointId = pair.RightEndpointId,
            SyncMode = pair.SyncMode,
            CompareMode = pair.CompareMode,
            ProfilePath = null
        };

    private static string? CleanJobName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : name.Trim();

    private static string FormatCount(long count, string singular, string plural) =>
        $"{count:N0} {(count == 1 ? singular : plural)}";

    private static string DescribePairForStatus(WizardPair pair)
    {
        var pathLabel = $"{pair.LeftPath} {GetDirectionArrow(pair.SyncMode)} {pair.RightPath}";
        var displayName = pair.DisplayName?.Trim();
        if (string.IsNullOrWhiteSpace(displayName) ||
            IsGenericPairName(displayName, pair.Id))
        {
            return pathLabel;
        }

        return $"{displayName}: {pathLabel}";
    }

    private static string GetDirectionArrow(SyncMode syncMode) => syncMode switch
    {
        SyncMode.OneWayRightToLeft => "<-",
        SyncMode.TwoWay => "<->",
        _ => "->"
    };

    private static bool IsGenericPairName(string displayName, string? id)
    {
        if (!string.IsNullOrWhiteSpace(id) &&
            string.Equals(displayName, id, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return HasNumberedPrefix(displayName, "Pair ") ||
            HasNumberedPrefix(displayName, "Folder pair ");
    }

    private static bool HasNumberedPrefix(string value, string prefix) =>
        value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
        int.TryParse(value[prefix.Length..].Trim(), out _);

    private static string CreateJobDefinitionStorageName(string displayName)
    {
        var builder = new System.Text.StringBuilder();
        var lastWasSeparator = false;

        foreach (var ch in displayName.Trim())
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(char.ToLowerInvariant(ch));
                lastWasSeparator = false;
            }
            else if (ch is '-' or '_')
            {
                if (!lastWasSeparator)
                    builder.Append(ch);
                lastWasSeparator = true;
            }
            else if (!lastWasSeparator)
            {
                builder.Append('-');
                lastWasSeparator = true;
            }
        }

        var name = builder.ToString().Trim('-', '_');
        if (string.IsNullOrWhiteSpace(name))
            name = "job";

        return name.Length <= 80 ? name : name[..80].Trim('-', '_');
    }

    private void OnPairsStepPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FolderPairsStepViewModel.LeftPath)
            or nameof(FolderPairsStepViewModel.RightPath)
            or nameof(FolderPairsStepViewModel.SyncMode)
            or nameof(FolderPairsStepViewModel.CompareMode)
            or nameof(FolderPairsStepViewModel.SelectedProfile)
            or nameof(FolderPairsStepViewModel.ProfileErrorMessage))
        {
            NotifyAllCanExecute();
            NotifyDefinitionStateChanged();
        }

        if (!_applyingProfile &&
            e.PropertyName == nameof(FolderPairsStepViewModel.SelectedProfile) &&
            PairsStep.SelectedProfile is { } selected)
        {
            _ = ApplyProfileAsync(selected);
        }
    }

    private void OnPlanReviewStepPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlanReviewStepViewModel.CanAdvance)
            or nameof(PlanReviewStepViewModel.Plan)
            or nameof(PlanReviewStepViewModel.HasExecutionBlock)
            or nameof(PlanReviewStepViewModel.ExecutionBlockText)
            or nameof(PlanReviewStepViewModel.IsCheckingExecutionSafety))
        {
            NotifyAllCanExecute();
        }

        if (e.PropertyName == nameof(PlanReviewStepViewModel.ApprovalRevision))
            QueueDestinationSpaceBlockRefresh();
    }

    private void OnPreflightStepPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PreflightStepViewModel.HasIssues)
            or nameof(PreflightStepViewModel.HasErrorMessage)
            or nameof(PreflightStepViewModel.Issues)
            or nameof(PreflightStepViewModel.ErrorMessage))
        {
            OnPropertyChanged(nameof(ShowPreflightChecksPanel));
            OnPropertyChanged(nameof(ShowPrepareWizardStatusPanel));
            OnPropertyChanged(nameof(ShowBuildReviewPlanPanel));
        }
    }

    private void OnCompareStepPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CompareStepViewModel.IsRunning)
            or nameof(CompareStepViewModel.CanCancel)
            or nameof(CompareStepViewModel.ShowLiveProgressDetails)
            or nameof(CompareStepViewModel.HasShownLiveProgressDetails)
            or nameof(CompareStepViewModel.HasResult)
            or nameof(CompareStepViewModel.PlanResult)
            or nameof(CompareStepViewModel.HasErrorMessage)
            or nameof(CompareStepViewModel.ErrorMessage))
        {
            NotifyAllCanExecute();
        }
    }

    partial void OnPlayCompletionSoundsChanged(bool value) =>
        RunDetails.PlayCompletionSounds = value;

    private void AppendWizardStatus(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        WizardStatusText = string.IsNullOrWhiteSpace(WizardStatusText)
            ? message
            : WizardStatusText + Environment.NewLine + message;
    }

    private void NotifyDefinitionStateChanged()
    {
        OnPropertyChanged(nameof(IsDefinitionInProgress));
        OnPropertyChanged(nameof(NavigationLabel));
    }

}
