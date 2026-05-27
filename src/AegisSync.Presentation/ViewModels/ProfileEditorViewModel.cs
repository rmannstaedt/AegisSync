namespace AegisSync.Presentation;

// Phase 8.1: minimal but functional profile editor.
// Talks to the master service through IMasterControlClient (/profiles surface). The actual
// JsonProfileRepository implementation is on the server; this VM only manipulates DTOs.
public partial class ProfileEditorViewModel : ObservableObject
{
    private readonly IMasterControlClient _client;
    private readonly IFolderPicker? _folderPicker;

    [ObservableProperty]
    private string? _profileName;

    [ObservableProperty]
    private string? _profileId;

    [ObservableProperty]
    private string? _profileDisplayName;

    public ObservableCollection<EditableFolderPair> FolderPairs { get; } = [];

    [ObservableProperty]
    private EditableFolderPair? _selectedPair;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    public ProfileEditorViewModel(IMasterControlClient client, IFolderPicker? folderPicker = null)
    {
        _client = client;
        _folderPicker = folderPicker;
        FolderPairs.CollectionChanged += OnFolderPairsChanged;
    }

    [RelayCommand]
    public async Task LoadAsync(string name, CancellationToken ct = default)
    {
        IsBusy = true;
        ErrorMessage = null;
        StatusMessage = null;
        try
        {
            var profile = await _client.GetProfileAsync(name, ct);
            if (profile is null)
            {
                ErrorMessage = $"Job definition '{name}' not found.";
                return;
            }
            ProfileName = name;
            ProfileId = profile.Id;
            ProfileDisplayName = profile.Name;
            FolderPairs.Clear();
            foreach (var p in profile.FolderPairs)
                FolderPairs.Add(EditableFolderPair.From(p));
            StatusMessage = $"Loaded {FolderPairs.Count} folder pair(s).";
            NotifyCanSaveChanged();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void NewProfile()
    {
        ProfileName = "new-profile";
        ProfileId = "new";
        ProfileDisplayName = "New job";
        FolderPairs.Clear();
        StatusMessage = "New unsaved job definition.";
        NotifyCanSaveChanged();
    }

    [RelayCommand]
    public void AddPair()
    {
        var nextId = $"pair-{FolderPairs.Count + 1}";
        var pair = new EditableFolderPair
        {
            Id = nextId,
            DisplayName = $"Pair {FolderPairs.Count + 1}",
            IsEnabled = true,
            SyncMode = "OneWayLeftToRight",
            CompareMode = "Checksum",
            VerificationMode = "ModifiedAndNewFilesOnly",
            DeletePolicy = "ReportOnly",
            ConflictPolicy = "LeaveUnresolved"
        };
        FolderPairs.Add(pair);
        SelectedPair = pair;
        NotifyCanSaveChanged();
    }

    [RelayCommand(CanExecute = nameof(HasSelectedPair))]
    public void RemoveSelectedPair()
    {
        if (SelectedPair is null) return;
        FolderPairs.Remove(SelectedPair);
        SelectedPair = null;
        NotifyCanSaveChanged();
    }

    [RelayCommand(CanExecute = nameof(CanPickFoldersForSelectedPair))]
    public async Task PickLeftForSelectedAsync()
    {
        if (SelectedPair is null || _folderPicker is null) return;
        var picked = await _folderPicker.PickFolderAsync("Pick LEFT path for pair", SelectedPair.LeftPath);
        if (picked is not null) SelectedPair.LeftPath = picked;
    }

    [RelayCommand(CanExecute = nameof(CanPickFoldersForSelectedPair))]
    public async Task PickRightForSelectedAsync()
    {
        if (SelectedPair is null || _folderPicker is null) return;
        var picked = await _folderPicker.PickFolderAsync("Pick RIGHT path for pair", SelectedPair.RightPath);
        if (picked is not null) SelectedPair.RightPath = picked;
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    public async Task SaveAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ProfileName)) return;
        IsBusy = true;
        ErrorMessage = null;
        StatusMessage = null;
        try
        {
            var dto = new ProfileDto(
                SchemaVersion: "1",
                Id: ProfileId ?? "default",
                Name: ProfileDisplayName ?? ProfileName,
                FolderPairs: FolderPairs.Select(p => p.ToDto()).ToArray(),
                Endpoints: []);
            await _client.SaveProfileAsync(new SaveProfileRequestDto(ProfileName, dto), ct);
            StatusMessage = $"Saved job definition '{ProfileName}'.";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Save failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public bool HasSelectedPair => SelectedPair is not null;
    public bool CanPickFoldersForSelectedPair => SelectedPair is not null && _folderPicker is not null;
    public bool CanSave => !IsBusy
        && !string.IsNullOrWhiteSpace(ProfileName)
        && !string.IsNullOrWhiteSpace(ProfileId)
        && FolderPairs.All(p => !string.IsNullOrWhiteSpace(p.LeftPath) && !string.IsNullOrWhiteSpace(p.RightPath));

    partial void OnSelectedPairChanged(EditableFolderPair? value)
    {
        RemoveSelectedPairCommand.NotifyCanExecuteChanged();
        PickLeftForSelectedCommand.NotifyCanExecuteChanged();
        PickRightForSelectedCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasSelectedPair));
        OnPropertyChanged(nameof(CanPickFoldersForSelectedPair));
    }

    partial void OnIsBusyChanged(bool value) => SaveCommand.NotifyCanExecuteChanged();
    partial void OnProfileNameChanged(string? value) => SaveCommand.NotifyCanExecuteChanged();
    partial void OnProfileIdChanged(string? value) => NotifyCanSaveChanged();
    partial void OnProfileDisplayNameChanged(string? value) => NotifyCanSaveChanged();

    private void OnFolderPairsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (EditableFolderPair pair in e.OldItems)
                pair.PropertyChanged -= OnEditablePairPropertyChanged;
        }
        if (e.NewItems is not null)
        {
            foreach (EditableFolderPair pair in e.NewItems)
                pair.PropertyChanged += OnEditablePairPropertyChanged;
        }
        NotifyCanSaveChanged();
    }

    private void OnEditablePairPropertyChanged(object? sender, PropertyChangedEventArgs e) => NotifyCanSaveChanged();

    private void NotifyCanSaveChanged()
    {
        SaveCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSave));
    }
}

public partial class EditableFolderPair : ObservableObject
{
    [ObservableProperty] private string _id = "";
    [ObservableProperty] private string _displayName = "";
    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private string _leftPath = "";
    [ObservableProperty] private string _rightPath = "";
    [ObservableProperty] private string? _leftEndpointId;
    [ObservableProperty] private string? _rightEndpointId;
    [ObservableProperty] private string _syncMode = "OneWayLeftToRight";
    [ObservableProperty] private string _compareMode = "Checksum";
    [ObservableProperty] private string _verificationMode = "ModifiedAndNewFilesOnly";
    [ObservableProperty] private string _deletePolicy = "ReportOnly";
    [ObservableProperty] private string _conflictPolicy = "LeaveUnresolved";

    public static EditableFolderPair From(FolderPairDto dto) => new()
    {
        Id = dto.Id,
        DisplayName = dto.DisplayName,
        IsEnabled = dto.IsEnabled,
        LeftPath = dto.LeftPath,
        RightPath = dto.RightPath,
        LeftEndpointId = dto.LeftEndpointId,
        RightEndpointId = dto.RightEndpointId,
        SyncMode = dto.SyncMode,
        CompareMode = dto.CompareMode,
        VerificationMode = dto.VerificationMode,
        DeletePolicy = dto.DeletePolicy,
        ConflictPolicy = dto.ConflictPolicy
    };

    public FolderPairDto ToDto() => new(
        Id, DisplayName, IsEnabled,
        LeftPath, RightPath,
        LeftEndpointId, RightEndpointId,
        SyncMode, CompareMode, VerificationMode,
        DeletePolicy, ConflictPolicy);
}
