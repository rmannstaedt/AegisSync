namespace AegisSync.Presentation;

public enum WizardStep
{
    Pairs,
    Preflight,
    Compare,
    PlanReview,
    Submit
}

// The 5-step New-Job wizard. UI views project this as a stepper; programmatically the VM
// owns the current step + per-step state. For Phase 8 first cut the per-step VMs are simple
// data holders and the actual scan/compare/plan work is expected to be done out of band
// (CLI or future engine RPC endpoints); the wizard only carries the user-chosen pair, the
// path to a plan.json artifact, and triggers submit via IMasterControlClient.
public partial class NewJobWizardViewModel : ObservableObject
{
    private readonly IMasterControlClient _client;

    [ObservableProperty]
    private WizardStep _currentStep = WizardStep.Pairs;

    [ObservableProperty]
    private string? _selectedProfilePath;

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

    public NewJobWizardViewModel(IMasterControlClient client) => _client = client;

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    public void Next()
    {
        CurrentStep = CurrentStep switch
        {
            WizardStep.Pairs => WizardStep.Preflight,
            WizardStep.Preflight => WizardStep.Compare,
            WizardStep.Compare => WizardStep.PlanReview,
            WizardStep.PlanReview => WizardStep.Submit,
            _ => CurrentStep
        };
        NotifyAllCanExecute();
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    public void Back()
    {
        CurrentStep = CurrentStep switch
        {
            WizardStep.Preflight => WizardStep.Pairs,
            WizardStep.Compare => WizardStep.Preflight,
            WizardStep.PlanReview => WizardStep.Compare,
            WizardStep.Submit => WizardStep.PlanReview,
            _ => CurrentStep
        };
        NotifyAllCanExecute();
    }

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    public async Task SubmitAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(PlanPath) || string.IsNullOrWhiteSpace(EndpointJobsFolder)) return;

        IsSubmitting = true;
        SubmitMessage = null;
        try
        {
            var result = await _client.SubmitAsync(new SubmitDto(PlanPath, EndpointJobsFolder), ct);
            LastSubmittedRunId = result.RunId;
            SubmitMessage = $"Submitted runId={result.RunId} ({result.SubmitFile}).";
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

    public bool CanGoNext => CurrentStep != WizardStep.Submit;
    public bool CanGoBack => CurrentStep != WizardStep.Pairs;
    public bool CanSubmit => CurrentStep == WizardStep.Submit
        && !string.IsNullOrWhiteSpace(PlanPath)
        && !string.IsNullOrWhiteSpace(EndpointJobsFolder)
        && !IsSubmitting;

    partial void OnCurrentStepChanged(WizardStep value) => NotifyAllCanExecute();
    partial void OnPlanPathChanged(string? value) => SubmitCommand.NotifyCanExecuteChanged();
    partial void OnEndpointJobsFolderChanged(string? value) => SubmitCommand.NotifyCanExecuteChanged();
    partial void OnIsSubmittingChanged(bool value) => SubmitCommand.NotifyCanExecuteChanged();

    private void NotifyAllCanExecute()
    {
        NextCommand.NotifyCanExecuteChanged();
        BackCommand.NotifyCanExecuteChanged();
        SubmitCommand.NotifyCanExecuteChanged();
    }
}
