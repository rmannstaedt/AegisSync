namespace AegisSync.Presentation;

// Profiles page (UIConcept §7.2). Lists profile files in a folder and lets the user pick one;
// editing-in-detail lands as a separate editor view. For Phase 8 first cut we surface
// "open / pick" via paths; full profile editor is a stub.
public partial class ProfilesViewModel : ObservableObject
{
    private readonly IProfileRepository _repository;

    public ObservableCollection<ProfileRowViewModel> Profiles { get; } = [];

    [ObservableProperty]
    private ProfileRowViewModel? _selectedProfile;

    [ObservableProperty]
    private string? _errorMessage;

    public ProfilesViewModel(IProfileRepository repository) => _repository = repository;

    // Loads from a folder of *.profile.json files; for Phase 8 first cut the folder is supplied
    // by the host (composition root). The view passes the listing in via this method.
    public async Task LoadFromFilesAsync(IReadOnlyList<string> profilePaths, CancellationToken ct = default)
    {
        Profiles.Clear();
        ErrorMessage = null;
        foreach (var path in profilePaths)
        {
            try
            {
                var profile = await _repository.ReadAsync(path, ct);
                Profiles.Add(new ProfileRowViewModel(profile, path));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                ErrorMessage = $"Could not read {path}: {ex.Message}";
            }
        }
    }
}

public sealed class ProfileRowViewModel
{
    public ProfileRowViewModel(SyncProfile profile, string path)
    {
        Profile = profile;
        Path = path;
    }

    public SyncProfile Profile { get; }
    public string Path { get; }
    public string Name => Profile.Name;
    public int FolderPairCount => Profile.FolderPairs.Count;
}
