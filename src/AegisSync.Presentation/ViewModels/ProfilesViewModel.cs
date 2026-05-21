namespace AegisSync.Presentation;

// Phase 8 first cut: lists profile files via the master service's /profiles endpoint.
// Phase 8.1 adds an editor (`ProfileEditorViewModel`) for create / edit / save.
public partial class ProfilesViewModel : ObservableObject
{
    private readonly IMasterControlClient _client;

    public ObservableCollection<ProfileSummaryDto> Profiles { get; } = [];

    [ObservableProperty]
    private ProfileSummaryDto? _selectedProfile;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _errorMessage;

    public ProfileEditorViewModel Editor { get; }

    public ProfilesViewModel(IMasterControlClient client, ProfileEditorViewModel editor)
    {
        _client = client;
        Editor = editor;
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

    public bool HasSelectedProfile => SelectedProfile is not null;

    partial void OnSelectedProfileChanged(ProfileSummaryDto? value)
    {
        LoadSelectedIntoEditorCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasSelectedProfile));
    }
}
