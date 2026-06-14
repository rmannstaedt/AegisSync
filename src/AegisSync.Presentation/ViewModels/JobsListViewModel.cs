namespace AegisSync.Presentation;

public sealed class DeepVerificationDetailsRequestedEventArgs : EventArgs
{
    public DeepVerificationDetailsRequestedEventArgs(string taskId, string? displayName)
    {
        TaskId = taskId;
        DisplayName = displayName;
    }

    public string TaskId { get; }
    public string? DisplayName { get; }
}

// Jobs page. The primary row is the named job definition; execution runs are
// shown as history for the selected definition.
public partial class JobsListViewModel : ObservableObject
{
    private readonly IOrchestratorControlClient _client;
    private readonly IFileOpener? _fileOpener;
    private readonly Action<string>? _diagnosticsLog;
    private int _selectionLoadVersion;
    private int _selectionChangeVersion;
    private CancellationTokenSource? _selectionLoadCts;
    private int _inlineEditorLoadVersion;
    private CancellationTokenSource? _inlineEditorLoadCts;
    private string? _inlineEditorDefinitionKey;
    private bool _isRefreshingAfterTerminalDetails;
    private bool _isRefreshingRows;
    private bool _hasCompletedInitialRefresh;
    private PendingRunSelection? _pendingRunSelection;

    public JobDetailsViewModel? Details { get; }
    public WizardTasksViewModel? WizardTasks { get; }
    public ProfileEditorViewModel? DefinitionEditor { get; }
    public ProfileEditorViewModel InlineDefinitionEditor { get; }
    public ObservableCollection<JobDefinitionRowViewModel> JobDefinitions { get; } = [];

    [ObservableProperty]
    private JobDefinitionRowViewModel? _selectedDefinition;

    [ObservableProperty]
    private JobRunRowViewModel? _selectedRun;

    [ObservableProperty]
    private bool _isLoading = true;

    [ObservableProperty]
    private bool _isRunsLoading;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private string? _currentJobActionErrorMessage;

    [ObservableProperty]
    private bool _playCompletionSounds = true;

    public event EventHandler<ProfileSummaryDto>? RunRequested;
    public event EventHandler<ProfileSummaryDto>? RunWithDeepVerifyRequested;
    public event EventHandler<string>? ReviewPlanRequested;
    public event EventHandler<DeepVerificationDetailsRequestedEventArgs>? DeepVerificationDetailsRequested;

    public JobsListViewModel(
        IOrchestratorControlClient client,
        JobDetailsViewModel? details = null,
        WizardTasksViewModel? wizardTasks = null,
        ProfileEditorViewModel? definitionEditor = null,
        IFolderPicker? folderPicker = null,
        IFileOpener? fileOpener = null,
        Action<string>? diagnosticsLog = null)
    {
        _client = client;
        _fileOpener = fileOpener;
        _diagnosticsLog = diagnosticsLog;
        Details = details;
        WizardTasks = wizardTasks;
        DefinitionEditor = definitionEditor;
        InlineDefinitionEditor = new ProfileEditorViewModel(client, folderPicker);
        InlineDefinitionEditor.PropertyChanged += OnInlineDefinitionEditorPropertyChanged;
        if (Details is not null)
        {
            Details.BeforeUserActionAsync = SaveInlineDefinitionEditsIfNeededAsync;
            Details.PlayCompletionSounds = PlayCompletionSounds;
            Details.ReviewPlanRequested += OnDetailsReviewPlanRequested;
            Details.LiveRunTerminalStatusReached += OnDetailsLiveRunTerminalStatusReached;
        }
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var refreshElapsed = System.Diagnostics.Stopwatch.StartNew();
        var isInitialLoad = !_hasCompletedInitialRefresh;
        if (isInitialLoad)
            IsLoading = true;
        ErrorMessage = null;
        try
        {
            var refreshStartedSelectedDefinitionKey = SelectedDefinition?.Key;
            var refreshStartedSelectedRunId = SelectedRun?.RunId;
            var refreshStartedSelectedRunIsGroup = SelectedRun?.IsGroup;
            var refreshStartedSelectionVersion = _selectionChangeVersion;

            var profiles = await _client.ListProfilesAsync(ct);
            TraceRefreshPhase($"profiles={profiles.Count}", refreshElapsed);

            if (isInitialLoad)
            {
                var selection = ResolveRefreshSelection(
                    refreshStartedSelectionVersion,
                    refreshStartedSelectedDefinitionKey,
                    refreshStartedSelectedRunId,
                    refreshStartedSelectedRunIsGroup);
            ApplyRefreshSnapshot(
                profiles,
                profileDetails: new Dictionary<string, ProfileDto>(StringComparer.OrdinalIgnoreCase),
                runs: [],
                preparationStatuses: new Dictionary<string, NamedJobStatus>(StringComparer.OrdinalIgnoreCase),
                selection.DefinitionKey,
                selection.RunId,
                selection.RunIsGroup,
                allowDefaultRunSelection: false);
                IsLoading = false;
            }

            IsRunsLoading = isInitialLoad && profiles.Count > 0;

            var profileDetailsTask = LoadProfileDetailsAsync(profiles, ct);
            var jobsTask = _client.ListJobsAsync(ct);
            var groupsTask = _client.ListJobGroupsAsync(ct);
            var wizardTasksTask = _client.ListWizardTasksAsync(ct);
            await Task.WhenAll(profileDetailsTask, jobsTask, groupsTask, wizardTasksTask);
            var profileDetails = await profileDetailsTask;
            var jobs = await jobsTask;
            var groups = await groupsTask;
            var wizardTasks = await wizardTasksTask;
            TraceRefreshPhase(
                $"details={profileDetails.Count}, jobs={jobs.Count}, groups={groups.Count}, wizardTasks={wizardTasks.Count}",
                refreshElapsed);
            WizardTasks?.ReplaceTasks(wizardTasks);
            var groupedRunIds = groups
                .SelectMany(g => g.Children.Select(c => c.RunId))
                .ToHashSet(StringComparer.Ordinal);
            var runs = BuildRunRows(
                jobs,
                groups,
                groupedRunIds,
                statusHints: new Dictionary<string, JobStatusDto>(StringComparer.Ordinal),
                wizardTasks);
            var preparationStatuses = BuildPreparationStatusMap(wizardTasks);

            var fullSelection = ResolveRefreshSelection(
                refreshStartedSelectionVersion,
                refreshStartedSelectedDefinitionKey,
                refreshStartedSelectedRunId,
                refreshStartedSelectedRunIsGroup);
            ApplyRefreshSnapshot(
                profiles,
                profileDetails,
                runs,
                preparationStatuses,
                fullSelection.DefinitionKey,
                fullSelection.RunId,
                fullSelection.RunIsGroup,
                allowDefaultRunSelection: true);
            IsRunsLoading = false;

            EnsureSelectedRunDetailsLoaded();

            var statusHints = await LoadRunStatusHintsAsync(jobs, groups, ct);
            TraceRefreshPhase($"statusHints={statusHints.Count}", refreshElapsed);
            if (statusHints.Count > 0)
            {
                runs = BuildRunRows(jobs, groups, groupedRunIds, statusHints, wizardTasks);
                var statusSelection = ResolveCurrentRefreshSelection();
                ApplyRefreshSnapshot(
                    profiles,
                    profileDetails,
                    runs,
                    preparationStatuses,
                    statusSelection.DefinitionKey,
                    statusSelection.RunId,
                    statusSelection.RunIsGroup,
                    allowDefaultRunSelection: true);
                EnsureSelectedRunDetailsLoaded();
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            _hasCompletedInitialRefresh = true;
            IsLoading = false;
            IsRunsLoading = false;
            TraceRefreshPhase("complete", refreshElapsed);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    public async Task RunAsync(CancellationToken ct = default)
    {
        if (SelectedDefinition is null)
            return;

        if (!SelectedDefinition.IsReadyToRun)
        {
            CurrentJobActionErrorMessage = $"Job '{SelectedDefinition.Name}' is {SelectedDefinition.StatusText.ToLowerInvariant()} and cannot start yet.";
            return;
        }

        if (!await SaveInlineDefinitionEditsIfNeededAsync(ct))
            return;

        RunRequested?.Invoke(this, SelectedDefinition.ToProfileSummary());
    }

    public bool CanRun => SelectedDefinition?.IsReadyToRun == true;
    public bool CanEditDefinition => SelectedDefinition is not null && DefinitionEditor is not null;
    public bool CanCopyDefinition => SelectedDefinition is not null && DefinitionEditor is not null;
    public bool CanDeleteDefinition => SelectedDefinition is not null;
    public bool CanRunWithDeepVerify => SelectedDefinition?.IsReadyToRun == true;
    public bool CanOpenSelectedRun => SelectedRun is not null;
    public bool CanEditInlineDefinition => !InlineDefinitionEditor.IsBusy &&
        !string.IsNullOrWhiteSpace(InlineDefinitionEditor.ProfileName);
    public bool CanRemoveInlineFolderPair => CanEditInlineDefinition && InlineDefinitionEditor.SelectedPair is not null;
    public bool CanSaveInlineDefinition => CanEditInlineDefinition && InlineDefinitionEditor.CanSaveChanges;
    public bool CanReloadInlineDefinition => SelectedDefinition is not null && !InlineDefinitionEditor.IsBusy;
    public bool HasUnsavedInlineDefinitionChanges => InlineDefinitionEditor.IsDirty;

    public void TrackSubmittedRun(SubmittedRunEventArgs run)
    {
        _pendingRunSelection = new PendingRunSelection(
            run.RunId,
            run.IsGroup,
            run.JobDefinitionName,
            run.DisplayName);
        ErrorMessage = null;
        CurrentJobActionErrorMessage = null;
        StatusMessage = run.IsGroup
            ? $"Run group started for '{run.DisplayName ?? run.RunId}'. Waiting for live status..."
            : $"Run started for '{run.DisplayName ?? run.RunId}'. Waiting for live status...";

        if (!string.IsNullOrWhiteSpace(run.JobDefinitionName))
        {
            SelectedDefinition = JobDefinitions.FirstOrDefault(d =>
                string.Equals(d.Key, run.JobDefinitionName, StringComparison.OrdinalIgnoreCase)) ??
                SelectedDefinition;
        }

        if (SelectedDefinition is not null)
        {
            SelectedRun = SelectedDefinition.Runs.FirstOrDefault(r =>
                r.IsGroup == run.IsGroup &&
                string.Equals(r.RunId, run.RunId, StringComparison.Ordinal));
        }
    }

    public async Task<bool> LoadSelectedDefinitionForEditingAsync(CancellationToken ct = default)
    {
        if (SelectedDefinition is null || DefinitionEditor is null)
            return false;

        await DefinitionEditor.LoadAsync(SelectedDefinition.Key, ct);
        return true;
    }

    public Task<bool> PrepareEmptyDefinitionForEditingAsync(CancellationToken ct = default)
    {
        if (DefinitionEditor is null)
            return Task.FromResult(false);

        DefinitionEditor.NewProfile();
        return Task.FromResult(true);
    }

    public async Task<bool> PrepareSelectedDefinitionCopyForEditingAsync(CancellationToken ct = default)
    {
        if (SelectedDefinition is null || DefinitionEditor is null)
            return false;

        return await DefinitionEditor.LoadCopyAsync(SelectedDefinition.Key, ct);
    }

    [RelayCommand(CanExecute = nameof(CanEditInlineDefinition))]
    public void AddInlineFolderPair()
    {
        InlineDefinitionEditor.AddPair();
    }

    [RelayCommand(CanExecute = nameof(CanRemoveInlineFolderPair))]
    public void RemoveInlineFolderPair()
    {
        InlineDefinitionEditor.RemoveSelectedPair();
    }

    [RelayCommand(CanExecute = nameof(CanSaveInlineDefinition))]
    public async Task SaveInlineDefinitionAsync(CancellationToken ct = default)
    {
        if (!await SaveInlineDefinitionEditsAsync(ct))
            return;

        var savedName = InlineDefinitionEditor.ProfileName;
        await RefreshAsync(ct);

        if (!string.IsNullOrWhiteSpace(savedName))
        {
            SelectedDefinition = JobDefinitions.FirstOrDefault(
                d => string.Equals(d.Key, savedName, StringComparison.OrdinalIgnoreCase));
        }
    }

    public async Task<bool> SaveInlineDefinitionEditsAsync(CancellationToken ct = default)
    {
        if (!CanSaveInlineDefinition)
        {
            SetIncompleteInlineDefinitionError();
            return false;
        }

        ErrorMessage = null;
        CurrentJobActionErrorMessage = null;
        await InlineDefinitionEditor.SaveAsync(ct);
        if (!string.IsNullOrWhiteSpace(InlineDefinitionEditor.ErrorMessage))
        {
            ErrorMessage = InlineDefinitionEditor.ErrorMessage;
            CurrentJobActionErrorMessage = InlineDefinitionEditor.ErrorMessage;
            return false;
        }

        StatusMessage = InlineDefinitionEditor.StatusMessage;
        CurrentJobActionErrorMessage = null;
        _inlineEditorDefinitionKey = InlineDefinitionEditor.ProfileName;
        NotifyInlineDefinitionCommandState();
        return true;
    }

    public async Task<bool> SaveInlineDefinitionEditsIfNeededAsync(CancellationToken ct = default)
    {
        if (!InlineDefinitionEditor.IsDirty)
            return true;

        if (!CanSaveInlineDefinition)
        {
            SetIncompleteInlineDefinitionError();
            return false;
        }

        return await SaveInlineDefinitionEditsAsync(ct);
    }

    private void SetIncompleteInlineDefinitionError()
    {
        StatusMessage = null;
        ErrorMessage = null;
        CurrentJobActionErrorMessage = "Complete the folder-pair edits before continuing, or use Reload to discard them.";
    }

    [RelayCommand(CanExecute = nameof(CanOpenSelectedRun))]
    public void OpenSelectedRun()
    {
        if (SelectedRun is not { } selected)
            return;

        if (selected.IsDeepVerification)
        {
            RequestDeepVerificationDetails(selected.RunId, DisplayNameForRunDetails(selected));
            return;
        }

        ReviewPlanRequested?.Invoke(this, selected.RunId);
    }

    public void AbandonInlineDefinitionChanges()
    {
        InlineDefinitionEditor.IsDirty = false;
        CurrentJobActionErrorMessage = null;
        NotifyInlineDefinitionCommandState();
    }

    [RelayCommand(CanExecute = nameof(CanReloadInlineDefinition))]
    public async Task ReloadInlineDefinitionAsync(CancellationToken ct = default)
    {
        if (SelectedDefinition is null)
            return;

        CurrentJobActionErrorMessage = null;
        _inlineEditorLoadCts?.Cancel();
        await LoadInlineDefinitionAsync(
            SelectedDefinition.Key,
            ++_inlineEditorLoadVersion,
            ct,
            "Reloaded folder pairs from saved job definition.");
        if (!string.IsNullOrWhiteSpace(InlineDefinitionEditor.ErrorMessage))
            ErrorMessage = InlineDefinitionEditor.ErrorMessage;
        else
            StatusMessage = InlineDefinitionEditor.StatusMessage;
    }

    [RelayCommand(CanExecute = nameof(CanDeleteDefinition))]
    public async Task DeleteSelectedDefinitionAsync(CancellationToken ct = default)
    {
        if (SelectedDefinition is null)
            return;

        var key = SelectedDefinition.Key;
        var displayName = SelectedDefinition.Name;
        ErrorMessage = null;
        StatusMessage = null;

        try
        {
            await _client.DeleteProfileAsync(key, ct);
            StatusMessage = $"Deleted job '{displayName}'.";
            await RefreshAsync(ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            StatusMessage = null;
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunWithDeepVerify))]
    public async Task RunWithDeepVerifyAsync(CancellationToken ct = default)
    {
        if (SelectedDefinition is null)
            return;

        if (!SelectedDefinition.IsReadyToRun)
        {
            CurrentJobActionErrorMessage = $"Job '{SelectedDefinition.Name}' is {SelectedDefinition.StatusText.ToLowerInvariant()} and cannot start yet.";
            return;
        }

        if (!await SaveInlineDefinitionEditsIfNeededAsync(ct))
            return;

        ErrorMessage = null;
        CurrentJobActionErrorMessage = null;
        StatusMessage = $"Preparing '{SelectedDefinition.Name}' with checksum compare for every folder pair...";
        RunWithDeepVerifyRequested?.Invoke(this, SelectedDefinition.ToProfileSummary());
    }

    partial void OnSelectedDefinitionChanged(JobDefinitionRowViewModel? value)
    {
        if (!_isRefreshingRows)
            _selectionChangeVersion++;

        RunCommand.NotifyCanExecuteChanged();
        DeleteSelectedDefinitionCommand.NotifyCanExecuteChanged();
        RunWithDeepVerifyCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanRun));
        OnPropertyChanged(nameof(CanEditDefinition));
        OnPropertyChanged(nameof(CanCopyDefinition));
        OnPropertyChanged(nameof(CanDeleteDefinition));
        OnPropertyChanged(nameof(CanRunWithDeepVerify));
        OnPropertyChanged(nameof(CanOpenSelectedRun));
        OpenSelectedRunCommand.NotifyCanExecuteChanged();
        NotifyInlineDefinitionCommandState();

        if (_isRefreshingRows)
            return;

        SelectedRun = value?.Runs.FirstOrDefault();
        BeginInlineDefinitionLoad(value);
    }
    partial void OnSelectedRunChanged(JobRunRowViewModel? value)
    {
        if (!_isRefreshingRows)
            _selectionChangeVersion++;

        OnPropertyChanged(nameof(CanOpenSelectedRun));
        OpenSelectedRunCommand.NotifyCanExecuteChanged();

        if (_isRefreshingRows)
            return;

        if (Details is null)
            return;

        if (value is null)
        {
            Details.Clear();
            CurrentJobActionErrorMessage = null;
            return;
        }

        BeginSelectedRunLoad(value);
    }

    private void OnDetailsReviewPlanRequested(object? sender, string runId) =>
        ReviewPlanRequested?.Invoke(this, runId);

    private async void OnDetailsLiveRunTerminalStatusReached(object? sender, EventArgs e)
    {
        if (_isRefreshingAfterTerminalDetails ||
            sender is not JobDetailsViewModel details ||
            !ReferenceEquals(details, Details) ||
            SelectedRun is not { } selected ||
            selected.IsDeepVerification ||
            details.IsDeepVerification ||
            details.IsGroup != selected.IsGroup ||
            !string.Equals(details.RunId, selected.RunId, StringComparison.Ordinal))
        {
            return;
        }

        _isRefreshingAfterTerminalDetails = true;
        try
        {
            await RefreshAsync();
        }
        catch (OperationCanceledException) { }
        finally
        {
            _isRefreshingAfterTerminalDetails = false;
        }
    }

    private void RequestDeepVerificationDetails(string taskId, string? displayName) =>
        DeepVerificationDetailsRequested?.Invoke(
            this,
            new DeepVerificationDetailsRequestedEventArgs(taskId, displayName));

    partial void OnPlayCompletionSoundsChanged(bool value)
    {
        if (Details is not null)
            Details.PlayCompletionSounds = value;
    }

    private void EnsureSelectedRunDetailsLoaded()
    {
        if (Details is null)
            return;

        if (SelectedRun is null)
        {
            Details.Clear();
            return;
        }

        if (!string.Equals(Details.RunId, SelectedRun.RunId, StringComparison.Ordinal) ||
            Details.IsGroup != SelectedRun.IsGroup)
        {
            BeginSelectedRunLoad(SelectedRun);
        }
    }

    private void BeginInlineDefinitionLoad(JobDefinitionRowViewModel? definition)
    {
        _inlineEditorLoadCts?.Cancel();

        if (definition is null)
        {
            _inlineEditorDefinitionKey = null;
            InlineDefinitionEditor.Clear();
            NotifyInlineDefinitionCommandState();
            return;
        }

        if (InlineDefinitionEditor.IsDirty &&
            !string.Equals(_inlineEditorDefinitionKey, definition.Key, StringComparison.OrdinalIgnoreCase))
        {
            StatusMessage = $"Save or reload folder-pair edits for '{InlineDefinitionEditor.ProfileDisplayName}' before editing another job.";
            NotifyInlineDefinitionCommandState();
            return;
        }

        var version = ++_inlineEditorLoadVersion;
        var cts = new CancellationTokenSource();
        _inlineEditorLoadCts = cts;
        _ = LoadInlineDefinitionAsync(definition.Key, version, cts.Token);
    }

    private async Task LoadInlineDefinitionAsync(
        string definitionKey,
        int version,
        CancellationToken ct,
        string? loadedStatusMessage = null)
    {
        InlineDefinitionEditor.IsBusy = true;
        InlineDefinitionEditor.ErrorMessage = null;

        try
        {
            var profile = await _client.GetProfileAsync(definitionKey, ct);
            if (version != _inlineEditorLoadVersion || ct.IsCancellationRequested)
                return;

            if (profile is null)
            {
                _inlineEditorDefinitionKey = null;
                InlineDefinitionEditor.Clear();
                InlineDefinitionEditor.ErrorMessage = $"Job definition '{definitionKey}' not found.";
                return;
            }

            _inlineEditorDefinitionKey = definitionKey;
            InlineDefinitionEditor.LoadProfile(definitionKey, profile, loadedStatusMessage);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (version == _inlineEditorLoadVersion)
                InlineDefinitionEditor.ErrorMessage = ex.Message;
        }
        finally
        {
            if (version == _inlineEditorLoadVersion)
                InlineDefinitionEditor.IsBusy = false;
            NotifyInlineDefinitionCommandState();
        }
    }

    private void SyncInlineDefinitionEditorFromSnapshot(IReadOnlyDictionary<string, ProfileDto> profileDetails)
    {
        if (SelectedDefinition is null)
        {
            if (!InlineDefinitionEditor.IsDirty && !InlineDefinitionEditor.IsBusy)
            {
                _inlineEditorDefinitionKey = null;
                InlineDefinitionEditor.Clear();
                CurrentJobActionErrorMessage = null;
            }

            NotifyInlineDefinitionCommandState();
            return;
        }

        if (InlineDefinitionEditor.IsDirty || InlineDefinitionEditor.IsBusy)
        {
            NotifyInlineDefinitionCommandState();
            return;
        }

        if (!profileDetails.TryGetValue(SelectedDefinition.Key, out var profile))
        {
            NotifyInlineDefinitionCommandState();
            return;
        }

        _inlineEditorDefinitionKey = SelectedDefinition.Key;
        InlineDefinitionEditor.LoadProfile(SelectedDefinition.Key, profile);
        NotifyInlineDefinitionCommandState();
    }

    private void OnInlineDefinitionEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        NotifyInlineDefinitionCommandState();
        if (e.PropertyName == nameof(ProfileEditorViewModel.IsDirty))
        {
            OnPropertyChanged(nameof(HasUnsavedInlineDefinitionChanges));
            if (!InlineDefinitionEditor.IsDirty)
                CurrentJobActionErrorMessage = null;
        }

        if (InlineDefinitionEditor.IsDirty && CanSaveInlineDefinition)
            CurrentJobActionErrorMessage = null;
    }

    private void NotifyInlineDefinitionCommandState()
    {
        AddInlineFolderPairCommand.NotifyCanExecuteChanged();
        RemoveInlineFolderPairCommand.NotifyCanExecuteChanged();
        SaveInlineDefinitionCommand.NotifyCanExecuteChanged();
        ReloadInlineDefinitionCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanEditInlineDefinition));
        OnPropertyChanged(nameof(CanRemoveInlineFolderPair));
        OnPropertyChanged(nameof(CanSaveInlineDefinition));
        OnPropertyChanged(nameof(CanReloadInlineDefinition));
    }

    private void BeginSelectedRunLoad(JobRunRowViewModel value)
    {
        var version = ++_selectionLoadVersion;
        _selectionLoadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _selectionLoadCts = cts;
        _ = LoadSelectedRunAsync(value, version, cts);
    }

    private async Task LoadSelectedRunAsync(
        JobRunRowViewModel selected,
        int version,
        CancellationTokenSource cts)
    {
        try
        {
            var selectedDisplayName = DisplayNameForRunDetails(selected);
            if (selected.IsDeepVerification)
                await Details!.LoadDeepVerificationAsync(selected.RunId, selectedDisplayName, cts.Token);
            else if (selected.IsGroup)
                await Details!.LoadGroupAsync(selected.RunId, cts.Token);
            else
                await Details!.LoadAsync(selected.RunId, cts.Token);

            if (IsCurrentSelection(selected, version) && !cts.IsCancellationRequested)
                Details.JobFolder = selected.JobFolder;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (IsCurrentSelection(selected, version))
                ErrorMessage = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_selectionLoadCts, cts))
                _selectionLoadCts = null;
            cts.Dispose();
        }
    }

    private string DisplayNameForRunDetails(JobRunRowViewModel run)
    {
        if (run.IsDeepVerification && SelectedDefinition is { } definition)
            return definition.Name;

        return string.IsNullOrWhiteSpace(run.DisplayName) ? run.RunId : run.DisplayName;
    }

    private bool IsCurrentSelection(JobRunRowViewModel selected, int version) =>
        version == _selectionLoadVersion &&
        ReferenceEquals(SelectedRun, selected);

    private RefreshSelection ResolveRefreshSelection(
        int refreshStartedSelectionVersion,
        string? refreshStartedSelectedDefinitionKey,
        string? refreshStartedSelectedRunId,
        bool? refreshStartedSelectedRunIsGroup)
    {
        var selectionChangedDuringRefresh = refreshStartedSelectionVersion != _selectionChangeVersion;
        var selectedDefinitionKey = selectionChangedDuringRefresh
            ? SelectedDefinition?.Key
            : refreshStartedSelectedDefinitionKey;
        var selectedRunId = selectionChangedDuringRefresh
            ? SelectedRun?.RunId
            : refreshStartedSelectedRunId;
        var selectedRunIsGroup = selectionChangedDuringRefresh
            ? SelectedRun?.IsGroup
            : refreshStartedSelectedRunIsGroup;

        return _pendingRunSelection is { } pendingRunSelection
            ? new RefreshSelection(
                pendingRunSelection.JobDefinitionName ?? selectedDefinitionKey,
                pendingRunSelection.RunId,
                pendingRunSelection.IsGroup)
            : new RefreshSelection(selectedDefinitionKey, selectedRunId, selectedRunIsGroup);
    }

    private RefreshSelection ResolveCurrentRefreshSelection() =>
        ResolveRefreshSelection(
            _selectionChangeVersion,
            SelectedDefinition?.Key,
            SelectedRun?.RunId,
            SelectedRun?.IsGroup);

    private void ApplyRefreshSnapshot(
        IReadOnlyList<ProfileSummaryDto> profiles,
        IReadOnlyDictionary<string, ProfileDto> profileDetails,
        IReadOnlyList<JobRunRowViewModel> runs,
        IReadOnlyDictionary<string, NamedJobStatus> preparationStatuses,
        string? desiredDefinitionKey,
        string? desiredRunId,
        bool? desiredRunIsGroup,
        bool allowDefaultRunSelection)
    {
        _isRefreshingRows = true;
        try
        {
            var definitions = profiles
                .OrderBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .Select(profile =>
                {
                    profileDetails.TryGetValue(profile.Name, out var detail);
                    var definitionRuns = runs
                        .Where(r => string.Equals(r.JobDefinitionName, profile.Name, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(r => r.CreatedAt)
                        .ToArray();
                    NamedJobStatus? preparationStatus = preparationStatuses.TryGetValue(profile.Name, out var matchedPreparationStatus)
                        ? matchedPreparationStatus
                        : null;
                    return new JobDefinitionSnapshot(profile, detail, definitionRuns, preparationStatus);
                })
                .ToArray();
            ApplyDefinitionRows(definitions);

            SelectedDefinition = JobDefinitions.FirstOrDefault(
                    d => string.Equals(d.Key, desiredDefinitionKey, StringComparison.Ordinal)) ??
                JobDefinitions.FirstOrDefault();

            if (SelectedDefinition is null)
            {
                SelectedRun = null;
            }
            else
            {
                SelectedRun = desiredRunId is not null && desiredRunIsGroup is not null
                    ? SelectedDefinition.Runs.FirstOrDefault(r =>
                        r.IsGroup == desiredRunIsGroup.Value &&
                        string.Equals(r.RunId, desiredRunId, StringComparison.Ordinal))
                    : null;
                if (allowDefaultRunSelection && _pendingRunSelection is null)
                    SelectedRun ??= SelectedDefinition.Runs.FirstOrDefault();
            }

            if (_pendingRunSelection is { } pending &&
                SelectedRun is { } selected &&
                selected.IsGroup == pending.IsGroup &&
                string.Equals(selected.RunId, pending.RunId, StringComparison.Ordinal))
            {
                _pendingRunSelection = null;
                var selectedDisplayName = DisplayNameForRunDetails(selected);
                StatusMessage = selected.IsDeepVerification
                    ? $"Showing deep verification for '{selectedDisplayName}'."
                    : $"Showing live progress for '{selectedDisplayName}'.";
            }

            SyncInlineDefinitionEditorFromSnapshot(profileDetails);
            NotifyJobDefinitionCommandState();
        }
        finally
        {
            _isRefreshingRows = false;
        }
    }

    private async Task<Dictionary<string, ProfileDto>> LoadProfileDetailsAsync(
        IReadOnlyList<ProfileSummaryDto> profiles,
        CancellationToken ct)
    {
        var result = new Dictionary<string, ProfileDto>(StringComparer.OrdinalIgnoreCase);
        using var throttle = new SemaphoreSlim(initialCount: 4);
        var tasks = profiles.Select(LoadDetailAsync).ToArray();
        var details = await Task.WhenAll(tasks);
        foreach (var (profileName, detail) in details)
        {
            if (detail is not null)
                result[profileName] = detail;
        }

        return result;

        async Task<(string ProfileName, ProfileDto? Detail)> LoadDetailAsync(ProfileSummaryDto profile)
        {
            await throttle.WaitAsync(ct);
            try
            {
                return (profile.Name, await _client.GetProfileAsync(profile.Name, ct));
            }
            finally
            {
                throttle.Release();
            }
        }
    }

    private async Task<Dictionary<string, JobStatusDto>> LoadRunStatusHintsAsync(
        IReadOnlyList<JobSummaryDto> jobs,
        IReadOnlyList<JobGroupSummaryDto> groups,
        CancellationToken ct)
    {
        var runIds = jobs
            .Where(j => JobStatuses.IsTerminal(j.Status))
            .Select(j => j.RunId)
            .Concat(groups.SelectMany(g => g.Children
                .Where(c => JobStatuses.IsTerminal(c.Status))
                .Select(c => c.RunId)))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var result = new Dictionary<string, JobStatusDto>(StringComparer.Ordinal);
        using var throttle = new SemaphoreSlim(initialCount: 4);
        var statusTasks = runIds.Select(LoadStatusHintAsync).ToArray();
        var statuses = await Task.WhenAll(statusTasks);

        foreach (var status in statuses)
        {
            if (status is not null)
                result[status.RunId] = status;
        }

        return result;

        async Task<JobStatusDto?> LoadStatusHintAsync(string runId)
        {
            await throttle.WaitAsync(ct);
            try
            {
                return await _client.GetJobAsync(runId, ct);
            }
            finally
            {
                throttle.Release();
            }
        }
    }

    private void ApplyDefinitionRows(IReadOnlyList<JobDefinitionSnapshot> definitions)
    {
        var existing = JobDefinitions.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);
        var ordered = definitions.Select(definition =>
        {
            if (existing.TryGetValue(definition.Summary.Name, out var row))
            {
                row.Update(definition.Summary, definition.Detail, definition.Runs, definition.PreparationStatus);
                return row;
            }

            return new JobDefinitionRowViewModel(
                definition.Summary,
                definition.Detail,
                definition.Runs,
                definition.PreparationStatus);
        }).ToArray();

        for (var i = 0; i < ordered.Length; i++)
        {
            var currentIndex = JobDefinitions.IndexOf(ordered[i]);
            if (currentIndex < 0)
                JobDefinitions.Insert(i, ordered[i]);
            else if (currentIndex != i)
                JobDefinitions.Move(currentIndex, i);
        }

        while (JobDefinitions.Count > ordered.Length)
            JobDefinitions.RemoveAt(JobDefinitions.Count - 1);
    }

    private void TraceRefreshPhase(string phase, System.Diagnostics.Stopwatch elapsed)
    {
        var message = $"[AegisSync.UI] Jobs refresh {phase} at {elapsed.ElapsedMilliseconds} ms";
        System.Diagnostics.Trace.WriteLine(message);
        _diagnosticsLog?.Invoke(message);
    }

    private void NotifyJobDefinitionCommandState()
    {
        RunCommand.NotifyCanExecuteChanged();
        RunWithDeepVerifyCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanRun));
        OnPropertyChanged(nameof(CanRunWithDeepVerify));
    }

    private static IReadOnlyList<JobRunRowViewModel> BuildRunRows(
        IReadOnlyList<JobSummaryDto> jobs,
        IReadOnlyList<JobGroupSummaryDto> groups,
        HashSet<string> groupedRunIds,
        IReadOnlyDictionary<string, JobStatusDto> statusHints,
        IReadOnlyList<WizardTaskDto> wizardTasks)
    {
        var runs = new List<JobRunRowViewModel>();
        runs.AddRange(groups.Select(g => new JobRunRowViewModel(g, statusHints)));
        runs.AddRange(jobs
            .Where(j => !groupedRunIds.Contains(j.RunId))
            .Select(j => new JobRunRowViewModel(
                j,
                statusHints.TryGetValue(j.RunId, out var hint) ? hint : null)));
        runs.AddRange(wizardTasks
            .Where(t =>
                string.Equals(t.Kind, "DeepVerification", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(t.JobDefinitionName))
            .Select(t => new JobRunRowViewModel(t)));
        return runs;
    }

    private static IReadOnlyDictionary<string, NamedJobStatus> BuildPreparationStatusMap(IReadOnlyList<WizardTaskDto> wizardTasks)
    {
        var result = new Dictionary<string, NamedJobStatus>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in wizardTasks
                     .Where(task =>
                         string.Equals(task.Kind, "RunPreparation", StringComparison.OrdinalIgnoreCase) &&
                         !string.IsNullOrWhiteSpace(task.JobDefinitionName) &&
                         !IsTerminalWizardTask(task.Status)))
        {
            result.TryAdd(task.JobDefinitionName!, NamedJobStatus.Preparing);
        }

        return result;
    }

    private static bool IsTerminalWizardTask(string status) =>
        status is "Succeeded" or "Failed" or "Cancelled";

    private sealed record JobDefinitionSnapshot(
        ProfileSummaryDto Summary,
        ProfileDto? Detail,
        IReadOnlyList<JobRunRowViewModel> Runs,
        NamedJobStatus? PreparationStatus);

    private sealed record PendingRunSelection(
        string RunId,
        bool IsGroup,
        string? JobDefinitionName,
        string? DisplayName);

    private readonly record struct RefreshSelection(
        string? DefinitionKey,
        string? RunId,
        bool? RunIsGroup);
}

public sealed class JobDefinitionRowViewModel : ObservableObject
{
    private ProfileSummaryDto _summary;
    private string _key = "";
    private string _name = "";
    private string? _id;
    private string _path = "";
    private string _kind = "";
    private int _pairs;
    private DateTimeOffset? _lastRun;
    private NamedJobStatus _status;
    private int _totalRuns;

    public JobDefinitionRowViewModel(
        ProfileSummaryDto summary,
        ProfileDto? detail,
        IReadOnlyList<JobRunRowViewModel> runs,
        NamedJobStatus? preparationStatus = null)
    {
        FolderPairs = [];
        Runs = [];
        _summary = summary;
        Update(summary, detail, runs, preparationStatus);
    }

    public string Key
    {
        get => _key;
        private set => SetProperty(ref _key, value);
    }

    public string Name
    {
        get => _name;
        private set => SetProperty(ref _name, value);
    }

    public string? Id
    {
        get => _id;
        private set => SetProperty(ref _id, value);
    }

    public string Path
    {
        get => _path;
        private set => SetProperty(ref _path, value);
    }

    public string Kind
    {
        get => _kind;
        private set => SetProperty(ref _kind, value);
    }

    public int Pairs
    {
        get => _pairs;
        private set => SetProperty(ref _pairs, value);
    }

    public DateTimeOffset? LastRun
    {
        get => _lastRun;
        private set => SetProperty(ref _lastRun, value);
    }

    public NamedJobStatus Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(IsReadyToRun));
            }
        }
    }

    public string StatusText => Status.ToString();

    public int TotalRuns
    {
        get => _totalRuns;
        private set => SetProperty(ref _totalRuns, value);
    }

    public bool IsReadyToRun => Status is not NamedJobStatus.Preparing
        and not NamedJobStatus.Running
        and not NamedJobStatus.Paused;

    public ObservableCollection<JobFolderPairRowViewModel> FolderPairs { get; }
    public ObservableCollection<JobRunRowViewModel> Runs { get; }

    public ProfileSummaryDto ToProfileSummary() => _summary;

    public void Update(
        ProfileSummaryDto summary,
        ProfileDto? detail,
        IReadOnlyList<JobRunRowViewModel> runs,
        NamedJobStatus? preparationStatus = null)
    {
        _summary = summary;
        Key = summary.Name;
        Name = string.IsNullOrWhiteSpace(summary.DisplayName) ? summary.Name : summary.DisplayName;
        Path = summary.Path;
        Id = detail?.Id ?? summary.Id;
        Pairs = detail?.FolderPairs.Count ?? summary.FolderPairCount;
        Kind = DetermineKind(detail?.FolderPairs);
        TotalRuns = runs.Count;
        LastRun = runs.OrderByDescending(r => r.CreatedAt).FirstOrDefault()?.CreatedAt;
        Status = DetermineStatus(runs, preparationStatus);

        ApplyFolderPairs(detail?.FolderPairs ?? []);
        ApplyRuns(runs);
    }

    private void ApplyFolderPairs(IReadOnlyList<FolderPairDto> pairs)
    {
        var ordered = new List<JobFolderPairRowViewModel>(pairs.Count);
        foreach (var pair in pairs)
        {
            var row = FolderPairs.FirstOrDefault(existing =>
                !ordered.Contains(existing) &&
                string.Equals(existing.Id, pair.Id, StringComparison.Ordinal));

            if (row is null)
            {
                row = new JobFolderPairRowViewModel(pair);
            }
            else
            {
                row.Update(pair);
            }

            ordered.Add(row);
        }

        for (var i = 0; i < ordered.Count; i++)
        {
            var currentIndex = FolderPairs.IndexOf(ordered[i]);
            if (currentIndex < 0)
                FolderPairs.Insert(i, ordered[i]);
            else if (currentIndex != i)
                FolderPairs.Move(currentIndex, i);
        }

        while (FolderPairs.Count > ordered.Count)
            FolderPairs.RemoveAt(FolderPairs.Count - 1);
    }

    private void ApplyRuns(IReadOnlyList<JobRunRowViewModel> runs)
    {
        var ordered = new List<JobRunRowViewModel>(runs.Count);
        foreach (var run in runs)
        {
            var row = Runs.FirstOrDefault(existing =>
                !ordered.Contains(existing) &&
                existing.IsGroup == run.IsGroup &&
                existing.IsDeepVerification == run.IsDeepVerification &&
                string.Equals(existing.RunId, run.RunId, StringComparison.Ordinal));

            if (row is null)
            {
                row = run;
            }
            else
            {
                row.Update(run);
            }

            ordered.Add(row);
        }

        for (var i = 0; i < ordered.Count; i++)
        {
            var currentIndex = Runs.IndexOf(ordered[i]);
            if (currentIndex < 0)
                Runs.Insert(i, ordered[i]);
            else if (currentIndex != i)
                Runs.Move(currentIndex, i);
        }

        while (Runs.Count > ordered.Count)
            Runs.RemoveAt(Runs.Count - 1);
    }

    private static string DetermineKind(IReadOnlyList<FolderPairDto>? pairs)
    {
        if (pairs is null || pairs.Count == 0)
            return "";

        var kinds = pairs.Select(ToKind).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return kinds.Length == 1 ? kinds[0] : "Mixed";
    }

    private static string ToKind(FolderPairDto pair) =>
        pair.SyncMode switch
        {
            nameof(SyncMode.VerifyOnly) => "Verify-only",
            nameof(SyncMode.OneWayLeftToRight) or nameof(SyncMode.OneWayRightToLeft) => "One-way",
            nameof(SyncMode.TwoWay) => "Two-way",
            _ => string.IsNullOrWhiteSpace(pair.SyncMode) ? "" : pair.SyncMode
        };

    private static NamedJobStatus DetermineStatus(
        IReadOnlyList<JobRunRowViewModel> runs,
        NamedJobStatus? preparationStatus)
    {
        if (preparationStatus is { } status)
            return status;

        if (runs.Count == 0)
            return NamedJobStatus.New;

        var active = runs
            .Where(r => !JobStatuses.IsTerminal(r.Status))
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefault();
        if (active is not null)
        {
            if (active.IsPaused)
                return NamedJobStatus.Paused;

            return NamedJobStatus.Running;
        }

        var latest = runs.OrderByDescending(r => r.CreatedAt).First();

        if (latest.HasFailures)
            return NamedJobStatus.Failed;

        return latest.Status switch
        {
            JobStatus.Completed => NamedJobStatus.Succeeded,
            JobStatus.Cancelled => NamedJobStatus.Cancelled,
            JobStatus.Failed => NamedJobStatus.Failed,
            _ => NamedJobStatus.Failed
        };
    }
}

public sealed class JobFolderPairRowViewModel : ObservableObject
{
    private string _id = "";
    private string _displayName = "";
    private bool _isEnabled;
    private string _leftPath = "";
    private string _rightPath = "";
    private string _syncMode = "";
    private string _compareMode = "";
    private string _verificationMode = "";

    public JobFolderPairRowViewModel(FolderPairDto pair)
    {
        Update(pair);
    }

    public string Id
    {
        get => _id;
        private set => SetProperty(ref _id, value);
    }

    public string DisplayName
    {
        get => _displayName;
        private set => SetProperty(ref _displayName, value);
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        private set => SetProperty(ref _isEnabled, value);
    }

    public string LeftPath
    {
        get => _leftPath;
        private set => SetProperty(ref _leftPath, value);
    }

    public string RightPath
    {
        get => _rightPath;
        private set => SetProperty(ref _rightPath, value);
    }

    public string SyncMode
    {
        get => _syncMode;
        private set => SetProperty(ref _syncMode, value);
    }

    public string CompareMode
    {
        get => _compareMode;
        private set => SetProperty(ref _compareMode, value);
    }

    public string VerificationMode
    {
        get => _verificationMode;
        private set => SetProperty(ref _verificationMode, value);
    }

    public void Update(FolderPairDto pair)
    {
        Id = pair.Id;
        DisplayName = pair.DisplayName;
        IsEnabled = pair.IsEnabled;
        LeftPath = pair.LeftPath;
        RightPath = pair.RightPath;
        SyncMode = pair.SyncMode;
        CompareMode = pair.CompareMode;
        VerificationMode = pair.VerificationMode;
    }
}

public sealed class JobRunRowViewModel : ObservableObject
{
    private string _runId = "";
    private DateTimeOffset _createdAt;
    private DateTimeOffset? _lastUpdatedAt;
    private JobStatus _status;
    private string _jobFolder = "";
    private string _displayName = "";
    private string? _jobDefinitionName;
    private bool _isGroup;
    private bool _isDeepVerification;
    private int _childCount;
    private bool _hasFailures;
    private bool _isPaused;
    private string? _statusTextOverride;

    public JobRunRowViewModel(JobSummaryDto summary, JobStatusDto? statusHint = null)
    {
        Update(summary, statusHint);
    }

    public JobRunRowViewModel(
        JobGroupSummaryDto summary,
        IReadOnlyDictionary<string, JobStatusDto>? statusHints = null)
    {
        Update(summary, statusHints);
    }

    public JobRunRowViewModel(WizardTaskDto task)
    {
        Update(task);
    }

    public string RunId
    {
        get => _runId;
        private set => SetProperty(ref _runId, value);
    }

    public DateTimeOffset CreatedAt
    {
        get => _createdAt;
        private set => SetProperty(ref _createdAt, value);
    }

    public DateTimeOffset? LastUpdatedAt
    {
        get => _lastUpdatedAt;
        private set => SetProperty(ref _lastUpdatedAt, value);
    }

    public JobStatus Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
                OnPropertyChanged(nameof(StatusText));
        }
    }

    public string JobFolder
    {
        get => _jobFolder;
        private set => SetProperty(ref _jobFolder, value);
    }

    public string DisplayName
    {
        get => _displayName;
        private set => SetProperty(ref _displayName, value);
    }

    public string? JobDefinitionName
    {
        get => _jobDefinitionName;
        private set => SetProperty(ref _jobDefinitionName, value);
    }

    public bool IsGroup
    {
        get => _isGroup;
        private set
        {
            if (SetProperty(ref _isGroup, value))
                OnPropertyChanged(nameof(Kind));
        }
    }

    public bool IsDeepVerification
    {
        get => _isDeepVerification;
        private set
        {
            if (SetProperty(ref _isDeepVerification, value))
                OnPropertyChanged(nameof(Kind));
        }
    }

    public int ChildCount
    {
        get => _childCount;
        private set
        {
            if (SetProperty(ref _childCount, value))
                OnPropertyChanged(nameof(Kind));
        }
    }

    public bool HasFailures
    {
        get => _hasFailures;
        private set
        {
            if (SetProperty(ref _hasFailures, value))
                OnPropertyChanged(nameof(StatusText));
        }
    }

    public bool IsPaused
    {
        get => _isPaused;
        private set => SetProperty(ref _isPaused, value);
    }

    public string Kind => IsDeepVerification ? "Deep verify" : IsGroup ? $"Group ({ChildCount})" : "Run";
    public string StatusText => _statusTextOverride ?? (HasFailures ? "Failed" : Status.ToString());

    public void Update(JobRunRowViewModel source)
    {
        RunId = source.RunId;
        CreatedAt = source.CreatedAt;
        LastUpdatedAt = source.LastUpdatedAt;
        Status = source.Status;
        JobFolder = source.JobFolder;
        DisplayName = source.DisplayName;
        JobDefinitionName = source.JobDefinitionName;
        IsGroup = source.IsGroup;
        IsDeepVerification = source.IsDeepVerification;
        ChildCount = source.ChildCount;
        HasFailures = source.HasFailures;
        IsPaused = source.IsPaused;
        _statusTextOverride = source._statusTextOverride;
        OnPropertyChanged(nameof(Kind));
        OnPropertyChanged(nameof(StatusText));
    }

    private void Update(JobSummaryDto summary, JobStatusDto? statusHint)
    {
        RunId = summary.RunId;
        CreatedAt = summary.CreatedAt;
        LastUpdatedAt = summary.LastUpdatedAt;
        Status = summary.Status;
        JobFolder = summary.JobFolder;
        DisplayName = string.IsNullOrWhiteSpace(summary.DisplayName) ? "Run" : summary.DisplayName;
        JobDefinitionName = summary.JobDefinitionName;
        IsGroup = false;
        IsDeepVerification = false;
        ChildCount = 0;
        HasFailures = HasFailureCounts(statusHint);
        IsPaused = summary.IsPaused || statusHint is { IsPaused: true };
        _statusTextOverride = null;
    }

    private void Update(
        JobGroupSummaryDto summary,
        IReadOnlyDictionary<string, JobStatusDto>? statusHints)
    {
        RunId = summary.GroupId;
        CreatedAt = summary.CreatedAt;
        LastUpdatedAt = summary.LastUpdatedAt;
        Status = summary.Status;
        JobFolder = summary.GroupFolder;
        IsGroup = true;
        IsDeepVerification = false;
        ChildCount = summary.Children.Count;
        DisplayName = string.IsNullOrWhiteSpace(summary.DisplayName)
            ? $"Job group ({ChildCount})"
            : summary.DisplayName;
        JobDefinitionName = summary.JobDefinitionName;
        HasFailures = summary.Children.Any(c =>
            statusHints is not null &&
            statusHints.TryGetValue(c.RunId, out var hint) &&
            HasFailureCounts(hint));
        IsPaused = summary.IsPaused || summary.Children.Any(c =>
            c.IsPaused ||
            statusHints is not null &&
            statusHints.TryGetValue(c.RunId, out var hint) &&
            hint.IsPaused);
        _statusTextOverride = null;
    }

    private void Update(WizardTaskDto task)
    {
        RunId = task.TaskId;
        CreatedAt = task.CreatedAt;
        LastUpdatedAt = task.CompletedAt ?? task.StartedAt ?? task.CreatedAt;
        Status = ToJobStatus(task.Status);
        JobFolder = task.DeepVerificationResult?.OutputFolder ?? "";
        DisplayName = "Deep verification";
        JobDefinitionName = task.JobDefinitionName;
        IsGroup = false;
        IsDeepVerification = true;
        ChildCount = 0;
        HasFailures = string.Equals(task.Status, "Failed", StringComparison.OrdinalIgnoreCase) ||
            task.DeepVerificationResult is { Problems: > 0 };
        IsPaused = false;
        _statusTextOverride = ToDeepVerificationStatusText(task);
        OnPropertyChanged(nameof(StatusText));
    }

    private static bool HasFailureCounts(JobStatusDto? status) =>
        status is { Failed: > 0 } or { VerificationFailed: > 0 };

    private static JobStatus ToJobStatus(string status) =>
        status switch
        {
            "Queued" => JobStatus.Created,
            "Running" or "Cancelling" => JobStatus.Running,
            "Cancelled" => JobStatus.Cancelled,
            _ => JobStatus.Completed
        };

    private static string ToDeepVerificationStatusText(WizardTaskDto task)
    {
        if (string.Equals(task.Status, "Succeeded", StringComparison.OrdinalIgnoreCase))
        {
            return task.DeepVerificationResult is { Problems: > 0 }
                ? "Problems found"
                : "Verified";
        }

        return task.Status switch
        {
            "Queued" => "Queued",
            "Running" => "Running",
            "Cancelling" => "Cancelling",
            "Cancelled" => "Cancelled",
            "Failed" => "Failed",
            _ => task.Status
        };
    }
}
