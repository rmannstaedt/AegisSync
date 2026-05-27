namespace AegisSync.Presentation;

public enum WizardStep
{
    Pairs,
    Preflight,
    Compare,
    PlanReview,
    Submit
}

// The 5-step New-Job wizard (UIConcept §5).
// Phase 8.1 wires real per-step ViewModels so the wizard drives the engine end-to-end
// through the master service's HTTP control channel — no CLI fallback.
//
// Step transitions:
//   Pairs       — collect left/right paths (ad-hoc or from a profile)        → Next requires IsReady
//   Preflight   — invoke /preflight                                          → Next requires zero Errors
//   Compare     — invoke /scan ×2 + /plan                                    → Next requires HasResult
//   PlanReview  — show the action list                                       → Next requires explicit approval
//   Submit      — POST /jobs/submit with the produced plan path              → terminal step
public partial class NewJobWizardViewModel : ObservableObject
{
    private readonly IMasterControlClient _client;
    private readonly IJobDraftStore? _draftStore;
    private readonly IClock _clock;
    private bool _applyingProfile;
    private bool _definitionSubmitted;
    private readonly List<WizardPair> _jobPairs = [];
    private readonly List<PlanResultDto> _reviewedPlans = [];
    private int _currentPairIndex;
    private string? _currentDraftId;
    private string? _currentJobDefinitionName;
    private bool _planReviewApprovedForSubmit;

    public FolderPairsStepViewModel PairsStep { get; }
    public PreflightStepViewModel PreflightStep { get; }
    public CompareStepViewModel CompareStep { get; }
    public PlanReviewStepViewModel PlanReviewStep { get; }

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
    private string? _draftMessage;

    public bool HasWizardStatus => !string.IsNullOrWhiteSpace(WizardStatusText);
    public bool CanSaveDraft => _draftStore is not null
        && PlanReviewStep.HasPlan
        && !string.IsNullOrWhiteSpace(JobName);

    public bool IsDefinitionInProgress =>
        !_definitionSubmitted &&
        (CurrentStep != WizardStep.Pairs ||
         !string.IsNullOrWhiteSpace(PairsStep.LeftPath) ||
         !string.IsNullOrWhiteSpace(PairsStep.RightPath) ||
         !string.IsNullOrWhiteSpace(JobName) ||
         PairsStep.SelectedProfile is not null ||
         PairsStep.JobPairs.Count > 0 ||
         !string.IsNullOrWhiteSpace(WizardStatusText));

    public string NavigationLabel => IsDefinitionInProgress ? "Job definition" : "New job";

    public event EventHandler<string>? JobDefinitionSaved;

    public string CurrentPairLabel => _jobPairs.Count == 0
        ? "Pair 1 of 1"
        : $"Pair {_currentPairIndex + 1} of {_jobPairs.Count}: {_jobPairs[_currentPairIndex].DisplayName}";

    public NewJobWizardViewModel(
        IMasterControlClient client,
        IFolderPicker? folderPicker = null,
        IJobDraftStore? draftStore = null,
        IClock? clock = null)
    {
        _client = client;
        _draftStore = draftStore;
        _clock = clock ?? new PresentationClock();
        PairsStep = new FolderPairsStepViewModel(folderPicker);
        PreflightStep = new PreflightStepViewModel(client);
        CompareStep = new CompareStepViewModel(client);
        PlanReviewStep = new PlanReviewStepViewModel();
        PairsStep.PropertyChanged += OnPairsStepPropertyChanged;
        PlanReviewStep.PropertyChanged += OnPlanReviewStepPropertyChanged;
    }

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    public async Task NextAsync(CancellationToken ct = default)
    {
        switch (CurrentStep)
        {
            case WizardStep.Pairs:
                // Advance and immediately run preflight.
                _definitionSubmitted = false;
                _currentDraftId = null;
                _planReviewApprovedForSubmit = false;
                DraftMessage = null;
                PairsStep.NormalizePathInputs();
                _jobPairs.Clear();
                _jobPairs.AddRange(PairsStep.ToPairs());
                _reviewedPlans.Clear();
                _currentPairIndex = 0;
                if (_jobPairs.Count == 0) return;
                if (!await SaveCurrentJobDefinitionAsync(ct)) return;
                AppendWizardStatus($"Preflight started for {CurrentPair.DisplayName}.");
                CurrentStep = WizardStep.Preflight;
                NotifyAllCanExecute();
                await PreflightStep.RunAsync(CurrentPair, ct);
                AppendWizardStatus(
                    $"Preflight complete for {CurrentPair.DisplayName}: " +
                    $"{PreflightStep.ErrorCount} error(s), {PreflightStep.WarningCount} warning(s), {PreflightStep.InfoCount} info.");
                NotifyAllCanExecute();
                return;

            case WizardStep.Preflight:
                // Advance to Compare and immediately scan + plan.
                AppendWizardStatus($"Compare started for {CurrentPair.DisplayName}.");
                CurrentStep = WizardStep.Compare;
                NotifyAllCanExecute();
                await CompareStep.RunAsync(CurrentPair, ct);
                if (CompareStep.PlanResult is not null)
                {
                    PlanReviewStep.Load(CompareStep.PlanResult);
                    PlanPath = CompareStep.PlanResult.PlanPath;
                    AppendWizardStatus(
                        $"Plan ready for {CurrentPair.DisplayName}: " +
                        $"{CompareStep.PlanResult.TotalActions:N0} action(s), {CompareStep.PlanResult.TotalCopyBytes:N0} byte(s).");
                }
                else if (!string.IsNullOrWhiteSpace(CompareStep.ErrorMessage))
                {
                    AppendWizardStatus($"Compare failed for {CurrentPair.DisplayName}: {CompareStep.ErrorMessage}");
                }
                NotifyAllCanExecute();
                return;

            case WizardStep.Compare:
                CurrentStep = WizardStep.PlanReview;
                NotifyAllCanExecute();
                return;

            case WizardStep.PlanReview:
                _planReviewApprovedForSubmit = PlanReviewStep.IsApproved;
                await SaveCurrentPlanApprovalsAsync(ct);
                AppendWizardStatus($"Plan review saved for {CurrentPair.DisplayName}.");
                if (_currentPairIndex + 1 < _jobPairs.Count)
                {
                    _currentPairIndex++;
                    _planReviewApprovedForSubmit = false;
                    PreflightStep.Reset();
                    CompareStep.Reset();
                    PlanReviewStep.Reset();
                    PlanPath = null;
                    AppendWizardStatus($"Preflight started for {CurrentPair.DisplayName}.");
                    CurrentStep = WizardStep.Preflight;
                    NotifyAllCanExecute();
                    await PreflightStep.RunAsync(CurrentPair, ct);
                    AppendWizardStatus(
                        $"Preflight complete for {CurrentPair.DisplayName}: " +
                        $"{PreflightStep.ErrorCount} error(s), {PreflightStep.WarningCount} warning(s), {PreflightStep.InfoCount} info.");
                }
                else
                {
                    CurrentStep = WizardStep.Submit;
                }
                NotifyAllCanExecute();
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
                if (_currentPairIndex > 0)
                {
                    _currentPairIndex--;
                    var previous = _reviewedPlans.ElementAtOrDefault(_currentPairIndex);
                    if (previous is not null)
                    {
                        PlanReviewStep.Load(previous);
                        PlanPath = previous.PlanPath;
                    }
                    CurrentStep = WizardStep.PlanReview;
                }
                else
                {
                    CurrentStep = WizardStep.Pairs;
                }
                break;
            case WizardStep.Compare:
                CompareStep.Reset();
                PlanReviewStep.Reset();
                PlanPath = null;
                CurrentStep = WizardStep.Preflight; break;
            case WizardStep.PlanReview:
                CurrentStep = WizardStep.Compare; break;
            case WizardStep.Submit:
                _planReviewApprovedForSubmit = false;
                CurrentStep = WizardStep.PlanReview; break;
        }
        NotifyAllCanExecute();
    }

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    public async Task SubmitAsync(CancellationToken ct = default)
    {
        NormalizeSubmitPathInputs();
        JobName = CleanJobName(JobName);
        if ((_reviewedPlans.Count == 0 && string.IsNullOrWhiteSpace(PlanPath)) ||
            string.IsNullOrWhiteSpace(EndpointJobsFolder) ||
            string.IsNullOrWhiteSpace(JobName)) return;

        IsSubmitting = true;
        SubmitMessage = null;
        try
        {
            await SaveCurrentPlanApprovalsAsync(ct);
            var planPaths = _reviewedPlans.Count > 0
                ? _reviewedPlans.Select(p => p.PlanPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                : [PlanPath!];
            var safetyOverrideApproved = _reviewedPlans.Count > 0 && _planReviewApprovedForSubmit;

            if (planPaths.Length == 1)
            {
                var result = await _client.SubmitAsync(new SubmitDto(
                    planPaths[0],
                    EndpointJobsFolder,
                    SafetyOverrideApproved: safetyOverrideApproved,
                    JobDefinitionName: _currentJobDefinitionName,
                    JobName: JobName), ct);
                LastSubmittedRunId = result.RunId;
                SubmitMessage = $"Submitted runId={result.RunId}.";
                AppendWizardStatus(SubmitMessage);
            }
            else
            {
                var plans = planPaths.Select((planPath, index) =>
                {
                    var pair = _jobPairs.ElementAtOrDefault(index);
                    return new SubmitGroupPlanDto(
                        PlanPath: planPath,
                        EndpointJobsFolder: EndpointJobsFolder!,
                        FolderPairId: pair?.Id,
                        DisplayName: pair?.DisplayName,
                        SafetyOverrideApproved: safetyOverrideApproved,
                        JobDefinitionName: _currentJobDefinitionName,
                        JobName: JobName);
                }).ToArray();

                var group = await _client.SubmitGroupAsync(new SubmitGroupDto(plans), ct);
                LastSubmittedRunId = group.GroupId;
                SubmitMessage =
                    $"Submitted job group {group.GroupId} with {group.Children.Count} folder-pair runs: " +
                    $"{string.Join(", ", group.Children.Select(c => c.RunId))}.";
                AppendWizardStatus(SubmitMessage);
            }
            _definitionSubmitted = true;
            NotifyDefinitionStateChanged();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            SubmitMessage = $"Submit failed: {ex.Message}";
            AppendWizardStatus(SubmitMessage);
        }
        finally
        {
            IsSubmitting = false;
        }
    }

    private async Task SaveCurrentPlanApprovalsAsync(CancellationToken ct)
    {
        var request = PlanReviewStep.ToApprovalRequest();
        if (request is null)
            return;

        var updated = await _client.SavePlanApprovalsAsync(request, ct);
        PlanReviewStep.Load(updated);
        PlanPath = updated.PlanPath;
        if (_reviewedPlans.Count > _currentPairIndex)
            _reviewedPlans[_currentPairIndex] = updated;
        else
            _reviewedPlans.Add(updated);
    }

    public bool CanGoNext => CurrentStep switch
    {
        WizardStep.Pairs => PairsStep.IsReady && !string.IsNullOrWhiteSpace(JobName),
        WizardStep.Preflight => PreflightStep.CanAdvance,
        WizardStep.Compare => CompareStep.HasResult,
        WizardStep.PlanReview => PlanReviewStep.IsApproved,
        WizardStep.Submit => false,
        _ => false
    };

    public bool CanGoBack => CurrentStep != WizardStep.Pairs;

    public bool CanSubmit => CurrentStep == WizardStep.Submit
        && (_reviewedPlans.Count > 0 || !string.IsNullOrWhiteSpace(PlanPath))
        && !string.IsNullOrWhiteSpace(EndpointJobsFolder)
        && !string.IsNullOrWhiteSpace(JobName)
        && !IsSubmitting;

    [RelayCommand(CanExecute = nameof(CanSaveDraft))]
    public async Task SaveDraftAsync(CancellationToken ct = default)
    {
        if (_draftStore is null || PlanReviewStep.Plan is null)
            return;

        try
        {
            var draft = BuildDraft();
            await _draftStore.SaveAsync(draft, ct);
            _currentDraftId = draft.DraftId;
            DraftMessage = $"Saved draft '{draft.DisplayName}'.";
            AppendWizardStatus(DraftMessage);
            NotifyDefinitionStateChanged();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            DraftMessage = $"Save draft failed: {ex.Message}";
        }
    }

    public async Task LoadDraftAsync(string draftId, CancellationToken ct = default)
    {
        if (_draftStore is null)
            throw new InvalidOperationException("Draft storage is not available.");

        var draft = await _draftStore.LoadAsync(draftId, ct)
            ?? throw new InvalidOperationException($"Draft '{draftId}' was not found.");

        LoadDraft(draft);
    }

    private void NormalizeSubmitPathInputs()
    {
        PlanPath = CleanPathText(PlanPath);
        EndpointJobsFolder = CleanPathText(EndpointJobsFolder);
    }

    private JobDraftDto BuildDraft()
    {
        var plans = CurrentDraftPlans();
        var pairs = CurrentDraftPairs();
        var savedAt = _clock.UtcNow;
        var draftId = _currentDraftId ?? CreateDraftId(savedAt);
        var displayName = CreateDraftDisplayName(plans, pairs);
        return new JobDraftDto(
            draftId,
            displayName,
            savedAt,
            EndpointJobsFolder,
            _currentPairIndex,
            pairs.Select(ToDraftPair).ToArray(),
            plans,
            JobName);
    }

    private IReadOnlyList<PlanResultDto> CurrentDraftPlans()
    {
        var plans = _reviewedPlans.ToList();
        if (PlanReviewStep.ToPlanResult() is { } currentPlan)
        {
            if (plans.Count > _currentPairIndex)
            {
                plans[_currentPairIndex] = currentPlan;
            }
            else
            {
                plans.Add(currentPlan);
            }
        }

        return plans;
    }

    private IReadOnlyList<WizardPair> CurrentDraftPairs() =>
        _jobPairs.Count > 0 ? _jobPairs.ToArray() : PairsStep.ToPairs();

    private static WizardPairDraftDto ToDraftPair(WizardPair pair) =>
        new(
            pair.Id,
            pair.DisplayName,
            pair.LeftPath,
            pair.RightPath,
            pair.SyncMode.ToString(),
            pair.CompareMode.ToString(),
            pair.ProfilePath);

    private static WizardPair FromDraftPair(WizardPairDraftDto pair) =>
        new()
        {
            Id = pair.Id,
            DisplayName = pair.DisplayName,
            LeftPath = pair.LeftPath,
            RightPath = pair.RightPath,
            SyncMode = Enum.TryParse<SyncMode>(pair.SyncMode, ignoreCase: true, out var syncMode)
                ? syncMode
                : SyncMode.OneWayLeftToRight,
            CompareMode = Enum.TryParse<CompareMode>(pair.CompareMode, ignoreCase: true, out var compareMode)
                ? compareMode
                : CompareMode.Checksum,
            ProfilePath = pair.ProfilePath
        };

    private static string CreateDraftId(DateTimeOffset savedAt) =>
        $"draft-{savedAt:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..31];

    private static string CreateDraftDisplayName(IReadOnlyList<PlanResultDto> plans, IReadOnlyList<WizardPair> pairs)
    {
        if (pairs.Count == 1)
            return $"{pairs[0].DisplayName} draft";

        if (pairs.Count > 1)
            return $"{pairs.Count} folder-pair draft";

        if (plans.Count == 1)
            return $"{Path.GetFileName(plans[0].PlanPath)} draft";

        return "New job draft";
    }

    private void LoadDraft(JobDraftDto draft)
    {
        _definitionSubmitted = false;
        _currentDraftId = draft.DraftId;
        _planReviewApprovedForSubmit = false;
        _jobPairs.Clear();
        _jobPairs.AddRange(draft.Pairs.Select(FromDraftPair));
        _reviewedPlans.Clear();
        _reviewedPlans.AddRange(draft.Plans);
        JobName = draft.JobName ?? draft.DisplayName.Replace(" draft", "", StringComparison.OrdinalIgnoreCase);
        _currentJobDefinitionName = string.IsNullOrWhiteSpace(JobName)
            ? null
            : CreateJobDefinitionStorageName(JobName);
        var indexCount = _jobPairs.Count > 0 ? _jobPairs.Count : _reviewedPlans.Count;
        _currentPairIndex = Math.Clamp(draft.CurrentPairIndex, 0, Math.Max(0, indexCount - 1));
        EndpointJobsFolder = draft.EndpointJobsFolder;
        PairsStep.LoadDraftPairs(_jobPairs);
        PreflightStep.Reset();
        CompareStep.Reset();
        var plan = _reviewedPlans.ElementAtOrDefault(_currentPairIndex);
        if (plan is not null)
        {
            PlanReviewStep.Load(plan);
            PlanPath = plan.PlanPath;
            CurrentStep = WizardStep.PlanReview;
        }
        else
        {
            PlanReviewStep.Reset();
            PlanPath = null;
            CurrentStep = WizardStep.Pairs;
        }

        DraftMessage = $"Loaded draft '{draft.DisplayName}'.";
        WizardStatusText = DraftMessage;
        NotifyAllCanExecute();
        NotifyDefinitionStateChanged();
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
        NotifyDefinitionStateChanged();
    }

    partial void OnPlanPathChanged(string? value) => SubmitCommand.NotifyCanExecuteChanged();
    partial void OnEndpointJobsFolderChanged(string? value) => SubmitCommand.NotifyCanExecuteChanged();
    partial void OnIsSubmittingChanged(bool value) => SubmitCommand.NotifyCanExecuteChanged();
    partial void OnJobNameChanged(string? value)
    {
        NotifyAllCanExecute();
        NotifyDefinitionStateChanged();
    }
    partial void OnWizardStatusTextChanged(string? value)
    {
        OnPropertyChanged(nameof(HasWizardStatus));
        NotifyDefinitionStateChanged();
    }

    /// <summary>Forces a re-evaluation of CanGoNext etc. when sub-VM state changes.</summary>
    public void NotifyAllCanExecute()
    {
        NextCommand.NotifyCanExecuteChanged();
        BackCommand.NotifyCanExecuteChanged();
        SubmitCommand.NotifyCanExecuteChanged();
        SaveDraftCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanSubmit));
        OnPropertyChanged(nameof(CanSaveDraft));
        OnPropertyChanged(nameof(CurrentPairLabel));
    }

    /// <summary>Loads saved job definitions into the Pairs step. Called on wizard open.</summary>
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

    public void BeginFreshDefinition()
    {
        _definitionSubmitted = false;
        _currentDraftId = null;
        _currentJobDefinitionName = null;
        _planReviewApprovedForSubmit = false;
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
        DraftMessage = null;
        CurrentStep = WizardStep.Pairs;
        NotifyAllCanExecute();
        NotifyDefinitionStateChanged();
    }

    public async Task LoadJobDefinitionAsync(string runId, CancellationToken ct = default)
    {
        BeginFreshDefinition();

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

            PairsStep.LoadDraftPairs(pairs);
            WizardStatusText = $"Loaded job '{definition.DisplayName}' from run {runId}.";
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
                $"Saved named job definition '{jobName}'. It is available under Jobs. " +
                "Drafts are created later from Plan review with Save as draft.");
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppendWizardStatus($"Could not save job definition '{jobName}': {ex.Message}");
            return false;
        }
    }

    /// <summary>Pulls a saved definition's enabled folder pairs into the Pairs step.</summary>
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
            LeftEndpointId: null,
            RightEndpointId: null,
            pair.SyncMode.ToString(),
            pair.CompareMode.ToString(),
            VerificationMode.ModifiedAndNewFilesOnly.ToString(),
            DeletePolicy.ReportOnly.ToString(),
            ConflictPolicy.LeaveUnresolved.ToString());

    private static WizardPair ToWizardPair(FolderPairDto pair) =>
        new()
        {
            Id = pair.Id,
            DisplayName = string.IsNullOrWhiteSpace(pair.DisplayName) ? pair.Id : pair.DisplayName,
            LeftPath = pair.LeftPath,
            RightPath = pair.RightPath,
            SyncMode = Enum.TryParse<SyncMode>(pair.SyncMode, ignoreCase: true, out var syncMode)
                ? syncMode
                : SyncMode.OneWayLeftToRight,
            CompareMode = Enum.TryParse<CompareMode>(pair.CompareMode, ignoreCase: true, out var compareMode)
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
            SyncMode = pair.SyncMode,
            CompareMode = pair.CompareMode,
            ProfilePath = null
        };

    private static string? CleanJobName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : name.Trim();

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
        if (e.PropertyName is nameof(PlanReviewStepViewModel.IsApproved)
            or nameof(PlanReviewStepViewModel.Plan))
        {
            NotifyAllCanExecute();
            SaveDraftCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanSaveDraft));
        }
    }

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

    private sealed class PresentationClock : IClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    }
}
