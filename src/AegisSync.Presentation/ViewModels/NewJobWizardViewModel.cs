
namespace AegisSync.Presentation;

// Distinguishes the review wizard's active preparation and submission pages.
public enum WizardStep
{
    Pairs,
    Preflight,
    Compare,
    PlanReview,
    Submit
}

// Carries submitted run context to view-model subscribers.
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

// Exposes preparation summary issue state and commands to WPF.
public sealed record PreparationSummaryIssueViewModel(
    string Severity,
    string Message,
    bool IsSafetyWarning = false);

// Defines the submit message presentation choices understood by the workflow.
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
//   Pairs       — collect or load the named job definition         → prepare all folder pairs
//   Prepare     — invoke orchestrator run-preparation task         → combined review ready
//   PlanReview  — show one run-level action list                   → Run submits the reviewed combined plan
public partial class NewJobWizardViewModel : ObservableObject
{
    private readonly IOrchestratorControlClient _client;
    private bool _applyingProfile;
    private bool _definitionSubmitted;
    private readonly List<WizardPair> _jobPairs = [];
    private readonly List<SyncPlanReviewSource> _reviewedPlans = [];
    private string? _preparationWarningText;
    private bool _hasFailedTwoWayPair;
    private bool _savingTwoWayChoice;
    private ReviewRefreshChoices? _refreshChoices;
    private bool _closingReview;
    private bool _refreshRequired;
    private CompareMode? _runCompareMode;
    private int _currentPairIndex;
    private string? _currentJobDefinitionName;
    private string? _currentJobDefinitionId;
    private PendingRunSubmission? _pendingSubmission;
    private bool _backFromFirstPrepareReturnsToJobs;
    private CancellationTokenSource? _activePreparationCts;
    private int _activePreparationGeneration;
    private CancellationTokenSource? _destinationSpaceCheckCts;
    private int _destinationSpaceCheckVersion;
    private bool _canRetrySpaceCheck;
    private RetainedRunObserver? _retainedRun;
    private JobReviewPlansDto? _retainedPlans;
    private CancellationTokenSource? _retainedReviewLoad;
    private long _draftRevision;
    private long _profileLoadRevision;
    public long ReviewRowRevision { get; private set; }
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
            if (_retainedPlans is { Plans.Count: > 0 } retained)
                return retained.Plans.Count == 1
                    ? retained.Plans[0].FolderPairDisplayName
                    : $"{retained.Plans.Count:N0} folder pairs prepared";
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
    public bool ShowRunButton => IsFinalPlanReview && !IsPreparingPlanReview &&
        (PlanReviewStep.HasActions || HasReviewedPlansToSubmit) && !_definitionSubmitted;
    public bool ShowRefreshReviewButton => IsFinalPlanReview && !_definitionSubmitted && _jobPairs.Count > 0;
    public bool CanChangeReviewActions =>
        IsFinalPlanReview && !_definitionSubmitted && !IsPreparingPlanReview && !_refreshRequired && CanEditReview;

    private bool HasTwoWayConflicts => PlanReviewStep.Actions.Any(action => action.NeedsResolution);
    private bool HasUnsettledTwoWayReview => _hasFailedTwoWayPair || _savingTwoWayChoice || HasTwoWayConflicts;
    public bool ShowPreparationReviewSurface => IsPreparingPlanReview || IsFinalPlanReview;
    public bool ShowPreparationProgressArea => IsPreparingPlanReview || IsFinalPlanReview && IsPreparationBlocked;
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

            var actionCount = _reviewedPlans.Sum(p => p.Plan.TotalActions);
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
            : IsPreparingPlanReview || IsPreparationBlocked
                ? PreparationInProgressTitle
                : "Preparation complete.";
    private bool IsPreparationBlocked => CompareStep.HasErrorMessage || (PreflightStep.HasRun && !PreflightStep.CanAdvance);
    private string PreparationInProgressTitle =>
        IsPreparationBlocked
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

            var retained = _retainedPlans?.Plans;
            var actionCount = retained?.Sum(p => p.Plan.TotalActions) ?? _reviewedPlans.Sum(p => p.Plan.TotalActions);
            var totalBytes = retained?.Sum(p => p.Plan.TotalCopyBytes) ?? _reviewedPlans.Sum(p => p.Plan.TotalCopyBytes);
            var pairCount = retained?.Count ?? _reviewedPlans.Count;
            var parts = new List<string>
            {
                FormatCount(PreflightStep.ErrorCount, "error", "errors"),
                FormatCount(PreflightStep.WarningCount + PreparationSafetyWarningCount, "warning", "warnings")
            };

            if (pairCount > 0)
                parts.Add(FormatCount(pairCount, "folder pair", "folder pairs"));

            var skippedPairCount = PreparationSkippedPairCount;
            if (skippedPairCount > 0)
                parts.Add($"{FormatCount(skippedPairCount, "folder pair", "folder pairs")} skipped");
            else if (PlanReviewStep.HasPreparationWarning)
                parts.Add("skipped folder-pair warning");

            if (ShowPreparationProgressArea)
            {
                if (pairCount == 0 && _jobPairs.Count > 0)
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
            if (CompareStep.PreparationResult?.Snapshot is { ContentFilesHashed: > 0 } snapshot)
            {
                var files = FormatCount(snapshot.ContentFilesHashed, "file", "files");
                var bytes = FormatCount(snapshot.ContentBytesHashed, "byte", "bytes");
                parts.Add($"{files} hashed ({bytes})");
            }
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
            if (!IsPreparingPlanReview && CompareStep.ErrorMessage is { Length: > 0 } error)
                issues.Add(new("Error", error));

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
    public bool CanCloseFocusedSurface => CurrentStep is not WizardStep.Pairs && !IsSubmitting && !_closingReview;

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
        if (!CanCloseFocusedSurface) return;
        var revision = _draftRevision;
        _closingReview = true;
        NotifyAllCanExecute();
        try
        {
            if (IsPreparingPlanReview && CompareStep.CanCancel)
                await CompareStep.CancelAsync(ct);
            if (!_definitionSubmitted && revision == _draftRevision && CurrentStep == WizardStep.PlanReview)
                await _client.DiscardReviewAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            if (revision == _draftRevision)
                SetSubmitMessage($"Could not close Review. Retry after the Orchestrator is available. {ex.Message}",
                    SubmitMessagePresentation.Failure);
            return;
        }
        finally
        {
            _closingReview = false;
            NotifyAllCanExecute();
        }
        if (revision != _draftRevision) return;

        _draftRevision++;
        StopRetainedReview();
        CancelActivePreparation();
        _savingTwoWayChoice = false;
        IsSubmitting = false;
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
        if (_closingReview || _refreshRequired || IsPreparingPlanReview || HasUnsettledTwoWayReview || IsSubmitting || _definitionSubmitted)
            return;
        NormalizeSubmitPathInputs();
        JobName = CleanJobName(JobName);

        if ((_reviewedPlans.Count == 0 && !PlanReviewStep.HasPlan && string.IsNullOrWhiteSpace(PlanPath)) ||
            string.IsNullOrWhiteSpace(JobName)) return;

        var revision = _draftRevision;
        IsSubmitting = true;
        SetSubmitMessage(null);
        try
        {
            var submitted = await QueueReviewedRunAsync(revision, ct);
            if (submitted is null || revision != _draftRevision)
                return;

            LastSubmittedRunId = submitted.RunId;
            SetSubmitMessage(submitted.IsGroup
                ? $"Run started for {FormatCount(submitted.Children.Count, "folder pair", "folder pairs")}."
                : "Run started.");
            AppendWizardStatus(SubmitMessage);
            _definitionSubmitted = true;
            if (CurrentStep == WizardStep.PlanReview && PlanReviewStep.HasPlan && !string.IsNullOrWhiteSpace(LastSubmittedRunId))
            {
                _retainedRun?.Dispose();
                _retainedRun = new RetainedRunObserver(_client, LastSubmittedRunId, submitted.IsGroup, submitted.Children);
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
                        submitted.IsGroup,
                        _currentJobDefinitionName,
                        JobName));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            if (revision != _draftRevision)
                return;
            var message = _pendingSubmission is null
                ? $"Run was not sent. Check the Orchestrator and click Run again. {ex.Message}"
                : (_pendingSubmission.IsSingle ? "Could not confirm submission." : "Could not confirm group submission.") +
                  $" Check the Orchestrator and click Run again to check the same request ({_pendingSubmission.Request.RequestId:D}). {ex.Message}";
            SetSubmitMessage(message, SubmitMessagePresentation.Failure);
            AppendWizardStatus(SubmitMessage);
        }
        finally
        {
            if (revision == _draftRevision)
                IsSubmitting = false;
        }
    }

    private async Task<SubmittedReview?> QueueReviewedRunAsync(long revision, CancellationToken ct)
    {
        var approvals = PlanReviewStep.ToApprovalRequests();
        var reviewedSafety = CurrentStep == WizardStep.PlanReview
            ? PlanReviewStep.ReviewedSafetyAssessments
            : null;

        if (_pendingSubmission is { } pending && MatchesReview(pending, approvals, reviewedSafety))
            return await SubmitPendingRunAsync(pending, ct);

        _pendingSubmission = null;
        await RefreshDestinationSpaceBlockAsync(ct);
        if (revision != _draftRevision)
            return null;
        if (PlanReviewStep.HasExecutionBlock)
        {
            SetSubmitMessage(PlanReviewStep.ExecutionBlockText, SubmitMessagePresentation.Failure);
            AppendWizardStatus(SubmitMessage);
            NotifyAllCanExecute();
            return null;
        }

        var safety = await SaveCurrentPlanApprovalsAsync(approvals, reviewedSafety, revision, ct);
        if (revision != _draftRevision)
            return null;

        var reviewedPlans = _reviewedPlans
            .Where(item => IsSubmittable(item.Plan))
            .ToArray();
        if (_reviewedPlans.Count > 0 && reviewedPlans.Length == 0)
        {
            SetSubmitMessage("No changes found in any folder pair. There is nothing to run.");
            AppendWizardStatus(SubmitMessage);
            return null;
        }

        var planPaths = reviewedPlans.Select(item => item.Plan.PlanPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (planPaths.Length <= 1)
        {
            var selectedPath = planPaths.Length == 0 ? PlanPath! : planPaths[0];
            var reviewed = reviewedPlans.FirstOrDefault(item =>
                string.Equals(item.Plan.PlanPath, selectedPath, StringComparison.OrdinalIgnoreCase))?.Plan;
            var pairIndex = reviewedPlans.Length == 1 ? reviewedPlans[0].PlanIndex : 0;
            var pair = reviewedPlans.Length == 1 || _jobPairs.Count == 1 ? _jobPairs.ElementAtOrDefault(pairIndex) : null;
            var assessment = safety.GetValueOrDefault(selectedPath);
            var single = new SubmitGroupPlanDto(
                selectedPath,
                FolderPairId: pair?.Id,
                DisplayName: pair?.DisplayName,
                SafetyOverrideApproved: assessment is not null,
                JobDefinitionName: _currentJobDefinitionName,
                JobName: JobName,
                PlanRevision: reviewed?.PlanRevision,
                SafetyAssessmentRevision: assessment);
            return await QueueSubmissionAsync([single], [pairIndex], isSingle: true, ct);
        }

        var plans = reviewedPlans.Select(item =>
        {
            var pair = _jobPairs.ElementAtOrDefault(item.PlanIndex);
            var assessment = safety.GetValueOrDefault(item.Plan.PlanPath);
            return new SubmitGroupPlanDto(
                PlanPath: item.Plan.PlanPath,
                FolderPairId: pair?.Id,
                DisplayName: pair?.DisplayName,
                SafetyOverrideApproved: assessment is not null,
                JobDefinitionName: _currentJobDefinitionName,
                JobName: JobName,
                PlanRevision: item.Plan.PlanRevision,
                SafetyAssessmentRevision: assessment);
        }).ToArray();

        return await QueueSubmissionAsync(plans, reviewedPlans.Select(item => item.PlanIndex).ToArray(), isSingle: false, ct);
    }

    private async Task<SubmittedReview> QueueSubmissionAsync(
        IReadOnlyList<SubmitGroupPlanDto> plans, IReadOnlyList<int> pairIndexes, bool isSingle, CancellationToken ct)
    {
        var submission = new PendingRunSubmission(
            new SubmitGroupDto(plans, Guid.NewGuid()),
            pairIndexes,
            PlanReviewStep.ToApprovalRequests(),
            CurrentStep == WizardStep.PlanReview
                ? PlanReviewStep.ReviewedSafetyAssessments.ToDictionary(
                    entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase)
                : null, isSingle);
        _pendingSubmission = submission;
        return await SubmitPendingRunAsync(submission, ct);
    }

    private bool MatchesReview(
        PendingRunSubmission pending,
        IReadOnlyList<PlanApprovalRequestDto> approvals,
        IReadOnlyDictionary<string, string>? safety)
    {
        var firstPlan = pending.Request.Plans[0];
        if (firstPlan.JobDefinitionName != _currentJobDefinitionName || firstPlan.JobName != JobName ||
            pending.Approvals.Count != approvals.Count ||
            (pending.Safety?.Count ?? 0) != (safety?.Count ?? 0))
            return false;
        if (pending.IsSingle && approvals.Count == 0 &&
            !string.Equals(PlanPath, firstPlan.PlanPath, StringComparison.OrdinalIgnoreCase))
            return false;

        for (var index = 0; index < approvals.Count; index++)
        {
            var previous = pending.Approvals[index];
            var current = approvals[index];
            if (previous.PlanPath != current.PlanPath || previous.PlanRevision != current.PlanRevision ||
                !previous.Actions.SequenceEqual(current.Actions))
                return false;
        }

        for (var index = 0; index < pending.PairIndexes.Count; index++)
        {
            var pair = _jobPairs.ElementAtOrDefault(pending.PairIndexes[index]);
            var plan = pending.Request.Plans[index];
            if ((!pending.IsSingle || plan.FolderPairId is not null) &&
                (pair?.Id != plan.FolderPairId || pair?.DisplayName != plan.DisplayName))
                return false;
        }

        return pending.Safety is null || pending.Safety.All(entry => safety?.GetValueOrDefault(entry.Key) == entry.Value);
    }

    private async Task<SubmittedReview> SubmitPendingRunAsync(PendingRunSubmission pending, CancellationToken ct)
    {
        if (pending.IsSingle)
        {
            var plan = pending.Request.Plans.Single();
            var run = await _client.SubmitAsync(new SubmitDto(
                plan.PlanPath, plan.SafetyOverrideApproved, plan.JobDefinitionName, plan.JobName,
                plan.FolderPairId, plan.PlanRevision, plan.SafetyAssessmentRevision, pending.Request.RequestId), ct);
            if (ReferenceEquals(_pendingSubmission, pending))
                _pendingSubmission = null;
            return new SubmittedReview(run.RunId, false, [new RetainedReviewLiveChild(pending.PairIndexes[0], run.RunId)]);
        }

        var group = await _client.SubmitGroupAsync(pending.Request, ct);
        if (ReferenceEquals(_pendingSubmission, pending))
            _pendingSubmission = null;
        var children = group.Children.Select((child, index) =>
            new RetainedReviewLiveChild(pending.PairIndexes[index], child.RunId)).ToArray();
        return new SubmittedReview(group.GroupId, true, children);
    }

    // Retains the exact reviewed request so a lost reply can be retried with the same identity.
    private sealed record PendingRunSubmission(
        SubmitGroupDto Request,
        IReadOnlyList<int> PairIndexes,
        IReadOnlyList<PlanApprovalRequestDto> Approvals,
        IReadOnlyDictionary<string, string>? Safety,
        bool IsSingle);

    // Keeps submitted review information together while new job wizard view model processes it.
    private sealed record SubmittedReview(string RunId, bool IsGroup, IReadOnlyList<RetainedReviewLiveChild> Children);

    private async Task<IReadOnlyDictionary<string, string>> SaveCurrentPlanApprovalsAsync(
        IReadOnlyList<PlanApprovalRequestDto> requests,
        IReadOnlyDictionary<string, string>? reviewedAssessments,
        long revision,
        CancellationToken ct)
    {
        var assessments = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (requests.Count == 0)
            return assessments;

        var savedPlans = new List<(string OriginalPath, PlanResultDto Updated)>();
        foreach (var request in requests)
        {
            var updated = await _client.SavePlanApprovalsAsync(request, ct);
            if (revision != _draftRevision)
                return assessments;
            savedPlans.Add((request.PlanPath, updated));
            if (reviewedAssessments?.TryGetValue(request.PlanPath, out var assessment) == true)
                assessments[updated.PlanPath] = assessment;
        }

        foreach (var (originalPath, updated) in savedPlans)
            RememberReviewedPlan(updated, originalPath);
        LoadCombinedPlanReviewFromReviewedPlans();
        PlanPath = PlanReviewStep.PlanPath;
        return assessments;
    }

    private void RememberPreparedPairResults(IReadOnlyList<RunPreparationPairResultDto> pairResults,
        ReviewRefreshChoices? refreshChoices, IReadOnlyList<RunPreparationFolderPairDto> preparedPairs)
    {
        _pendingSubmission = null;
        _reviewedPlans.Clear();
        foreach (var pairResult in pairResults)
        {
            if (!string.Equals(pairResult.Status, "Planned", StringComparison.Ordinal) ||
                pairResult.Plan is null)
            {
                continue;
            }

            var pairIndex = FolderPairIndex(pairResult.FolderPairId);
            var plan = refreshChoices is not null && _jobPairs.ElementAtOrDefault(pairIndex) is { } pair
                ? refreshChoices.Apply(pair, pairResult.Plan)
                : pairResult.Plan;
            _reviewedPlans.Add(SyncPlanReviewSource.FromPair(pairIndex, _jobPairs.ElementAtOrDefault(pairIndex), plan));
            refreshChoices?.ForgetPreparedPair(pairResult.FolderPairId);
        }

        _preparationWarningText = BuildPreparationWarningText(pairResults);
        var requiredPairs = preparedPairs.Where(pair => pair.SyncMode == nameof(SyncMode.TwoWay) ||
            pair.DirectionChoices is not null).Select(pair => pair.Id).ToHashSet(StringComparer.Ordinal);
        _hasFailedTwoWayPair = pairResults.Any(result => result.Plan is null && requiredPairs.Contains(result.FolderPairId));
        if (_hasFailedTwoWayPair)
            _preparationWarningText += " Restore access or correct the folder pair, then select Refresh. The combined run is blocked.";
    }

    private void RememberReviewedPlan(PlanResultDto plan, string previousPlanPath)
    {
        var existingIndex = _reviewedPlans.FindIndex(p =>
            string.Equals(p.Plan.PlanPath, previousPlanPath, StringComparison.OrdinalIgnoreCase));
        if (existingIndex >= 0)
        {
            _reviewedPlans[existingIndex] = _reviewedPlans[existingIndex] with { Plan = plan };
            return;
        }

        var source = SyncPlanReviewSource.FromPair(_currentPairIndex, _jobPairs.ElementAtOrDefault(_currentPairIndex), plan);
        var pairSlot = _reviewedPlans.FindIndex(candidate => candidate.PlanIndex == _currentPairIndex);
        if (pairSlot >= 0)
            _reviewedPlans[pairSlot] = source;
        else
            _reviewedPlans.Add(source);
    }

    private void LoadCombinedPlanReviewFromReviewedPlans(bool retainView = false)
    {
        PlanReviewStep.LoadCombined(_reviewedPlans, retainView);
        PlanReviewStep.PreparationWarningText = _preparationWarningText;
    }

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
        _canRetrySpaceCheck = false;
        if (_hasFailedTwoWayPair || HasTwoWayConflicts)
        {
            PlanReviewStep.ExecutionBlockText = _hasFailedTwoWayPair
                ? "Select Refresh after resolving the two-way preparation problem."
                : "Resolve every two-way conflict before running.";
            PlanReviewStep.IsCheckingExecutionSafety = false;
            NotifyAllCanExecute();
            return;
        }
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
            ct.ThrowIfCancellationRequested();
            var errors = result.Issues
                .Where(i => string.Equals(i.Severity, "Error", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            PlanReviewStep.ExecutionBlockText = errors.Length == 0
                ? null
                : "Cannot run yet: " + string.Join(" ", errors.Select(FormatPreflightIssueForUser));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            ct.ThrowIfCancellationRequested();
            // Run retries the check. It still cannot submit until a fresh check succeeds.
            _canRetrySpaceCheck = true;
            PlanReviewStep.ExecutionBlockText =
                "Run was not sent. Destination space could not be checked. " +
                "Check the Orchestrator and click Run again. " + ex.Message;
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

    public bool CanSubmit => !_definitionSubmitted && !_closingReview && !_refreshRequired
        && (CurrentStep == WizardStep.Submit || IsFinalPlanReview)
        && !IsPreparingPlanReview
        && (_reviewedPlans.Count > 0 || PlanReviewStep.HasPlan || !string.IsNullOrWhiteSpace(PlanPath))
        && HasActionsReadyToSubmit
        && !HasUnsettledTwoWayReview
        && (!PlanReviewStep.HasExecutionBlock || _canRetrySpaceCheck)
        && !PlanReviewStep.IsCheckingExecutionSafety
        && !string.IsNullOrWhiteSpace(JobName)
        && !IsSubmitting;

    private bool HasReviewedPlansToSubmit => _reviewedPlans.Any(source => IsSubmittable(source.Plan));
    private static bool IsSubmittable(PlanResultDto plan) => plan.TotalActions > 0 || plan.SyncMode == nameof(SyncMode.TwoWay);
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
    partial void OnIsSubmittingChanged(bool value) => NotifyAllCanExecute();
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
        RefreshReviewCommand.NotifyCanExecuteChanged();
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
        OnPropertyChanged(nameof(ShowRefreshReviewButton));
        OnPropertyChanged(nameof(CanChangeReviewActions));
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
        var revision = _draftRevision;
        try
        {
            var profiles = await _client.ListProfilesAsync(ct);
            if (revision != _draftRevision || ct.IsCancellationRequested)
                return;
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
            if (revision == _draftRevision && !ct.IsCancellationRequested && health.Configuration is not null)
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
        await RefreshProfilesAsync(ct);
    }

    public async Task StartRunFromProfileAsync(ProfileSummaryDto summary, CancellationToken ct = default)
    {
        await StartRunFromProfileAsync(summary, CompareMode.Fast, ct);
    }

    public async Task StartRunFromProfileWithDeepVerifyAsync(ProfileSummaryDto summary, CancellationToken ct = default)
    {
        await StartRunFromProfileAsync(summary, CompareMode.Checksum, ct);
    }

    private async Task StartRunFromProfileAsync(
        ProfileSummaryDto summary,
        CompareMode compareMode,
        CancellationToken ct)
    {
        var displayName = string.IsNullOrWhiteSpace(summary.DisplayName)
            ? summary.Name
            : summary.DisplayName;

        BeginFreshDefinition();
        var revision = _draftRevision;
        _runCompareMode = compareMode;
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
        if (revision != _draftRevision)
            return;
        if (PairsStep.IsReady && !string.IsNullOrWhiteSpace(JobName))
        {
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

    // Refresh reloads the saved paths, but keeps the comparison selected for this run.
    private IReadOnlyList<FolderPairDto> PairsForRun(ProfileDto profile) =>
        _runCompareMode is { } mode
            ? profile.FolderPairs.Select(pair => pair with { CompareMode = mode.ToString() }).ToArray()
            : profile.FolderPairs;

    public void BeginFreshDefinition()
    {
        _draftRevision++;
        StopRetainedReview();
        CancelActivePreparation();
        _destinationSpaceCheckVersion++;
        _refreshRequired = false;
        _canRetrySpaceCheck = false;
        _destinationSpaceCheckCts?.Cancel();
        _pendingSubmission = null;
        _refreshChoices = null;
        _savingTwoWayChoice = false;
        _applyingProfile = false;
        IsSubmitting = false;
        _definitionSubmitted = false;
        _runCompareMode = null;
        IsPreparingPlanReview = false;
        _currentJobDefinitionName = null;
        _currentJobDefinitionId = null;
        _backFromFirstPrepareReturnsToJobs = false;
        _jobPairs.Clear();
        _reviewedPlans.Clear();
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
        var revision = _draftRevision;
        CurrentStep = WizardStep.PlanReview;
        IsPreparingPlanReview = true;
        WizardStatusText = $"Loading run '{runId}'...";
        NotifyAllCanExecute();

        try
        {
            var definition = await _client.GetJobDefinitionAsync(runId, ct);
            if (revision != _draftRevision)
                return;
            if (definition is null)
            {
                WizardStatusText = $"Run '{runId}' was not found.";
                return;
            }

            if (string.IsNullOrWhiteSpace(definition.JobDefinitionId))
            {
                WizardStatusText = "This run has no unique saved job. Select a saved job in Jobs to run it.";
                return;
            }

            var profiles = await _client.ListProfilesAsync(ct);
            if (revision != _draftRevision)
                return;
            var matches = profiles.Where(profile => profile.Id == definition.JobDefinitionId).ToArray();
            if (matches.Length != 1)
            {
                WizardStatusText = "The original saved job is missing or ambiguous. Select a saved job in Jobs.";
                return;
            }
            await StartRunFromProfileAsync(matches[0], ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            if (revision == _draftRevision)
                WizardStatusText = $"Could not load run '{runId}' for rerun: {ex.Message}";
        }
        finally
        {
            if (revision == _draftRevision)
                IsPreparingPlanReview = false;
            NotifyAllCanExecute();
            NotifyDefinitionStateChanged();
        }
    }

    public async Task LoadReviewedRunAsync(string runId, CancellationToken ct = default)
    {
        BeginFreshDefinition();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _retainedReviewLoad = request;
        _backFromFirstPrepareReturnsToJobs = true;
        _definitionSubmitted = true;
        LastSubmittedRunId = runId;
        CurrentStep = WizardStep.PlanReview;
        WizardStatusText = $"Loading retained review plan for run '{runId}'...";
        NotifyAllCanExecute();

        try
        {
            var review = await _client.GetReviewPlansAsync(runId, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (review is null || review.Plans.Count == 0)
            {
                WizardStatusText = $"Run '{runId}' does not have a retained review plan available.";
                return;
            }

            var (isGroup, children) = await GetRetainedReviewChildrenAsync(runId, review, request.Token);
            request.Token.ThrowIfCancellationRequested();

            _retainedPlans = review;
            JobName = review.DisplayName;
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
            _retainedRun = new RetainedRunObserver(_client, runId, isGroup, children);
            CurrentStep = WizardStep.PlanReview;
            await RefreshReviewedRunExecutionAsync(request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested && !ct.IsCancellationRequested) { }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested)
                WizardStatusText = $"Could not load retained review plan for run '{runId}': {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_retainedReviewLoad, request))
                _retainedReviewLoad = null;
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
        var revision = _draftRevision;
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
            if (revision != _draftRevision)
                return;
            if (string.IsNullOrWhiteSpace(JobName))
            {
                JobName = !string.IsNullOrWhiteSpace(RunDetails.DeepVerificationTask?.JobDefinitionName)
                    ? RunDetails.DeepVerificationTask.JobDefinitionName
                    : "Deep verification";
            }
            _currentJobDefinitionName = RunDetails.DeepVerificationTask?.JobDefinitionName;
            _currentJobDefinitionId = RunDetails.DeepVerificationTask?.JobDefinitionId;
            WizardStatusText = $"Deep verification details loaded for task '{taskId}'.";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            if (revision == _draftRevision)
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
        CurrentStep == WizardStep.PlanReview && _retainedRun is { CanRefresh: true };

    public async Task RefreshReviewedRunExecutionAsync(CancellationToken ct = default)
    {
        if (!CanRefreshReviewedRunExecution || _retainedRun is not { } observer)
            return;

        var result = await observer.ReadAsync(ct);
        if (result is null || !ReferenceEquals(_retainedRun, observer) ||
            CurrentStep != WizardStep.PlanReview || ct.IsCancellationRequested)
            return;

        foreach (var rows in result.Rows)
        {
            if (rows.Reset)
                PlanReviewStep.ResetExecutionForPlan(rows.PlanIndex);
            if (rows.Reset || rows.Page.Events.Count > 0)
                ReviewRowRevision++;
            foreach (var ev in rows.Page.Events)
                PlanReviewStep.ApplyExecutionEvent(rows.PlanIndex, ev);
        }
        observer.Accept(result);
        PlanReviewStep.SetRunExecutionProgress(result.Progress);
        if (result.Status is { } status)
        {
            if (!observer.TerminalAnnounced)
            {
                ApplyReviewedRunTerminalMessage(status, result.Failures, result.VerificationFailures, result.ControlPhase);
                observer.TerminalAnnounced = JobStatuses.IsTerminal(status);
            }
            else if (!observer.CanRefresh && status == JobStatus.Completed)
            {
                PlanReviewStep.ReconcileSuccessfulExecutionCompletion();
            }
        }
    }

    private void ApplyReviewedRunTerminalMessage(
        JobStatus status,
        int failedActions,
        int verificationFailures,
        string? controlPhase)
    {
        if (!JobStatuses.IsTerminal(status))
        {
            if (controlPhase is not null)
                SetSubmitMessage(controlPhase + ".");
            else if (SubmitMessage is "Pausing." or "Paused." or "Resuming." or "Cancelling.")
                SetSubmitMessage("Run in progress.");
            return;
        }

        if (status == JobStatus.Completed && failedActions == 0 && verificationFailures == 0)
        {
            PlanReviewStep.ReconcileSuccessfulExecutionCompletion();
            SetSubmitMessage("Run succeeded.", SubmitMessagePresentation.Success);
        }
        else if (status == JobStatus.Unverified)
        {
            SetSubmitMessage($"{JobEvidenceText.Unverified}. See the run report for details.", SubmitMessagePresentation.Failure);
        }
        else if (status == JobStatus.Cancelled)
        {
            SetSubmitMessage("Run cancelled.");
        }
        else
        {
            SetSubmitMessage(
                "Run failed. Review the State column for failed actions.",
                SubmitMessagePresentation.Failure);
        }
        AppendWizardStatus(SubmitMessage);
    }

    private async Task<(bool IsGroup, IReadOnlyList<RetainedReviewLiveChild> Children)> GetRetainedReviewChildrenAsync(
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

            return (true, children);
        }

        var singlePlanIndex = review.Plans.Count == 0
            ? 0
            : review.Plans.Min(p => p.PlanIndex);
        return (false, [new RetainedReviewLiveChild(singlePlanIndex, runId)]);
    }

    private void StopRetainedReview()
    {
        _retainedReviewLoad?.Cancel();
        _retainedRun?.Dispose();
        _retainedRun = null;
        _retainedPlans = null;
    }

    private async Task StartPreparedRunAsync(bool saveDefinition, CancellationToken ct)
    {
        var revision = _draftRevision;
        StopRetainedReview();
        _refreshChoices = null;
        _definitionSubmitted = false;
        PairsStep.NormalizePathInputs();
        _jobPairs.Clear();
        _jobPairs.AddRange(PairsStep.ToPairs());
        _reviewedPlans.Clear();
        _preparationWarningText = null;
        SetPreparationSummaryAvailable(false);
        _currentPairIndex = 0;
        if (_jobPairs.Count == 0) return;
        if (saveDefinition && !await SaveCurrentJobDefinitionAsync(revision, ct)) return;
        if (revision != _draftRevision) return;
        await RunPrepareForAllPairsAsync(ct);
    }

    [RelayCommand(CanExecute = nameof(CanRefreshReview))]
    private Task RefreshReviewAsync(CancellationToken ct)
    {
        if (!CanRefreshReview)
            return Task.CompletedTask;

        _refreshChoices ??= new ReviewRefreshChoices();
        _refreshChoices.Capture(PlanReviewStep, _jobPairs);
        return RunPrepareForAllPairsAsync(ct, _refreshChoices);
    }

    private bool CanRefreshReview => ShowRefreshReviewButton && !IsPreparingPlanReview && CanEditReview;
    private bool CanEditReview => !_closingReview && !_savingTwoWayChoice && !IsSubmitting && _pendingSubmission is null;

    public IReadOnlyList<ReviewActionOption> GetReviewActionOptions(IReadOnlyCollection<SyncPlanRowViewModel> rows)
    {
        if (!CanChangeReviewActions || rows.Count == 0)
            return [];

        var supportedPlans = PlanReviewStep.Review.Plans.Where(plan => plan.Plan.SyncMode != nameof(SyncMode.VerifyOnly))
            .Select(plan => plan.PlanIndex).ToHashSet();
        var enabled = rows.All(row => supportedPlans.Contains(row.Target.PlanIndex));
        return
        [
            new(ReviewActionChoice.LeftToRight, SyncDirectionLabels.MirrorLeftToRight, enabled),
            new(ReviewActionChoice.RightToLeft, SyncDirectionLabels.MirrorRightToLeft, enabled),
            new(ReviewActionChoice.TwoWay, SyncDirectionLabels.Synchronise, enabled)
        ];
    }

    public async Task ApplyReviewActionAsync(IReadOnlyCollection<SyncPlanRowViewModel> rows, ReviewActionChoice choice,
        CancellationToken ct = default)
    {
        if (choice == ReviewActionChoice.Skip)
        {
            if (!CanChangeReviewActions || rows.Count == 0 || !rows.All(row => row.CanEditInclusion))
                return;
        }
        else if (!GetReviewActionOptions(rows).Any(option => option.Choice == choice && option.IsEnabled))
        {
            return;
        }

        // A popup can outlive the Review that supplied its rows.
        var currentRows = PlanReviewStep.ReviewRows.ToHashSet();
        if (!rows.All(currentRows.Contains))
            return;

        var byPair = rows.ToLookup(row => row.Target.PlanIndex);
        var plans = PlanReviewStep.Review.Plans.ToDictionary(plan => plan.PlanIndex, plan => plan.Plan);
        var revisePairs = byPair.Where(pair => NeedsDirectionRevision(plans[pair.Key], pair)).ToArray();
        var reviseIndexes = revisePairs.Select(pair => pair.Key).ToHashSet();
        var localRows = rows.Where(row => !reviseIndexes.Contains(row.Target.PlanIndex)).ToArray();
        var approval = choice == ReviewActionChoice.Skip ? nameof(PlanActionApproval.Ignore) : nameof(PlanActionApproval.Process);
        if (revisePairs.Length == 0)
        {
            PlanReviewStep.ApplyApprovalToRows(localRows, approval);
            return;
        }
        var revision = _draftRevision;
        var edit = BeginActivePreparation(ct);
        _savingTwoWayChoice = true;
        SetSubmitMessage("Updating Review…");
        NotifyAllCanExecute();
        try
        {
            var revisions = new List<(string OriginalPath, PlanResultDto Updated)>();
            foreach (var pair in revisePairs)
            {
                var plan = plans[pair.Key];
                var existingSkips = plan.SyncMode == nameof(SyncMode.TwoWay) ? [] :
                    PlanReviewStep.Actions.Where(action => action.PlanIndex == pair.Key && action.IsSkipped &&
                            action.Reason != nameof(ActionReason.NameConflict))
                        .Select(action => ToChoice(ReviewTarget.FromAction(action), ReviewActionChoice.Skip)).ToArray();
                var decisions = existingSkips.Concat(pair.Select(row => row.Target).Distinct()
                    .OrderByDescending(target => target.IsFolder).ThenBy(target => target.Path.Length)
                    .Select(target => ToChoice(target, choice))).ToArray();
                var updated = await _client.ChangeReviewDirectionsAsync(
                    new(plan.PlanPath, [], plan.PlanRevision, decisions), edit.Cts.Token);
                edit.Cts.Token.ThrowIfCancellationRequested();
                if (revision != _draftRevision)
                    return;
                revisions.Add((plan.PlanPath, updated));
            }

            // Retain unrelated one-way inclusion choices while replacing the changed two-way plan.
            if (localRows.Length != 0)
                PlanReviewStep.ApplyApprovalToRows(localRows, approval);
            foreach (var other in PlanReviewStep.ToPlanResults().Where(plan => plan.SyncMode != nameof(SyncMode.TwoWay)))
                RememberReviewedPlan(other, other.PlanPath);
            foreach (var (originalPath, updated) in revisions)
                RememberReviewedPlan(updated, originalPath);
            LoadCombinedPlanReviewFromReviewedPlans(retainView: true);
            PlanPath = PlanReviewStep.PlanPath;
            SetSubmitMessage(null);
            await RefreshDestinationSpaceBlockAsync(edit.Cts.Token);
        }
        catch (OperationCanceledException) when (edit.Cts.IsCancellationRequested)
        {
            if (revision == _draftRevision)
                SetSubmitMessage(null);
        }
        catch (Exception ex)
        {
            if (revision == _draftRevision)
                SetSubmitMessage($"The choice could not be applied. {ex.Message}", SubmitMessagePresentation.Failure);
        }
        finally
        {
            EndActivePreparation(edit.Cts);
            if (revision == _draftRevision)
            {
                _savingTwoWayChoice = false;
                NotifyAllCanExecute();
            }
        }

        bool NeedsDirectionRevision(PlanResultDto plan, IEnumerable<SyncPlanRowViewModel> selected)
        {
            if (plan.SyncMode == nameof(SyncMode.TwoWay))
                return true;
            if (choice == ReviewActionChoice.Skip)
                return false;
            var defaultDirection = plan.SyncMode == nameof(SyncMode.OneWayRightToLeft)
                ? ReviewActionChoice.RightToLeft : ReviewActionChoice.LeftToRight;
            // Restore an existing effect locally. Choosing a direction on a non-copy row can create a new effect.
            return choice != defaultDirection || selected.Any(row => row.Target.IsFolder && !row.IsSkipped) ||
                selected.SelectMany(PlanReviewStep.GetActionsForReviewRow)
                .Any(action => action.Type is not (nameof(SyncActionType.CopyNew) or nameof(SyncActionType.CopyOverwrite) or
                    nameof(SyncActionType.Delete) or nameof(SyncActionType.CreateDirectory) or nameof(SyncActionType.RemoveEmptyDirectory)));
        }

        static TwoWayChoiceDto ToChoice(ReviewTarget target, ReviewActionChoice requested) =>
            new(target.Path, target.IsFolder, requested.ToString());
    }

    private void ResetReviewForPreparation()
    {
        _reviewedPlans.Clear();
        _preparationWarningText = null;
        _hasFailedTwoWayPair = false;
        PlanReviewStep.Reset();
        PlanPath = null;
    }

    private async Task RunPrepareForAllPairsAsync(CancellationToken ct, ReviewRefreshChoices? refreshChoices = null)
    {
        var activePreparation = BeginActivePreparation(ct);
        _destinationSpaceCheckCts?.Cancel();
        // A refused Refresh leaves the previous rows visible, but they cannot authorize Run.
        _refreshRequired = refreshChoices is not null;
        if (!_refreshRequired) ResetReviewForPreparation();
        SetPreparationSummaryAvailable(false);
        PreflightStep.Reset();
        CompareStep.Reset();
        SetSubmitMessage(null);
        CurrentStep = WizardStep.PlanReview;
        IsPreparingPlanReview = true;
        SetPreparationSummaryAvailable(true);
        PreflightStep.BeginRunPreparation();
        CompareStep.BeginRunPreparationStartup("Starting endpoint preparation...");
        AppendWizardStatus(refreshChoices is null ? "Preparation started." : "Refreshing the review plan.");
        NotifyAllCanExecute();

        try
        {
            var nextPairs = _jobPairs.ToArray();
            var nextName = JobName;
            var nextId = _currentJobDefinitionId;
            if (refreshChoices is not null && _currentJobDefinitionName is { } definitionName)
            {
                var profile = await _client.GetProfileAsync(definitionName, activePreparation.Cts.Token);
                if (!IsActivePreparation(activePreparation.Generation, activePreparation.Cts))
                    return;
                if (profile is null || (_currentJobDefinitionId is { } expected && profile.Id != expected))
                    throw new InvalidOperationException("The saved job was removed or replaced. Open its current definition from Jobs.");

                var pairs = PairsForRun(profile).Select(ToWizardPair).ToArray();
                if (pairs.Length == 0)
                    throw new InvalidOperationException("The saved job needs a folder pair before refreshing Review.");

                nextId = profile.Id;
                nextName = string.IsNullOrWhiteSpace(profile.Name) ? definitionName : profile.Name;
                nextPairs = pairs;
                refreshChoices.RetainBoundPairs(nextPairs);
            }

            var preparedPairs = nextPairs.Select(pair => ToRunPreparationPair(pair) with
            {
                DirectionChoices = refreshChoices?.DirectionsFor(pair)
            }).ToArray();
            var result = await CompareStep.RunPreparationAsync(
                new RunPreparationRequestDto(
                    nextName,
                    preparedPairs,
                    _currentJobDefinitionName,
                    nextId,
                    refreshChoices?.PreviousTwoWayReviews()),
                activePreparation.Cts.Token);
            if (!IsActivePreparation(activePreparation.Generation, activePreparation.Cts))
                return;
            activePreparation.Cts.Token.ThrowIfCancellationRequested();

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

            if (_refreshRequired)
            {
                ResetReviewForPreparation();
                _currentJobDefinitionId = nextId;
                JobName = nextName;
                _jobPairs.Clear();
                _jobPairs.AddRange(nextPairs);
                PairsStep.LoadPairs(_jobPairs);
                _refreshRequired = false;
            }
            RememberPreparedPairResults(result.PairResults, refreshChoices, preparedPairs);
            if (result.PairResults.All(pair => pair.Status == "Planned" && pair.Plan is not null))
                _refreshChoices = null;
            _currentPairIndex = 0;
            if (_reviewedPlans.Count > 0)
            {
                var totalActions = _reviewedPlans.Sum(source => source.Plan.TotalActions);
                var totalBytes = _reviewedPlans.Sum(source => source.Plan.TotalCopyBytes);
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
            await RefreshDestinationSpaceBlockAsync(activePreparation.Cts.Token);
            if (!IsActivePreparation(activePreparation.Generation, activePreparation.Cts))
                return;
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
            if (!IsActivePreparation(activePreparation.Generation, activePreparation.Cts))
                return;
            CompareStep.ErrorMessage = ex.Message;
            CompareStep.StatusMessage = null;
            AppendWizardStatus($"Preparation failed: {ex.Message}");
            NotifyAllCanExecute();
        }
        finally
        {
            if (IsPreparingPlanReview && IsActivePreparation(activePreparation.Generation, activePreparation.Cts))
                IsPreparingPlanReview = false;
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

    private async Task<bool> SaveCurrentJobDefinitionAsync(long revision, CancellationToken ct)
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
            var saved = await _client.SaveProfileAsync(new SaveProfileRequestDto(definitionName, profile), ct);
            if (revision != _draftRevision)
                return false;
            _currentJobDefinitionName = definitionName;
            _currentJobDefinitionId = saved.DefinitionId;
            JobDefinitionSaved?.Invoke(this, definitionName);
            AppendWizardStatus(
                $"Saved named job definition '{jobName}'. It is available under Jobs.");
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            if (revision == _draftRevision)
                AppendWizardStatus($"Could not save job definition '{jobName}': {ex.Message}");
            return false;
        }
    }

    /// <summary>Pulls a saved definition's listed folder pairs into the run state.</summary>
    public async Task ApplyProfileAsync(ProfileSummaryDto summary, CancellationToken ct = default)
    {
        var draftRevision = _draftRevision;
        var requestRevision = ++_profileLoadRevision;
        try
        {
            _applyingProfile = true;
            var profile = await _client.GetProfileAsync(summary.Name, ct);
            if (draftRevision != _draftRevision || requestRevision != _profileLoadRevision)
                return;
            if (profile is null)
            {
                PairsStep.SetProfileError($"Job definition '{summary.Name}' was not found.");
                return;
            }
            if (!string.IsNullOrWhiteSpace(summary.Id) && profile.Id != summary.Id)
            {
                PairsStep.SetProfileError("The saved job changed while it was loading. Refresh Jobs and try again.");
                return;
            }
            if (profile.FolderPairs.Count == 0)
            {
                PairsStep.SetProfileError($"Job definition '{summary.Name}' has no folder pairs.");
                return;
            }
            JobName = string.IsNullOrWhiteSpace(profile.Name) ? summary.DisplayName : profile.Name;
            _currentJobDefinitionName = summary.Name;
            _currentJobDefinitionId = profile.Id;
            PairsStep.ApplyProfilePairs(summary, PairsForRun(profile));
            NotifyAllCanExecute();
            NotifyDefinitionStateChanged();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            if (draftRevision == _draftRevision && requestRevision == _profileLoadRevision)
                PairsStep.SetProfileError($"Could not load job definition '{summary.Name}': {ex.Message}");
        }
        finally
        {
            if (requestRevision == _profileLoadRevision)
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
            pair.DeletePolicy.ToString(),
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
            pair.CompareMode.ToString(),
            pair.DeletePolicy.ToString());

    private static WizardPair ToWizardPair(FolderPairDto pair)
    {
        var mode = Enum.TryParse<SyncMode>(pair.SyncMode, ignoreCase: true, out var syncMode)
            ? syncMode : SyncMode.OneWayLeftToRight;
        return new()
        {
            Id = pair.Id,
            DisplayName = string.IsNullOrWhiteSpace(pair.DisplayName) ? pair.Id : pair.DisplayName,
            LeftPath = pair.LeftPath,
            RightPath = pair.RightPath,
            LeftEndpointId = pair.LeftEndpointId,
            RightEndpointId = pair.RightEndpointId,
            SyncMode = mode,
            CompareMode = Enum.TryParse<CompareMode>(pair.CompareMode, ignoreCase: true, out var compareMode)
                ? compareMode
                : CompareMode.Checksum,
            DeletePolicy = DeletePolicies.ForSavedPair(mode),
            ProfilePath = null
        };
    }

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
