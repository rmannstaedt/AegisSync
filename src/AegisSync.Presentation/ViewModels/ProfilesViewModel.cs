namespace AegisSync.Presentation;

// Phase 8 first cut: lists profile files via the master service's /profiles endpoint.
// Phase 8.1 adds an editor (`ProfileEditorViewModel`) for create / edit / save.
public partial class ProfilesViewModel : ObservableObject
{
    private readonly IOrchestratorControlClient _client;
    private readonly WizardTasksViewModel? _wizardTasks;

    public ObservableCollection<ProfileSummaryDto> Profiles { get; } = [];

    [ObservableProperty]
    private ProfileSummaryDto? _selectedProfile;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string? _statusMessage;

    public ProfileEditorViewModel Editor { get; }

    public ProfilesViewModel(
        IOrchestratorControlClient client,
        ProfileEditorViewModel editor,
        WizardTasksViewModel? wizardTasks = null)
    {
        _client = client;
        Editor = editor;
        _wizardTasks = wizardTasks;
    }

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            var list = await _client.ListProfilesAsync(ct);
            Profiles.Clear();
            foreach (var p in list) Profiles.Add(p);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedProfile))]
    public async Task LoadSelectedIntoEditorAsync(CancellationToken ct = default)
    {
        if (SelectedProfile is null) return;
        await Editor.LoadAsync(SelectedProfile.Name, ct);
    }

    [RelayCommand(CanExecute = nameof(HasSelectedProfile))]
    public async Task CopySelectedForNewJobAsync(CancellationToken ct = default)
    {
        if (SelectedProfile is null) return;

        ErrorMessage = null;
        try
        {
            var profile = await _client.GetProfileAsync(SelectedProfile.Name, ct);
            if (profile is null)
                return;

            var copyName = UniqueCopyName(SelectedProfile.Name);
            var copy = profile with
            {
                Id = string.IsNullOrWhiteSpace(profile.Id) ? copyName : profile.Id + "-copy",
                Name = profile.Name + " Copy"
            };
            await _client.SaveProfileAsync(new SaveProfileRequestDto(copyName, copy), ct);
            await RefreshAsync(ct);
            SelectedProfile = Profiles.FirstOrDefault(p => p.Name == copyName);
            if (SelectedProfile is not null)
                await Editor.LoadAsync(SelectedProfile.Name, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedProfile))]
    public async Task StartDeepVerificationAsync(CancellationToken ct = default)
    {
        if (SelectedProfile is null) return;

        ErrorMessage = null;
        StatusMessage = "Starting deep verification...";
        try
        {
            var task = await _client.StartDeepVerificationTaskAsync(
                new DeepVerificationRequestDto(SelectedProfile.Name),
                ct);
            StatusMessage = $"Deep verification queued: {task.TaskId}";

            if (_wizardTasks is not null)
                await _wizardTasks.RefreshAsync(ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            StatusMessage = null;
            ErrorMessage = ex.Message;
        }
    }

    public bool HasSelectedProfile => SelectedProfile is not null;

    partial void OnSelectedProfileChanged(ProfileSummaryDto? value)
    {
        LoadSelectedIntoEditorCommand.NotifyCanExecuteChanged();
        CopySelectedForNewJobCommand.NotifyCanExecuteChanged();
        StartDeepVerificationCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasSelectedProfile));
    }

    private string UniqueCopyName(string baseName)
    {
        var candidate = baseName + "-copy";
        var i = 2;
        while (Profiles.Any(p => string.Equals(p.Name, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{baseName}-copy-{i}";
            i++;
        }
        return candidate;
    }
}
