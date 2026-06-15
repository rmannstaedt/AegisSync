using System.Net;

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

public sealed record PreparationSummaryIssueViewModel(
    string Severity,
    string Message,
    bool IsSafetyWarning = false);

internal sealed record RetainedReviewLiveRun(
    string RunId,
    IReadOnlyList<RetainedReviewLiveChild> Children);

internal sealed record RetainedReviewLiveChild(
    int PlanIndex,
    string RunId);

internal enum SubmitMessagePresentation
{
    None,
    Standard,
    Success,
    Failure
}

// Run-preparation flow (UIConcept §5).
// Per-step ViewModels drive the engine end-to-end through the orchestrator service's HTTP
// control channel — no CLI fallback.
//
// Step transitions:
//   Pairs       — collect or load the named job definition         → prepare all enabled folder pairs
//   Prepare     — invoke orchestrator run-preparation task         → combined review ready
//   PlanReview  — show one run-level action list                   → Run submits the reviewed combined plan
public partial class NewJobWizardViewModel : ObservableObject
{
    private readonly IOrchestratorControlClient _client;
    private bool _applyingProfile;
    private bool _definitionSubmitted;
    private readonly List<WizardPair> _jobPairs = [];
    private readonly List<PlanResultDto> _reviewedPlans = [];
    private readonly List<int> _reviewedPlanPairIndexes = [];
    private string? _preparationWarningText;
    private int _currentPairIndex;
    private string? _currentJobDefinitionName;
    private bool _backFromFirstPrepareReturnsToJobs;
    private CancellationTokenSource? _activePreparationCts;
    private int _activePreparationGeneration;
    private CancellationTokenSource? _destinationSpaceCheckCts;
    private int _destinationSpaceCheckVersion;
    private RetainedReviewLiveRun? _retainedReviewLiveRun;
    private readonly Dictionary<string, int> _retainedReviewLastEventIndexes = new(StringComparer.Ordinal);
    private bool _isRefreshingRetainedReviewExecution;
    private string? _retainedReviewTerminalMessageRunId;
    private bool _hasPreparationSummaryForPlanReview;
    private SubmitMessagePresentation _submitMessagePresentation = SubmitMessagePresentation.None;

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
    private string? _submitMessage;

    [ObservableProperty]
    private string? _lastSubmittedRunId;

    [ObservableProperty]
    private bool _isSubmitting;

    [ObservableProperty]
    private string? _wizardStatusText;

    [ObservableProperty]
    private bool _playCompletionSounds = true;

    [ObservableProperty]
    private bool _isPreparationSummaryExpanded;

    [ObservableProperty]
    private bool _isPreparingPlanReview;

    public bool HasWizardStatus => !string.IsNullOrWhiteSpace(WizardStatusText);
    public bool HasSubmitMessage => !string.IsNullOrWhiteSpace(SubmitMessage);
    public bool IsSubmitMessageProminent =>
        _submitMessagePresentation is SubmitMessagePresentation.Success or SubmitMessagePresentation.Failure;
    public bool IsSubmitMessageSuccess => _submitMessagePresentation == SubmitMessagePresentation.Success;
    public bool IsSubmitMessageFailure => _submitMessagePresentation == SubmitMessagePresentation.Failure;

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
        : CurrentStep == WizardStep.PlanReview
            ? $"Review: {JobName}"
            : $"Run: {JobName}";

    public string PlanReviewTitle => string.IsNullOrWhiteSpace(JobName)
        ? "Review"
        : $"Review: {JobName}";

    public string RunProgressTitle => string.IsNullOrWhiteSpace(JobName)
        ? RunDetails.IsDeepVerification ? "Step 3 - Deep verify" : "Step 3 - Run"
        : RunDetails.IsDeepVerification ? $"Step 3 - Deep verify: {JobName}" : $"Step 3 - Run: {JobName}";

    public string CurrentStepLabel => CurrentStep switch
    {
        WizardStep.Preflight or WizardStep.Compare => "Prepare",
        WizardStep.PlanReview => "Plan review",
        WizardStep.Submit => "Run",
        _ => CurrentStep.ToString()
    };

    public string WorkflowLabel => "(Prepare → Plan review → Run)";

    public bool IsPrepareStep => CurrentStep is WizardStep.Preflight or WizardStep.Compare;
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
    public bool ShowNextButton => CurrentStep == WizardStep.Pairs;
    public string NextButtonText => IsPrepareStep ? "Review plan" : "Next";
    public bool ShowRunButton => IsFinalPlanReview && !IsPreparingPlanReview && PlanReviewStep.HasActions && !_definitionSubmitted;
    public bool ShowPreparationReviewSurface => IsPreparingPlanReview || IsFinalPlanReview;
    public bool ShowPreparationProgressArea => IsPreparingPlanReview;
    public bool ShowPlanReviewRows => IsFinalPlanReview && !IsPreparingPlanReview && PlanReviewStep.HasActions;
    public bool ShowBuildReviewPlanPanel => IsPrepareStep;
    public bool ShowPreflightChecksPanel =>
        IsPrepareStep &&
        (PreflightStep.HasErrorMessage ||
         PreflightStep.HasIssues ||
         PreflightStep.ErrorCount > 0 ||
         PreflightStep.WarningCount > 0);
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
    public string PreparedPlanGuidanceText
    {
        get
        {
            if (!HasPreparedPlanResult)
                return "";

            if (PlanReviewStep.HasPreparationWarning && HasReviewedPlansToSubmit)
                return "Review the skipped folder-pair warning before continuing to plan review for the remaining prepared actions.";

            if (PlanReviewStep.HasPreparationWarning)
                return "Review the skipped folder-pair warning before continuing to plan review.";

            return HasReviewedPlansToSubmit
                ? "Review the planned actions on the next screen before running."
                : "This job is already up to date. There is no plan review needed.";
        }
    }
    public bool ShowPreparationSummaryBand =>
        ShowPreparationReviewSurface && _hasPreparationSummaryForPlanReview;
    public bool ShowPreparationSummaryDetails =>
        ShowPreparationSummaryBand && IsPreparationSummaryExpanded;
    public string PreparationSummaryTitle =>
        !ShowPreparationSummaryBand
            ? ""
            : IsPreparingPlanReview
                ? PreparationInProgressTitle
                : "Preparation complete.";
    private string PreparationInProgressTitle =>
        CompareStep.HasErrorMessage ||
        (PreflightStep.HasRun && !PreflightStep.CanAdvance)
            ? "Preparation stopped."
            : !CompareStep.IsRunning && PreflightStep.HasRun
                ? "Preparation complete."
                : "Preparing run...";
    public string PreparationSummaryToggleText =>
        IsPreparationSummaryExpanded ? "Hide details" : "Details";
    public string PreparationSummaryText
    {
        get
        {
            if (!ShowPreparationSummaryBand)
                return "";

            var actionCount = _reviewedPlans.Sum(p => p.TotalActions);
            var totalBytes = _reviewedPlans.Sum(p => p.TotalCopyBytes);
            var parts = new List<string>
            {
                FormatCount(PreflightStep.ErrorCount, "error", "errors"),
                FormatCount(PreflightStep.WarningCount + PreparationSafetyWarningCount, "warning", "warnings")
            };

            if (_reviewedPlans.Count > 0)
                parts.Add(FormatCount(_reviewedPlans.Count, "folder pair", "folder pairs"));

            var skippedPairCount = PreparationSkippedPairCount;
            if (skippedPairCount > 0)
                parts.Add($"{FormatCount(skippedPairCount, "folder pair", "folder pairs")} skipped");
            else if (PlanReviewStep.HasPreparationWarning)
                parts.Add("skipped folder-pair warning");

            if (IsPreparingPlanReview)
            {
                if (_reviewedPlans.Count == 0 && _jobPairs.Count > 0)
                    parts.Add(FormatCount(_jobPairs.Count, "folder pair", "folder pairs"));

                if (PreflightStep.HasRun && !PreflightStep.CanAdvance)
                    parts.Add("blocked");
                else if (!CompareStep.IsRunning && PlanReviewStep.HasNoActions)
                    parts.Add("no changes found");
                else
                    parts.Add("preparing");

                return string.Join(" · ", parts);
            }

            if (PlanReviewStep.HasNoActions)
                parts.Add("no changes found");
            else
                parts.Add(FormatCount(actionCount, "action", "actions"));
            parts.Add($"data≈{PlanReviewDisplayFormatter.FormatDisplayBytes(totalBytes)}");
            return string.Join(" · ", parts);
        }
    }
    public IReadOnlyList<PreparationSummaryIssueViewModel> PreparationSummaryIssues
    {
        get
        {
            if (!ShowPreparationSummaryBand)
                return [];

            var issues = PreflightStep.Issues
                .Select(issue => new PreparationSummaryIssueViewModel(
                    issue.Severity,
                    issue.Message))
                .ToList();

            foreach (var warning in PreparationSafetyWarnings())
            {
                issues.Add(new PreparationSummaryIssueViewModel(
                    "Warning",
                    warning,
                    IsSafetyWarning: true));
            }

            return issues;
        }
    }
    public bool HasPreparationSummaryIssues => PreparationSummaryIssues.Count > 0;
    public bool IsPreparedReviewReady =>
        CurrentStep == WizardStep.Compare &&
        !CompareStep.IsRunning &&
        PlanReviewStep.HasPlan &&
        (PlanReviewStep.HasActions || PlanReviewStep.HasPreparationWarning);
    public bool CanCloseFocusedSurface => CurrentStep is not WizardStep.Pairs;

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

    [RelayCommand]
    private void TogglePreparationSummary()
    {
        IsPreparationSummaryExpanded = !IsPreparationSummaryExpanded;
    }

    [RelayCommand(CanExecute = nameof(CanCloseFocusedSurface))]
    public async Task CloseFocusedSurfaceAsync(CancellationToken ct = default)
    {
        if (IsPreparingPlanReview && CompareStep.CanCancel)
            await CompareStep.CancelAsync(ct);

        CancelActivePreparation();
        IsPreparingPlanReview = false;
        PreflightStep.Reset();
        CompareStep.Reset();
        PlanReviewStep.Reset();
        PlanPath = null;
        ReturnToJobsOrPairs();
        NotifyAllCanExecute();
    }

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    public async Task SubmitAsync(CancellationToken ct = default)
    {
        NormalizeSubmitPathInputs();
        JobName = CleanJobName(JobName);

        if ((_reviewedPlans.Count == 0 && !PlanReviewStep.HasPlan && string.IsNullOrWhiteSpace(PlanPath)) ||
            string.IsNullOrWhiteSpace(JobName)) return;

        IsSubmitting = true;
        SetSubmitMessage(null);
        try
        {
            await SaveCurrentPlanApprovalsAsync(ct);
            await RefreshDestinationSpaceBlockAsync(ct);
            if (PlanReviewStep.HasExecutionBlock)
            {
                SetSubmitMessage(PlanReviewStep.ExecutionBlockText, SubmitMessagePresentation.Failure);
                AppendWizardStatus(SubmitMessage);
                NotifyAllCanExecute();
                return;
            }

            var reviewedPlansToSubmit = _reviewedPlans
                .Select((plan, index) => new { Plan = plan, PairIndex = ReviewedPlanPairIndex(index) })
                .Where(p => p.Plan.TotalActions > 0)
                .ToArray();
            if (_reviewedPlans.Count > 0 && reviewedPlansToSubmit.Length == 0)
            {
                SetSubmitMessage("No changes found in any folder pair. There is nothing to run.");
                AppendWizardStatus(SubmitMessage);
                return;
            }

            var planPaths = _reviewedPlans.Count > 0
                ? reviewedPlansToSubmit.Select(p => p.Plan.PlanPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                : [PlanPath!];
            var safetyOverrideApproved = CurrentStep == WizardStep.PlanReview && PlanReviewStep.HasActions;
            var submittedRunIsGroup = false;
            IReadOnlyList<RetainedReviewLiveChild> submittedChildren = [];

            if (planPaths.Length == 1)
            {
                string? folderPairId = null;
                if (reviewedPlansToSubmit.Length == 1)
                {
                    var pair = _jobPairs.ElementAtOrDefault(reviewedPlansToSubmit[0].PairIndex);
                    folderPairId = pair?.Id;
                }
                else if (_jobPairs.Count == 1)
                {
                    folderPairId = _jobPairs[0].Id;
                }

                var result = await _client.SubmitAsync(new SubmitDto(
                    planPaths[0],
                    SafetyOverrideApproved: safetyOverrideApproved,
                    JobDefinitionName: _currentJobDefinitionName,
                    JobName: JobName,
                    FolderPairId: folderPairId), ct);
                LastSubmittedRunId = result.RunId;
                SetSubmitMessage("Run started.");
                AppendWizardStatus(SubmitMessage);
                var planIndex = reviewedPlansToSubmit.Length == 1
                    ? reviewedPlansToSubmit[0].PairIndex
                    : 0;
                submittedChildren = [new RetainedReviewLiveChild(planIndex, result.RunId)];
            }
            else
            {
                var plans = reviewedPlansToSubmit.Select(reviewed =>
                {
                    var pair = _jobPairs.ElementAtOrDefault(reviewed.PairIndex);
                    return new SubmitGroupPlanDto(
                        PlanPath: reviewed.Plan.PlanPath,
                        FolderPairId: pair?.Id,
                        DisplayName: pair?.DisplayName,
                        SafetyOverrideApproved: safetyOverrideApproved,
                        JobDefinitionName: _currentJobDefinitionName,
                        JobName: JobName);
                }).ToArray();

                var group = await _client.SubmitGroupAsync(new SubmitGroupDto(plans), ct);
                LastSubmittedRunId = group.GroupId;
                submittedRunIsGroup = true;
                SetSubmitMessage($"Run started for {FormatCount(group.Children.Count, "folder pair", "folder pairs")}.");
                AppendWizardStatus(SubmitMessage);
                submittedChildren = group.Children
                    .Select((child, index) => new RetainedReviewLiveChild(
                        reviewedPlansToSubmit.ElementAtOrDefault(index)?.PairIndex ?? index,
                        child.RunId))
                    .ToArray();
            }
            _definitionSubmitted = true;
            if (CurrentStep == WizardStep.PlanReview && PlanReviewStep.HasPlan && !string.IsNullOrWhiteSpace(LastSubmittedRunId))
            {
                _retainedReviewLiveRun = new RetainedReviewLiveRun(LastSubmittedRunId, submittedChildren);
                _retainedReviewLastEventIndexes.Clear();
                _retainedReviewTerminalMessageRunId = null;
            }
            else
            {
                CurrentStep = WizardStep.Submit;
            }
            NotifyAllCanExecute();
            NotifyDefinitionStateChanged();
            if (!string.IsNullOrWhiteSpace(LastSubmittedRunId))
            {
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
            SetSubmitMessage($"Run failed: {ex.Message}", SubmitMessagePresentation.Failure);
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

    private void RememberPreparedPairResults(IReadOnlyList<RunPreparationPairResultDto> pairResults)
    {
        _reviewedPlans.Clear();
        _reviewedPlanPairIndexes.Clear();
        foreach (var pairResult in pairResults)
        {
            if (!string.Equals(pairResult.Status, "Planned", StringComparison.Ordinal) ||
                pairResult.Plan is null)
            {
                continue;
            }

            _reviewedPlans.Add(pairResult.Plan);
            _reviewedPlanPairIndexes.Add(FolderPairIndex(pairResult.FolderPairId));
        }

        _preparationWarningText = BuildPreparationWarningText(pairResults);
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
        {
            _reviewedPlans[_currentPairIndex] = plan;
            if (_reviewedPlanPairIndexes.Count > _currentPairIndex)
                _reviewedPlanPairIndexes[_currentPairIndex] = _currentPairIndex;
        }
        else
        {
            _reviewedPlans.Add(plan);
            _reviewedPlanPairIndexes.Add(_currentPairIndex);
        }
    }

    private void LoadCombinedPlanReviewFromReviewedPlans()
    {
        var sources = _reviewedPlans
            .Select((plan, index) => SyncPlanReviewSource.FromPair(
                ReviewedPlanPairIndex(index),
                _jobPairs.ElementAtOrDefault(ReviewedPlanPairIndex(index)),
                plan))
            .ToArray();

        PlanReviewStep.LoadCombined(sources);
        PlanReviewStep.PreparationWarningText = _preparationWarningText;
    }

    private int ReviewedPlanPairIndex(int reviewedPlanIndex) =>
        reviewedPlanIndex >= 0 && reviewedPlanIndex < _reviewedPlanPairIndexes.Count
            ? _reviewedPlanPairIndexes[reviewedPlanIndex]
            : reviewedPlanIndex;

    private int FolderPairIndex(string folderPairId)
    {
        var index = _jobPairs.FindIndex(pair =>
            string.Equals(pair.Id, folderPairId, StringComparison.Ordinal));
        return index >= 0 ? index : _reviewedPlans.Count;
    }

    private static string? BuildPreparationWarningText(IReadOnlyList<RunPreparationPairResultDto> pairResults)
    {
        var failed = pairResults
            .Where(pair => string.Equals(pair.Status, "SkippedFailed", StringComparison.Ordinal))
            .ToArray();
        if (failed.Length == 0)
            return null;

        var names = string.Join(
            "; ",
            failed.Select(pair =>
            {
                var name = string.IsNullOrWhiteSpace(pair.DisplayName)
                    ? pair.FolderPairId
                    : pair.DisplayName;
                var message = string.IsNullOrWhiteSpace(pair.FailureMessage)
                    ? "preparation failed"
                    : pair.FailureMessage;
                return $"{name}: {message}";
            }));
        return $"{FormatCount(failed.Length, "folder pair", "folder pairs")} skipped during preparation and will not contribute plan actions or submitted job actions: {names}";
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

    public bool CanSubmit => !_definitionSubmitted
        && (CurrentStep == WizardStep.Submit || IsFinalPlanReview)
        && !IsPreparingPlanReview
        && (_reviewedPlans.Count > 0 || PlanReviewStep.HasPlan || !string.IsNullOrWhiteSpace(PlanPath))
        && HasActionsReadyToSubmit
        && !PlanReviewStep.HasExecutionBlock
        && !PlanReviewStep.IsCheckingExecutionSafety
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
        OnPropertyChanged(nameof(ShowPreparationReviewSurface));
        OnPropertyChanged(nameof(ShowPreparationProgressArea));
        OnPropertyChanged(nameof(ShowPlanReviewRows));
        NotifyPreparationSummaryChanged();
        NotifyDefinitionStateChanged();
    }

    partial void OnPlanPathChanged(string? value) => SubmitCommand.NotifyCanExecuteChanged();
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
        NotifyPreparationSummaryChanged();
        NotifyDefinitionStateChanged();
    }
    partial void OnIsPreparationSummaryExpandedChanged(bool value)
    {
        NotifyPreparationSummaryChanged();
    }
    partial void OnIsPreparingPlanReviewChanged(bool value)
    {
        NotifyAllCanExecute();
        OnPropertyChanged(nameof(PageTitle));
        NotifyPreparationSummaryChanged();
    }
    partial void OnSubmitMessageChanged(string? value) => OnPropertyChanged(nameof(HasSubmitMessage));

    private void SetSubmitMessage(
        string? message,
        SubmitMessagePresentation presentation = SubmitMessagePresentation.Standard)
    {
        var nextPresentation = string.IsNullOrWhiteSpace(message)
            ? SubmitMessagePresentation.None
            : presentation;

        if (_submitMessagePresentation != nextPresentation)
        {
            _submitMessagePresentation = nextPresentation;
            NotifySubmitMessagePresentationChanged();
        }

        SubmitMessage = message;
    }

    private void NotifySubmitMessagePresentationChanged()
    {
        OnPropertyChanged(nameof(IsSubmitMessageProminent));
        OnPropertyChanged(nameof(IsSubmitMessageSuccess));
        OnPropertyChanged(nameof(IsSubmitMessageFailure));
    }

    /// <summary>Forces a re-evaluation of CanGoNext etc. when sub-VM state changes.</summary>
    public void NotifyAllCanExecute()
    {
        NextCommand.NotifyCanExecuteChanged();
        CloseFocusedSurfaceCommand.NotifyCanExecuteChanged();
        SubmitCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(CanCloseFocusedSurface));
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
        OnPropertyChanged(nameof(ShowPreparationReviewSurface));
        OnPropertyChanged(nameof(ShowPreparationProgressArea));
        OnPropertyChanged(nameof(ShowPlanReviewRows));
        OnPropertyChanged(nameof(ShowBuildReviewPlanPanel));
        OnPropertyChanged(nameof(ShowPreflightChecksPanel));
        OnPropertyChanged(nameof(ShowPrepareWizardStatusPanel));
        NotifyPreparationSummaryChanged();
        OnPropertyChanged(nameof(RunProgressTitle));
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
            // The wizard can still finish loading runtime defaults while profile listing recovers.
        }

        try
        {
            var health = await _client.GetHealthAsync(ct);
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
        await StartRunFromProfileAsync(summary, forceChecksumCompare: false, ct);
    }

    public async Task StartRunFromProfileWithDeepVerifyAsync(ProfileSummaryDto summary, CancellationToken ct = default)
    {
        await StartRunFromProfileAsync(summary, forceChecksumCompare: true, ct);
    }

    private async Task StartRunFromProfileAsync(
        ProfileSummaryDto summary,
        bool forceChecksumCompare,
        CancellationToken ct)
    {
        var displayName = string.IsNullOrWhiteSpace(summary.DisplayName)
            ? summary.Name
            : summary.DisplayName;

        BeginFreshDefinition();
        _backFromFirstPrepareReturnsToJobs = true;
        JobName = displayName;
        CurrentStep = WizardStep.PlanReview;
        IsPreparingPlanReview = true;
        SetPreparationSummaryAvailable(true);
        WizardStatusText = $"Loading job '{displayName}'...";
        PreflightStep.BeginRunPreparation();
        CompareStep.BeginRunPreparationStartup("Loading job definition...");
        NotifyAllCanExecute();
        await Task.Yield();

        await ApplyProfileAsync(summary, ct);
        if (PairsStep.IsReady && !string.IsNullOrWhiteSpace(JobName))
        {
            if (forceChecksumCompare)
                ForceLoadedPairsToChecksumCompare();

            await StartPreparedRunAsync(saveDefinition: false, ct);
            return;
        }

        CompareStep.IsRunning = false;
        CompareStep.IsLiveProgressIndeterminate = false;
        CompareStep.ActivitySummaryText = null;
        WizardStatusText = PairsStep.ProfileErrorMessage ??
            $"Could not load job '{displayName}' for run.";
        CompareStep.StatusMessage = WizardStatusText;
    }

    private void ForceLoadedPairsToChecksumCompare()
    {
        var pairs = PairsStep.ToPairs()
            .Select(WithChecksumCompare)
            .ToArray();
        PairsStep.LoadPairs(pairs);
    }

    public void BeginFreshDefinition()
    {
        _definitionSubmitted = false;
        IsPreparingPlanReview = false;
        _currentJobDefinitionName = null;
        _backFromFirstPrepareReturnsToJobs = false;
        _retainedReviewLiveRun = null;
        _retainedReviewLastEventIndexes.Clear();
        _jobPairs.Clear();
        _reviewedPlans.Clear();
        _reviewedPlanPairIndexes.Clear();
        _preparationWarningText = null;
        SetPreparationSummaryAvailable(false);
        _currentPairIndex = 0;
        PairsStep.Reset();
        JobName = null;
        PreflightStep.Reset();
        CompareStep.Reset();
        PlanReviewStep.Reset();
        PlanPath = null;
        SetSubmitMessage(null);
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
        CurrentStep = WizardStep.PlanReview;
        IsPreparingPlanReview = true;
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
        LastSubmittedRunId = runId;
        CurrentStep = WizardStep.PlanReview;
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
            _reviewedPlanPairIndexes.Clear();
            foreach (var plan in review.Plans.OrderBy(p => p.PlanIndex))
            {
                _reviewedPlans.Add(plan.Plan);
                _reviewedPlanPairIndexes.Add(plan.PlanIndex);
            }

            PlanReviewStep.LoadCombined(review.Plans
                .OrderBy(p => p.PlanIndex)
                .Select(p => new SyncPlanReviewSource(
                    p.PlanIndex,
                    p.FolderPairId,
                    p.FolderPairDisplayName,
                    p.Plan))
                .ToArray());
            PlanPath = PlanReviewStep.PlanPath;
            SetPreparationSummaryAvailable(true);
            SetSubmitMessage("Showing the retained review plan with reconstructed live execution state for an already-submitted run. This view will not submit another run.");
            WizardStatusText = "Retained review plan loaded with reconstructed live execution state. AegisSync will continue reconciling durable endpoint progress; this view will not submit another run.";
            _retainedReviewLiveRun = await BuildRetainedReviewLiveRunAsync(runId, review, ct);
            _retainedReviewLastEventIndexes.Clear();
            _retainedReviewTerminalMessageRunId = null;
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

    public async Task LoadDeepVerificationDetailsAsync(
        string taskId,
        string? displayName = null,
        CancellationToken ct = default)
    {
        BeginFreshDefinition();
        _backFromFirstPrepareReturnsToJobs = true;
        _definitionSubmitted = true;
        LastSubmittedRunId = taskId;
        CurrentStep = WizardStep.Submit;
        JobName = string.IsNullOrWhiteSpace(displayName) ? null : displayName;
        WizardStatusText = $"Loading deep verification details for task '{taskId}'...";
        NotifyAllCanExecute();

        try
        {
            await RunDetails.LoadDeepVerificationAsync(taskId, displayName, ct);
            if (string.IsNullOrWhiteSpace(JobName))
            {
                JobName = !string.IsNullOrWhiteSpace(RunDetails.DeepVerificationTask?.JobDefinitionName)
                    ? RunDetails.DeepVerificationTask.JobDefinitionName
                    : "Deep verification";
            }
            _currentJobDefinitionName = RunDetails.DeepVerificationTask?.JobDefinitionName;
            WizardStatusText = $"Deep verification details loaded for task '{taskId}'.";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            WizardStatusText = $"Could not load deep verification details for task '{taskId}': {ex.Message}";
        }
        finally
        {
            NotifyAllCanExecute();
            NotifyDefinitionStateChanged();
            OnPropertyChanged(nameof(RunProgressTitle));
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
                IReadOnlyList<ActionEventDto> events;
                try
                {
                    events = await _client.GetEventsAsync(child.RunId, since, ct);
                }
                catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
                {
                    // A group child can be submitted before the orchestrator has claimed it into
                    // a durable job folder. Other children may already be running, so keep polling them.
                    continue;
                }

                _retainedReviewLastEventIndexes[child.RunId] = since + events.Count;

                foreach (var ev in events)
                    PlanReviewStep.ApplyExecutionEvent(child.PlanIndex, ev);
            }

            await RefreshReviewedRunTerminalMessageAsync(liveRun, ct);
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

    private async Task RefreshReviewedRunTerminalMessageAsync(
        RetainedReviewLiveRun liveRun,
        CancellationToken ct)
    {
        if (string.Equals(_retainedReviewTerminalMessageRunId, liveRun.RunId, StringComparison.Ordinal))
            return;

        var group = await _client.GetJobGroupAsync(
            liveRun.RunId,
            ct,
            includeExecutionProgress: true);
        if (group is not null)
        {
            PlanReviewStep.SetRunExecutionProgress(group.ExecutionProgress);
            ApplyReviewedRunTerminalMessage(
                liveRun.RunId,
                group.Status,
                failedActions: group.Children.Count(c => c.Status == JobStatus.Failed),
                verificationFailures: 0);
            return;
        }

        var status = await _client.GetJobAsync(liveRun.RunId, ct);
        if (status is null)
            return;

        PlanReviewStep.SetRunExecutionProgress(status.ExecutionProgress);
        ApplyReviewedRunTerminalMessage(
            liveRun.RunId,
            status.Status,
            status.Failed,
            status.VerificationFailed);
    }

    private void ApplyReviewedRunTerminalMessage(
        string runId,
        JobStatus status,
        int failedActions,
        int verificationFailures)
    {
        if (!JobStatuses.IsTerminal(status))
            return;

        if (status == JobStatus.Completed && failedActions == 0 && verificationFailures == 0)
        {
            PlanReviewStep.ReconcileSuccessfulExecutionCompletion();
            SetSubmitMessage("Run succeeded.", SubmitMessagePresentation.Success);
        }
        else
        {
            SetSubmitMessage(
                "Run failed. Review the State column for failed actions.",
                SubmitMessagePresentation.Failure);
        }
        AppendWizardStatus(SubmitMessage);
        _retainedReviewTerminalMessageRunId = runId;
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
        _reviewedPlanPairIndexes.Clear();
        _preparationWarningText = null;
        SetPreparationSummaryAvailable(false);
        _currentPairIndex = 0;
        if (_jobPairs.Count == 0) return;
        if (saveDefinition && !await SaveCurrentJobDefinitionAsync(ct)) return;
        await RunPrepareForAllPairsAsync(ct);
    }

    private async Task RunPrepareForAllPairsAsync(CancellationToken ct)
    {
        var activePreparation = BeginActivePreparation(ct);
        _reviewedPlans.Clear();
        _reviewedPlanPairIndexes.Clear();
        _preparationWarningText = null;
        SetPreparationSummaryAvailable(false);
        PlanReviewStep.Reset();
        PreflightStep.Reset();
        CompareStep.Reset();
        PlanPath = null;
        SetSubmitMessage(null);
        CurrentStep = WizardStep.PlanReview;
        IsPreparingPlanReview = true;
        SetPreparationSummaryAvailable(true);
        PreflightStep.BeginRunPreparation();
        CompareStep.BeginRunPreparationStartup("Starting endpoint preparation...");
        AppendWizardStatus("Preparation started.");
        NotifyAllCanExecute();

        try
        {
            var result = await CompareStep.RunPreparationAsync(
                new RunPreparationRequestDto(
                    JobName,
                    _jobPairs.Select(ToRunPreparationPair).ToArray(),
                    _currentJobDefinitionName),
                activePreparation.Cts.Token);
            if (!IsActivePreparation(activePreparation.Generation, activePreparation.Cts))
                return;

            PreflightStep.LoadResult(result.Preflight.Issues);
            AppendWizardStatus(
                $"Preflight complete: {FormatCount(PreflightStep.ErrorCount, "error", "errors")}, " +
                $"{FormatCount(PreflightStep.WarningCount, "warning", "warnings")}, " +
                $"{FormatCount(PreflightStep.InfoCount, "info item", "info items")}.");
            if (!PreflightStep.CanAdvance)
            {
                CompareStep.StatusMessage = "Preparation stopped.";
                NotifyAllCanExecute();
                return;
            }

            RememberPreparedPairResults(result.PairResults);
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
            if (!string.IsNullOrWhiteSpace(_preparationWarningText))
                AppendWizardStatus(_preparationWarningText);

            var hasReviewOnlySkippedFailure = _reviewedPlans.Count > 0 &&
                !string.IsNullOrWhiteSpace(_preparationWarningText);
            if (!HasReviewedPlansToSubmit && !hasReviewOnlySkippedFailure)
            {
                LoadCombinedPlanReviewFromReviewedPlans();
                CompareStep.StatusMessage = string.IsNullOrWhiteSpace(_preparationWarningText)
                    ? "Preparation complete."
                    : "Preparation complete with skipped folder pairs.";
                SetSubmitMessage(string.IsNullOrWhiteSpace(_preparationWarningText)
                    ? "No changes found in any folder pair. There is nothing to run."
                    : "No runnable changes were produced. Review the skipped folder-pair warning before trying again.");
                AppendWizardStatus(SubmitMessage);
                IsPreparingPlanReview = false;
                CurrentStep = WizardStep.PlanReview;
                NotifyAllCanExecute();
                PreparationCompleted?.Invoke(this, EventArgs.Empty);
                return;
            }

            LoadCombinedPlanReviewFromReviewedPlans();
            await RefreshDestinationSpaceBlockAsync(ct);
            PlanPath = PlanReviewStep.PlanPath;
            CompareStep.StatusMessage = string.IsNullOrWhiteSpace(_preparationWarningText)
                ? "Preparation complete."
                : "Preparation complete with skipped folder pairs.";
            AppendWizardStatus("Preparation complete. Review the generated plan before running.");
            SetPreparationSummaryAvailable(true);
            IsPreparingPlanReview = false;
            CurrentStep = WizardStep.PlanReview;
            NotifyAllCanExecute();
            PreparationCompleted?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) when (activePreparation.Cts.IsCancellationRequested)
        {
            if (IsActivePreparation(activePreparation.Generation, activePreparation.Cts))
            {
                CompareStep.StatusMessage = "Preparation stopped.";
                NotifyAllCanExecute();
            }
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
            EndActivePreparation(activePreparation.Cts);
        }
    }

    private (int Generation, CancellationTokenSource Cts) BeginActivePreparation(CancellationToken outerToken)
    {
        CancelActivePreparation();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(outerToken);
        unchecked { _activePreparationGeneration++; }
        _activePreparationCts = cts;
        return (_activePreparationGeneration, cts);
    }

    private void CancelActivePreparation()
    {
        try { _activePreparationCts?.Cancel(); }
        catch (ObjectDisposedException) { }
        unchecked { _activePreparationGeneration++; }
    }

    private bool IsActivePreparation(int generation, CancellationTokenSource cts) =>
        generation == _activePreparationGeneration &&
        ReferenceEquals(_activePreparationCts, cts);

    private void EndActivePreparation(CancellationTokenSource cts)
    {
        if (ReferenceEquals(_activePreparationCts, cts))
            _activePreparationCts = null;
        cts.Dispose();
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

    private static WizardPair WithChecksumCompare(WizardPair pair) =>
        new()
        {
            Id = pair.Id,
            DisplayName = pair.DisplayName,
            LeftPath = pair.LeftPath,
            RightPath = pair.RightPath,
            LeftEndpointId = pair.LeftEndpointId,
            RightEndpointId = pair.RightEndpointId,
            SyncMode = pair.SyncMode,
            CompareMode = CompareMode.Checksum,
            ProfilePath = pair.ProfilePath
        };

    private static string? CleanJobName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : name.Trim();

    private static string FormatCount(long count, string singular, string plural) =>
        $"{count:N0} {(count == 1 ? singular : plural)}";

    private int PreparationSkippedPairCount =>
        string.IsNullOrWhiteSpace(_preparationWarningText)
            ? 0
            : Math.Max(0, _jobPairs.Count - _reviewedPlans.Count);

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
            or nameof(PlanReviewStepViewModel.HasActions)
            or nameof(PlanReviewStepViewModel.HasExecutionBlock)
            or nameof(PlanReviewStepViewModel.ExecutionBlockText)
            or nameof(PlanReviewStepViewModel.IsCheckingExecutionSafety)
            or nameof(PlanReviewStepViewModel.HasPreparationWarning)
            or nameof(PlanReviewStepViewModel.PreparationWarningText)
            or nameof(PlanReviewStepViewModel.HasSafetyWarning)
            or nameof(PlanReviewStepViewModel.SafetyWarningText))
        {
            NotifyAllCanExecute();
            NotifyPreparationSummaryChanged();
        }

        if (e.PropertyName == nameof(PlanReviewStepViewModel.ApprovalRevision))
            QueueDestinationSpaceBlockRefresh();
    }

    private void OnPreflightStepPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PreflightStepViewModel.HasIssues)
            or nameof(PreflightStepViewModel.HasErrorMessage)
            or nameof(PreflightStepViewModel.IsRunning)
            or nameof(PreflightStepViewModel.HasRun)
            or nameof(PreflightStepViewModel.ErrorCount)
            or nameof(PreflightStepViewModel.WarningCount)
            or nameof(PreflightStepViewModel.Issues)
            or nameof(PreflightStepViewModel.ErrorMessage))
        {
            OnPropertyChanged(nameof(ShowPreflightChecksPanel));
            OnPropertyChanged(nameof(ShowPrepareWizardStatusPanel));
            OnPropertyChanged(nameof(ShowBuildReviewPlanPanel));
            NotifyPreparationSummaryChanged();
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
            NotifyPreparationSummaryChanged();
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

    private void SetPreparationSummaryAvailable(bool isAvailable)
    {
        _hasPreparationSummaryForPlanReview = isAvailable;
        IsPreparationSummaryExpanded = isAvailable;
        NotifyPreparationSummaryChanged();
    }

    private void NotifyPreparationSummaryChanged()
    {
        OnPropertyChanged(nameof(ShowPreparationSummaryBand));
        OnPropertyChanged(nameof(ShowPreparationSummaryDetails));
        OnPropertyChanged(nameof(PreparationSummaryTitle));
        OnPropertyChanged(nameof(PreparationSummaryText));
        OnPropertyChanged(nameof(PreparationSummaryIssues));
        OnPropertyChanged(nameof(HasPreparationSummaryIssues));
        OnPropertyChanged(nameof(PreparationSummaryToggleText));
    }

    private int PreparationSafetyWarningCount => PreparationSafetyWarnings().Count();

    private IEnumerable<string> PreparationSafetyWarnings()
    {
        if (string.IsNullOrWhiteSpace(PlanReviewStep.SafetyWarningText))
            yield break;

        foreach (var line in PlanReviewStep.SafetyWarningText
                     .Replace("\r\n", "\n", StringComparison.Ordinal)
                     .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!string.IsNullOrWhiteSpace(line))
                yield return line;
        }
    }

    private void NotifyDefinitionStateChanged()
    {
        OnPropertyChanged(nameof(IsDefinitionInProgress));
        OnPropertyChanged(nameof(NavigationLabel));
    }

}
