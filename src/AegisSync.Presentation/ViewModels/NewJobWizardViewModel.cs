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
//   PlanReview  — show the action list                                       → Next always enabled
//   Submit      — POST /jobs/submit with the produced plan path              → terminal step
public partial class NewJobWizardViewModel : ObservableObject
{
    private readonly IMasterControlClient _client;
    private bool _applyingProfile;
    private readonly List<WizardPair> _jobPairs = [];
    private readonly List<PlanResultDto> _reviewedPlans = [];
    private int _currentPairIndex;

    public FolderPairsStepViewModel PairsStep { get; }
    public PreflightStepViewModel PreflightStep { get; }
    public CompareStepViewModel CompareStep { get; }
    public PlanReviewStepViewModel PlanReviewStep { get; }

    [ObservableProperty]
    private WizardStep _currentStep = WizardStep.Pairs;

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

    public string CurrentPairLabel => _jobPairs.Count == 0
        ? "Pair 1 of 1"
        : $"Pair {_currentPairIndex + 1} of {_jobPairs.Count}: {_jobPairs[_currentPairIndex].DisplayName}";

    public NewJobWizardViewModel(
        IMasterControlClient client,
        IFolderPicker? folderPicker = null)
    {
        _client = client;
        PairsStep = new FolderPairsStepViewModel(folderPicker);
        PreflightStep = new PreflightStepViewModel(client);
        CompareStep = new CompareStepViewModel(client);
        PlanReviewStep = new PlanReviewStepViewModel();
        PairsStep.PropertyChanged += OnPairsStepPropertyChanged;
    }

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    public async Task NextAsync(CancellationToken ct = default)
    {
        switch (CurrentStep)
        {
            case WizardStep.Pairs:
                // Advance and immediately run preflight.
                _jobPairs.Clear();
                _jobPairs.AddRange(PairsStep.ToPairs());
                _reviewedPlans.Clear();
                _currentPairIndex = 0;
                if (_jobPairs.Count == 0) return;
                CurrentStep = WizardStep.Preflight;
                NotifyAllCanExecute();
                await PreflightStep.RunAsync(CurrentPair, ct);
                NotifyAllCanExecute();
                return;

            case WizardStep.Preflight:
                // Advance to Compare and immediately scan + plan.
                CurrentStep = WizardStep.Compare;
                NotifyAllCanExecute();
                await CompareStep.RunAsync(CurrentPair, ct);
                if (CompareStep.PlanResult is not null)
                {
                    PlanReviewStep.Load(CompareStep.PlanResult);
                    PlanPath = CompareStep.PlanResult.PlanPath;
                }
                NotifyAllCanExecute();
                return;

            case WizardStep.Compare:
                CurrentStep = WizardStep.PlanReview;
                NotifyAllCanExecute();
                return;

            case WizardStep.PlanReview:
                await SaveCurrentPlanApprovalsAsync(ct);
                if (_currentPairIndex + 1 < _jobPairs.Count)
                {
                    _currentPairIndex++;
                    PreflightStep.Reset();
                    CompareStep.Reset();
                    PlanReviewStep.Reset();
                    PlanPath = null;
                    CurrentStep = WizardStep.Preflight;
                    NotifyAllCanExecute();
                    await PreflightStep.RunAsync(CurrentPair, ct);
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
                CurrentStep = WizardStep.PlanReview; break;
        }
        NotifyAllCanExecute();
    }

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    public async Task SubmitAsync(CancellationToken ct = default)
    {
        if ((_reviewedPlans.Count == 0 && string.IsNullOrWhiteSpace(PlanPath)) ||
            string.IsNullOrWhiteSpace(EndpointJobsFolder)) return;

        IsSubmitting = true;
        SubmitMessage = null;
        try
        {
            await SaveCurrentPlanApprovalsAsync(ct);
            var planPaths = _reviewedPlans.Count > 0
                ? _reviewedPlans.Select(p => p.PlanPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                : [PlanPath!];

            if (planPaths.Length == 1)
            {
                var result = await _client.SubmitAsync(new SubmitDto(planPaths[0], EndpointJobsFolder), ct);
                LastSubmittedRunId = result.RunId;
                SubmitMessage = $"Submitted runId={result.RunId}.";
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
                        DisplayName: pair?.DisplayName);
                }).ToArray();

                var group = await _client.SubmitGroupAsync(new SubmitGroupDto(plans), ct);
                LastSubmittedRunId = group.GroupId;
                SubmitMessage =
                    $"Submitted job group {group.GroupId} with {group.Children.Count} folder-pair runs: " +
                    $"{string.Join(", ", group.Children.Select(c => c.RunId))}.";
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            SubmitMessage = $"Submit failed: {ex.Message}";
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
        WizardStep.Pairs => PairsStep.IsReady,
        WizardStep.Preflight => PreflightStep.CanAdvance,
        WizardStep.Compare => CompareStep.HasResult,
        WizardStep.PlanReview => true,
        WizardStep.Submit => false,
        _ => false
    };

    public bool CanGoBack => CurrentStep != WizardStep.Pairs;

    public bool CanSubmit => CurrentStep == WizardStep.Submit
        && (_reviewedPlans.Count > 0 || !string.IsNullOrWhiteSpace(PlanPath))
        && !string.IsNullOrWhiteSpace(EndpointJobsFolder)
        && !IsSubmitting;

    partial void OnCurrentStepChanged(WizardStep value) => NotifyAllCanExecute();
    partial void OnPlanPathChanged(string? value) => SubmitCommand.NotifyCanExecuteChanged();
    partial void OnEndpointJobsFolderChanged(string? value) => SubmitCommand.NotifyCanExecuteChanged();
    partial void OnIsSubmittingChanged(bool value) => SubmitCommand.NotifyCanExecuteChanged();

    /// <summary>Forces a re-evaluation of CanGoNext etc. when sub-VM state changes.</summary>
    public void NotifyAllCanExecute()
    {
        NextCommand.NotifyCanExecuteChanged();
        BackCommand.NotifyCanExecuteChanged();
        SubmitCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanSubmit));
        OnPropertyChanged(nameof(CurrentPairLabel));
    }

    /// <summary>Loads the available profiles into the Pairs step. Called on wizard open.</summary>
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
    }

    /// <summary>Pulls a profile's enabled folder pairs into the Pairs step.</summary>
    public async Task ApplyProfileAsync(ProfileSummaryDto summary, CancellationToken ct = default)
    {
        try
        {
            _applyingProfile = true;
            var profile = await _client.GetProfileAsync(summary.Name, ct);
            if (profile is null)
            {
                PairsStep.SetProfileError($"Profile '{summary.Name}' was not found.");
                return;
            }
            if (profile.FolderPairs.Count == 0)
            {
                PairsStep.SetProfileError($"Profile '{summary.Name}' has no folder pairs.");
                return;
            }
            PairsStep.ApplyProfilePairs(summary, profile.FolderPairs);
            NotifyAllCanExecute();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            PairsStep.SetProfileError($"Could not load profile '{summary.Name}': {ex.Message}");
        }
        finally
        {
            _applyingProfile = false;
        }
    }

    private WizardPair CurrentPair => _jobPairs.Count > 0
        ? _jobPairs[_currentPairIndex]
        : PairsStep.ToPair() ?? new WizardPair();

    private void OnPairsStepPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FolderPairsStepViewModel.LeftPath)
            or nameof(FolderPairsStepViewModel.RightPath)
            or nameof(FolderPairsStepViewModel.SyncMode)
            or nameof(FolderPairsStepViewModel.CompareMode))
        {
            NotifyAllCanExecute();
        }

        if (!_applyingProfile &&
            e.PropertyName == nameof(FolderPairsStepViewModel.SelectedProfile) &&
            PairsStep.SelectedProfile is { } selected)
        {
            _ = ApplyProfileAsync(selected);
        }
    }
}
