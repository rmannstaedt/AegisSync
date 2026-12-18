namespace AegisSync.Presentation;

// Minimal but functional profile editor.
// Talks to the orchestrator through IOrchestratorControlClient (/profiles surface). The actual
// JsonProfileRepository implementation is on the server; this VM only manipulates DTOs.
public partial class ProfileEditorViewModel : ObservableObject
{
    private readonly IOrchestratorControlClient _client;
    private readonly IFolderPicker? _folderPicker;
    private bool _generateIdentityOnSave;
    private string? _profileRevision;
    private IReadOnlyList<EndpointDefinitionDto> _endpoints = [];
    private long _generation;
    private long _editVersion;
    private bool _suppressDirtyTracking;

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

    [ObservableProperty]
    private bool _isDirty;

    public IReadOnlyList<EditorChoiceOption> SyncModeOptions { get; } =
    [
        new(nameof(SyncMode.OneWayLeftToRight), SyncDirectionLabels.MirrorLeftToRight),
        new(nameof(SyncMode.OneWayRightToLeft), SyncDirectionLabels.MirrorRightToLeft),
        new(nameof(SyncMode.TwoWay), SyncDirectionLabels.Synchronise)
    ];

    public ProfileEditorViewModel(IOrchestratorControlClient client, IFolderPicker? folderPicker = null)
    {
        _client = client;
        _folderPicker = folderPicker;
        FolderPairs.CollectionChanged += OnFolderPairsChanged;
    }

    [RelayCommand]
    public async Task LoadAsync(string name, CancellationToken ct = default) =>
        await LoadDraftAsync(name, null, copy: false, ct);

    public void LoadProfile(string storageName, ProfileDto profile, string? statusMessage = null)
    {
        _suppressDirtyTracking = true;
        try
        {
            _generateIdentityOnSave = false;
            ProfileName = storageName;
            _profileRevision = profile.Revision;
            _generation++;
            IsBusy = false;
            _endpoints = profile.Endpoints.ToArray();
            ProfileId = profile.Id;
            ProfileDisplayName = profile.Name;
            FolderPairs.Clear();
            foreach (var p in profile.FolderPairs)
                FolderPairs.Add(EditableFolderPair.From(p));
            SelectedPair = FolderPairs.FirstOrDefault();
            ErrorMessage = null;
            StatusMessage = statusMessage ?? $"Loaded {FolderPairs.Count} folder pair(s).";
            IsDirty = false;
        }
        finally
        {
            _suppressDirtyTracking = false;
        }

        NotifyCanSaveChanged();
    }

    public void Clear()
    {
        _suppressDirtyTracking = true;
        try
        {
            _generateIdentityOnSave = false;
            _generation++;
            IsBusy = false;
            _endpoints = [];
            _profileRevision = null;
            ProfileName = null;
            ProfileId = null;
            ProfileDisplayName = null;
            FolderPairs.Clear();
            SelectedPair = null;
            ErrorMessage = null;
            StatusMessage = null;
            IsDirty = false;
        }
        finally
        {
            _suppressDirtyTracking = false;
        }

        NotifyCanSaveChanged();
    }

    [RelayCommand]
    public void NewProfile()
    {
        _suppressDirtyTracking = true;
        try
        {
            _generateIdentityOnSave = true;
            _generation++;
            IsBusy = false;
            _endpoints = [];
            _profileRevision = null;
            ProfileName = null;
            ProfileId = null;
            ProfileDisplayName = null;
            FolderPairs.Clear();
            var pair = CreateDefaultPair();
            FolderPairs.Add(pair);
            SelectedPair = pair;
            ErrorMessage = null;
            StatusMessage = "New unsaved job.";
            IsDirty = true;
        }
        finally
        {
            _suppressDirtyTracking = false;
        }

        NotifyCanSaveChanged();
    }

    public Task<bool> LoadCopyAsync(string sourceName, CancellationToken ct = default) =>
        LoadDraftAsync(sourceName, null, copy: true, ct);

    internal async Task<bool> LoadDraftAsync(string sourceName, string? definitionId, bool copy, CancellationToken ct)
    {
        var generation = ++_generation;
        IsBusy = true;
        ErrorMessage = null;
        StatusMessage = null;
        try
        {
            var profile = await _client.GetProfileAsync(sourceName, ct);
            if (generation != _generation)
                return false;
            if (profile is null || definitionId is not null && definitionId != profile.Id)
            {
                ErrorMessage = $"Job definition '{sourceName}' was not found or was replaced. Refresh Jobs.";
                return false;
            }
            if (!copy)
            {
                LoadProfile(sourceName, profile);
                return true;
            }

            var copyName = await CreateUniqueCopyDisplayNameAsync(profile.Name, ct);
            if (generation != _generation)
                return false;
            _suppressDirtyTracking = true;
            try
            {
                _generateIdentityOnSave = true;
                ProfileName = null;
                ProfileId = null;
                _endpoints = profile.Endpoints.ToArray();
                _profileRevision = null;
                ProfileDisplayName = copyName;
                FolderPairs.Clear();
                foreach (var p in profile.FolderPairs)
                    FolderPairs.Add(EditableFolderPair.From(p));
                SelectedPair = FolderPairs.FirstOrDefault();
                StatusMessage = $"Copied '{profile.Name}'. Choose OK to save it as a new job.";
                IsDirty = true;
            }
            finally
            {
                _suppressDirtyTracking = false;
            }

            NotifyCanSaveChanged();
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            if (generation == _generation)
                ErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            if (generation == _generation)
                IsBusy = false;
        }
    }

    [RelayCommand]
    public void AddPair()
    {
        var pair = CreateDefaultPair();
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

    public bool MovePair(EditableFolderPair? pair, int targetIndex)
    {
        if (pair is null)
            return false;

        var currentIndex = FolderPairs.IndexOf(pair);
        if (currentIndex < 0)
            return false;

        var boundedTargetIndex = Math.Clamp(targetIndex, 0, FolderPairs.Count - 1);
        if (currentIndex == boundedTargetIndex)
            return false;

        FolderPairs.Move(currentIndex, boundedTargetIndex);
        SelectedPair = pair;
        NotifyCanSaveChanged();
        return true;
    }

    [RelayCommand(CanExecute = nameof(CanPickFoldersForSelectedPair))]
    public async Task PickLeftForSelectedAsync()
    {
        await PickFolderForPairAsync(SelectedPair, pickLeft: true);
    }

    [RelayCommand(CanExecute = nameof(CanPickFoldersForPair))]
    public async Task PickLeftForPairAsync(EditableFolderPair? pair)
    {
        await PickFolderForPairAsync(pair, pickLeft: true);
    }

    [RelayCommand(CanExecute = nameof(CanPickFoldersForSelectedPair))]
    public async Task PickRightForSelectedAsync()
    {
        await PickFolderForPairAsync(SelectedPair, pickLeft: false);
    }

    [RelayCommand(CanExecute = nameof(CanPickFoldersForPair))]
    public async Task PickRightForPairAsync(EditableFolderPair? pair)
    {
        await PickFolderForPairAsync(pair, pickLeft: false);
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    public async Task SaveAsync(CancellationToken ct = default)
    {
        var displayName = CleanJobName(ProfileDisplayName);
        if (displayName is null || IsBusy) return;
        var generation = _generation;
        IsBusy = true;
        ErrorMessage = null;
        StatusMessage = null;
        try
        {
            ProfileDisplayName = displayName;
            var version = _editVersion;
            var pairs = FolderPairs.Select(p => p.ToDto()).ToArray();
            var profileName = await ResolveProfileNameForSaveAsync(displayName, ct);
            if (profileName is null || generation != _generation) return;
            var profileId = string.IsNullOrWhiteSpace(ProfileId) ? profileName : ProfileId.Trim();

            var dto = new ProfileDto(
                SchemaVersion: "1",
                Id: profileId,
                Name: displayName,
                FolderPairs: pairs,
                Endpoints: _endpoints);
            var expectedRevision = ProfileName is null ? null : _profileRevision;
            var saved = await _client.SaveProfileAsync(new SaveProfileRequestDto(profileName, dto, expectedRevision), ct);
            if (generation != _generation)
                return;
            if (saved.Name != profileName || string.IsNullOrWhiteSpace(saved.Revision) ||
                expectedRevision is not null && saved.DefinitionId is not null && saved.DefinitionId != profileId)
                throw new InvalidOperationException("The saved definition does not match this draft. Reload before continuing.");

            // Keep the new revision even when the user made another edit in flight.
            _suppressDirtyTracking = true;
            try
            {
                ProfileName = profileName;
                _profileRevision = saved.Revision;
                ProfileId = saved.DefinitionId ?? profileId;
                _generateIdentityOnSave = false;
            }
            finally { _suppressDirtyTracking = false; }
            IsDirty = _editVersion != version;
            if (IsDirty)
            {
                StatusMessage = "The submitted changes were saved. Later edits are still unsaved.";
                return;
            }
            StatusMessage = $"Saved job definition '{displayName}'.";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            if (generation == _generation)
                ErrorMessage = $"Save failed: {ex.Message}";
        }
        finally
        {
            if (generation == _generation)
                IsBusy = false;
        }
    }

    public bool HasSelectedPair => SelectedPair is not null;
    public bool CanPickFoldersForSelectedPair => !IsBusy && SelectedPair is not null && _folderPicker is not null;
    public bool CanPickFoldersForPair(EditableFolderPair? pair) => !IsBusy && pair is not null && _folderPicker is not null;
    public bool CanSaveChanges => CanSave && IsDirty;
    public bool CanSave => !IsBusy
        && !string.IsNullOrWhiteSpace(ProfileDisplayName)
        && (_generateIdentityOnSave || !string.IsNullOrWhiteSpace(ProfileName))
        && FolderPairs.Count > 0
        && FolderPairs.All(p => !string.IsNullOrWhiteSpace(p.LeftPath) && !string.IsNullOrWhiteSpace(p.RightPath));
    public string? SaveRequirementMessage
    {
        get
        {
            if (CanSave)
                return null;

            if (IsBusy)
                return "Wait for the current operation to finish.";

            if (string.IsNullOrWhiteSpace(ProfileDisplayName))
                return "Enter a job name to enable OK.";

            if (!_generateIdentityOnSave && string.IsNullOrWhiteSpace(ProfileName))
                return "Load or create a job definition before saving.";

            if (FolderPairs.Count == 0)
                return "Add at least one folder pair.";

            return FolderPairs.Any(p =>
                string.IsNullOrWhiteSpace(p.LeftPath) ||
                string.IsNullOrWhiteSpace(p.RightPath))
                ? "Complete the left and right paths for every folder pair."
                : null;
        }
    }

    public bool HasSaveRequirementMessage => !string.IsNullOrWhiteSpace(SaveRequirementMessage);

    partial void OnSelectedPairChanged(EditableFolderPair? value)
    {
        RemoveSelectedPairCommand.NotifyCanExecuteChanged();
        PickLeftForSelectedCommand.NotifyCanExecuteChanged();
        PickRightForSelectedCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasSelectedPair));
        OnPropertyChanged(nameof(CanPickFoldersForSelectedPair));
    }

    partial void OnIsBusyChanged(bool value) => NotifyCanSaveChanged();
    partial void OnIsDirtyChanged(bool value) => NotifyCanSaveChanged();
    partial void OnProfileNameChanged(string? value)
    {
        MarkDirty();
        NotifyCanSaveChanged();
    }

    partial void OnProfileIdChanged(string? value)
    {
        MarkDirty();
        NotifyCanSaveChanged();
    }

    partial void OnProfileDisplayNameChanged(string? value)
    {
        MarkDirty();
        NotifyCanSaveChanged();
    }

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
        MarkDirty();
        NotifyCanSaveChanged();
    }

    private void OnEditablePairPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is EditableFolderPair pair && !FolderPairs.Contains(pair))
            return;
        MarkDirty();
        NotifyCanSaveChanged();
    }

    private async Task PickFolderForPairAsync(EditableFolderPair? pair, bool pickLeft)
    {
        if (pair is null || _folderPicker is null || IsBusy)
            return;
        var generation = _generation;

        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var title = pickLeft ? "Pick LEFT path for pair" : "Pick RIGHT path for pair";
            var initialPath = pickLeft ? pair.LeftPath : pair.RightPath;
            var picked = await _folderPicker.PickFolderAsync(title, initialPath);
            if (picked is null || generation != _generation || !FolderPairs.Contains(pair))
                return;

            if (pickLeft)
                pair.LeftPath = picked;
            else
                pair.RightPath = picked;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            if (generation == _generation)
                ErrorMessage = $"Folder pick failed: {ex.Message}";
        }
        finally
        {
            if (generation == _generation)
                IsBusy = false;
        }
    }

    private void MarkDirty()
    {
        if (!_suppressDirtyTracking)
        {
            _editVersion++;
            IsDirty = true;
        }
    }

    private EditableFolderPair CreateDefaultPair()
    {
        var nextNumber = FolderPairs.Count + 1;
        return new EditableFolderPair
        {
            Id = $"pair-{nextNumber}",
            DisplayName = $"Pair {nextNumber}",
            IsEnabled = true,
            SyncMode = "OneWayLeftToRight",
            VerificationMode = "ModifiedAndNewFilesOnly",
            ConflictPolicy = "LeaveUnresolved"
        };
    }

    private void NotifyCanSaveChanged()
    {
        SaveCommand.NotifyCanExecuteChanged();
        PickLeftForSelectedCommand.NotifyCanExecuteChanged();
        PickRightForSelectedCommand.NotifyCanExecuteChanged();
        PickLeftForPairCommand.NotifyCanExecuteChanged();
        PickRightForPairCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanSaveChanges));
        OnPropertyChanged(nameof(SaveRequirementMessage));
        OnPropertyChanged(nameof(HasSaveRequirementMessage));
        OnPropertyChanged(nameof(CanPickFoldersForSelectedPair));
    }

    private async Task<string?> ResolveProfileNameForSaveAsync(string displayName, CancellationToken ct)
    {
        if (!_generateIdentityOnSave && !string.IsNullOrWhiteSpace(ProfileName))
            return ProfileName.Trim();

        var baseName = CreateJobDefinitionStorageName(displayName);
        var profiles = await _client.ListProfilesAsync(ct);
        var used = profiles
            .Select(p => p.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidate = baseName;
        var i = 2;
        while (used.Contains(candidate))
        {
            candidate = $"{baseName}-{i}";
            i++;
        }

        return candidate;
    }

    private async Task<string> CreateUniqueCopyDisplayNameAsync(string sourceDisplayName, CancellationToken ct)
    {
        var baseName = string.IsNullOrWhiteSpace(sourceDisplayName)
            ? "New job"
            : sourceDisplayName.Trim();
        var profiles = await _client.ListProfilesAsync(ct);
        var used = profiles
            .Select(p => p.DisplayName)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToHashSet(StringComparer.CurrentCultureIgnoreCase);

        var candidate = $"{baseName} copy";
        var i = 2;
        while (used.Contains(candidate))
        {
            candidate = $"{baseName} copy {i}";
            i++;
        }

        return candidate;
    }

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

}

// Pairs a stored value with its friendly label in the job editor.
public sealed record EditorChoiceOption(string Value, string Label);

// Holds WPF editor values before translating them into a saved folder pair.
public partial class EditableFolderPair : ObservableObject
{
    [ObservableProperty] private string _id = "";
    [ObservableProperty] private string _displayName = "";
    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private string _leftPath = "";
    [ObservableProperty] private string _rightPath = "";
    [ObservableProperty] private string? _leftEndpointId;
    [ObservableProperty] private string? _rightEndpointId;
    [ObservableProperty]
    private string _syncMode = "OneWayLeftToRight";
    // Keep the profile contract for other clients. The desktop selects comparison per run.
    [ObservableProperty] private string _compareMode = "Fast";
    [ObservableProperty] private string _verificationMode = "ModifiedAndNewFilesOnly";
    [ObservableProperty] private string _conflictPolicy = "LeaveUnresolved";

    private bool IsTwoWay => string.Equals(SyncMode, nameof(Domain.SyncMode.TwoWay), StringComparison.OrdinalIgnoreCase);

    public static EditableFolderPair From(FolderPairDto dto) => new()
    {
        Id = dto.Id,
        DisplayName = dto.DisplayName,
        IsEnabled = true,
        LeftPath = dto.LeftPath,
        RightPath = dto.RightPath,
        LeftEndpointId = dto.LeftEndpointId,
        RightEndpointId = dto.RightEndpointId,
        SyncMode = dto.SyncMode,
        CompareMode = dto.CompareMode,
        VerificationMode = dto.VerificationMode,
        ConflictPolicy = dto.ConflictPolicy
    };

    public FolderPairDto ToDto() => new(
        Id, DisplayName, true,
        LeftPath, RightPath,
        LeftEndpointId, RightEndpointId,
        SyncMode, CompareMode, VerificationMode,
        IsTwoWay ? nameof(Domain.DeletePolicy.Ignore) : nameof(Domain.DeletePolicy.Delete), ConflictPolicy);
}
