namespace AegisSync.Application;

// Rebuilds the reviewable effects from immutable inventories and explicit operator choices.
internal sealed class TwoWayPlanner(TwoWaySnapshot captured, TwoWaySnapshot? baseline)
{
    private readonly TwoWaySnapshotMetadata _metadata = captured.Metadata;
    private readonly HashSet<RelativeFilePath>? _incompleteHistory =
        captured.IncompleteHistoryPaths?.Select(RelativeFilePath.Parse).ToHashSet();
    private readonly bool _startingChecksumHistory =
        captured.Metadata.CompareMode == CompareMode.Checksum && baseline?.Metadata.CompareMode == CompareMode.Fast;
    private readonly TwoWayInventory _left = new(captured.Left);
    private readonly TwoWayInventory _right = new(captured.Right);
    private readonly TwoWayInventory? _previousLeft = baseline is null ? null : new(baseline.Left);
    private readonly TwoWayInventory? _previousRight = baseline is null ? null : new(baseline.Right);
    private readonly Dictionary<RelativeFilePath, OneWayCopyProof>? _priorOneWayCopies =
        captured.PriorOneWayCopies?.ToDictionary(proof => RelativeFilePath.Parse(proof.Path));
    private readonly TwoWayComparison _comparison = new(captured.Metadata);

    public TwoWayResolution[] ReuseChoices(SyncPlan previous, SyncPlan current)
    {
        var oldRows = previous.Actions.ToDictionary(row => RowKey(row));
        var reusable = new Dictionary<(RelativeFilePath Path, bool IsDirectory), TwoWayResolution>();
        var previousChoices = previous.TwoWayReview!.Resolutions.ToDictionary(
            item => (item.Path.ToUpperInvariant(), item.IsFolder));
        var displayedFolders = new HashSet<RelativeFilePath>();
        var foldersWithNewDecisions = new HashSet<RelativeFilePath>();
        foreach (var row in current.Actions)
        {
            var key = RowKey(row);
            AddFolderScope(key, displayedFolders);
            if (oldRows.TryGetValue(key, out var old) && ReusableChoice(old, row, key) is { } choice)
            {
                reusable.Add(key, choice);
            }
            else
            {
                AddFolderScope(key, foldersWithNewDecisions);
            }
        }

        if (_metadata.Defaults is not null)
        {
            // Keep omits standalone directory rows by default. An explicit folder choice can
            // make one visible, so check the observed directory before dropping that choice.
            var displayed = current.Actions.Where(row => row.TwoWayReview?.IsDirectory == true)
                .Select(row => row.RelativePath).ToHashSet();
            foreach (var path in _left.Directories.Union(_right.Directories).Where(path =>
                         !displayed.Contains(path) && (_left.Directories.Contains(path) != _right.Directories.Contains(path))))
            {
                var key = (path, true);
                if (oldRows.TryGetValue(key, out var old) && ReusableChoice(old, old, key) is { } choice)
                {
                    AddFolderScope(key, displayedFolders);
                    reusable.Add(key, choice);
                }
                else
                {
                    AddFolderScope(key, foldersWithNewDecisions);
                }
            }
        }

        // A prior folder choice applies only to its previously reviewed scope. When fresh rows
        // need attention, preserve compatible individual choices without extending the folder rule.
        foreach (var choice in previous.TwoWayReview!.Resolutions.Where(choice => choice.IsFolder))
        {
            var path = choice.Path == "." ? RelativeFilePath.ConfiguredRoot : RelativeFilePath.Parse(choice.Path);
            if (displayedFolders.Contains(path) && !foldersWithNewDecisions.Contains(path))
                reusable.TryAdd((path, true), choice);
        }

        return reusable.Where(row => !row.Key.IsDirectory || !foldersWithNewDecisions.Contains(row.Key.Path))
            .OrderBy(row => row.Key.Path).ThenBy(row => row.Key.IsDirectory)
            .Select(row => row.Value)
            .ToArray();

        TwoWayResolution? ReusableChoice(SyncAction old, SyncAction row, (RelativeFilePath Path, bool IsDirectory) key)
        {
            if (old.TwoWayReview?.Choice is not { } choice)
                return null;
            var retained = previousChoices.GetValueOrDefault((key.Path.Value.ToUpperInvariant(), key.IsDirectory))?.RetainedChoice;
            return HasSameEffect(old, row, retained ?? choice) ? new(key.Path.Value, key.IsDirectory, choice, retained) : null;
        }
    }

    public static TwoWayResolution[] KeepVisibleChoices(SyncPlan plan, IReadOnlyList<TwoWayResolution> choices)
    {
        var files = new HashSet<RelativeFilePath>();
        var folders = new HashSet<RelativeFilePath>();
        foreach (var row in plan.Actions)
        {
            var key = RowKey(row);
            if (!key.IsDirectory)
                files.Add(key.Path);
            AddFolderScope(key, folders);
        }
        return choices.Where(choice => choice.IsFolder && choice.Path == "." ? folders.Contains(RelativeFilePath.ConfiguredRoot) :
            (choice.IsFolder ? folders : files).Contains(RelativeFilePath.Parse(choice.Path))).ToArray();
    }

    private bool HasSameEffect(SyncAction previous, SyncAction current, TwoWayChoice choice)
    {
        if (choice is TwoWayChoice.TwoWay or TwoWayChoice.Skip)
            return true;

        var path = current.RelativePath;
        if (RowKey(current).IsDirectory)
        {
            var existing = _left.Directories.Contains(path) ? EndpointSide.Left : EndpointSide.Right;
            var direction = Direction(choice) ?? existing;
            return direction == previous.TwoWayReview!.SourceSide &&
                previous.Type == (direction == existing ? SyncActionType.CreateDirectory : SyncActionType.RemoveEmptyDirectory);
        }

        var left = _left.Files.GetValueOrDefault(path);
        var right = _right.Files.GetValueOrDefault(path);
        var source = ResolveFileDirection(choice, left, right);
        var from = source == EndpointSide.Right ? right : left;
        var to = source == EndpointSide.Right ? left : right;
        var effect = FileActionType(source, from, to);
        return source == previous.TwoWayReview!.SourceSide &&
            (effect == previous.Type ||
             effect is SyncActionType.CopyNew or SyncActionType.CopyOverwrite &&
             previous.Type is SyncActionType.CopyNew or SyncActionType.CopyOverwrite);
    }

    private static (RelativeFilePath Path, bool IsDirectory) RowKey(SyncAction row) =>
        (row.RelativePath, row.TwoWayReview?.IsDirectory == true);

    private static void AddFolderScope((RelativeFilePath Path, bool IsDirectory) row, HashSet<RelativeFilePath> folders)
    {
        if (row.IsDirectory)
            folders.Add(row.Path);
        KeepParents(row.Path, folders);
    }

    public SyncPlan Generate(IReadOnlyList<TwoWayResolution> resolutions)
    {
        TwoWayInventory.CheckCompatible(_left, _right);
        var files = _left.Files.Keys.Union(_right.Files.Keys).Order().ToArray();
        var directories = _left.Directories.Union(_right.Directories).Order().ToArray();
        var choices = ReadChoices(resolutions, files, directories);
        var actions = new List<SyncAction>();
        var keep = new HashSet<RelativeFilePath>();
        var leftNeeds = new HashSet<RelativeFilePath>();
        var rightNeeds = new HashSet<RelativeFilePath>();

        foreach (var path in files)
        {
            var left = _left.Files.GetValueOrDefault(path);
            var right = _right.Files.GetValueOrDefault(path);
            if (_comparison.Matches(left, right))
            {
                KeepParents(path, keep);
                continue;
            }

            var resolution = Classify(path, left, right);
            var selection = ChoiceFor(path, isFolder: false, choices);
            var skipped = selection?.Choice == TwoWayChoice.Skip;
            var direction = skipped ? selection!.RetainedChoice : selection?.Choice;
            var useDefault = _metadata.Defaults is not null && direction is null && !_metadata.RequiresFreshChoices &&
                _incompleteHistory?.Contains(path) != true;
            var source = direction is null or TwoWayChoice.TwoWay
                ? resolution.AutomaticSource
                : ResolveFileDirection(direction, left, right);
            if (useDefault)
                source = _metadata.Defaults!.Mode.SourceSide();
            var tie = direction == TwoWayChoice.KeepLastModified && source is null;
            var action = FileAction(path, left, right, resolution, source, selection?.Choice, tie);
            if (useDefault && action.Type == SyncActionType.Delete && !DefaultCanRemove())
            {
                action = action with
                {
                    Type = SyncActionType.Skip,
                    Approval = PlanActionApproval.Ignore,
                    Message = "This review has no approved removal for the file."
                };
            }
            if (skipped)
                action = action with { Approval = PlanActionApproval.Ignore };
            actions.Add(action);
            if (action.Type != SyncActionType.Delete || action.Approval == PlanActionApproval.Ignore)
                KeepParents(path, keep);
            if (PlanExecutionAdmission.IsApprovedWrite(action) &&
                action.Type is SyncActionType.CopyNew or SyncActionType.CopyOverwrite)
                KeepParents(path, source == EndpointSide.Left ? rightNeeds : leftNeeds);
        }

        // A retained child always wins over a removal of one of its parent directories.
        foreach (var path in directories.OrderByDescending(path => path.Value.Count(ch => ch == '/'))
                     .ThenBy(path => path == RelativeFilePath.ConfiguredRoot).ThenBy(path => path))
        {
            var left = _left.Directories.Contains(path);
            var right = _right.Directories.Contains(path);
            if (left == right)
                continue;

            var existing = left ? EndpointSide.Left : EndpointSide.Right;
            var selection = ChoiceFor(path, isFolder: true, choices);
            var skipped = selection?.Choice == TwoWayChoice.Skip;
            var direction = skipped ? selection!.RetainedChoice : selection?.Choice;
            var defaultSource = DefaultDirectorySource(path, existing);
            var needed = (left ? rightNeeds : leftNeeds).Contains(path);
            var useDefault = _metadata.Defaults is not null && direction is null && !_metadata.RequiresFreshChoices;
            if (useDefault)
            {
                if (_metadata.Defaults!.DeletePolicy != DeletePolicy.Delete && !needed)
                    continue;
                defaultSource = _metadata.Defaults.Mode.SourceSide();
                if (!needed && defaultSource != existing && !DefaultCanRemove())
                    continue;
            }
            var source = Direction(direction) ?? (direction == TwoWayChoice.KeepLastModified ? existing : defaultSource);
            if (needed)
                source = existing;
            if (keep.Contains(path))
            {
                if (useDefault && !needed && source != existing)
                {
                    KeepParents(path, keep);
                    continue;
                }
                // A retained child rules out removal. Only an approved child or an
                // explicit choice can require creation after disputed settlement.
                source = _metadata.RequiresFreshChoices && source != existing ? null : existing;
            }

            var creates = source == existing;
            skipped &= !needed;
            if (creates && !skipped && _metadata.RequiresFreshChoices)
                KeepParents(path, left ? rightNeeds : leftNeeds);
            if (creates || source is null || skipped)
                KeepParents(path, keep);
            actions.Add(new SyncAction
            {
                ActionId = Id(path, isFolder: true),
                RelativePath = path,
                Type = source is null ? SyncActionType.Conflict :
                    creates ? SyncActionType.CreateDirectory : SyncActionType.RemoveEmptyDirectory,
                Reason = existing.Opposite().MissingReason(),
                Approval = skipped ? PlanActionApproval.Ignore : PlanActionApproval.Process,
                Message = source is null && _metadata.RequiresFreshChoices ?
                    "The previous settlement could not be verified. Choose how to resolve this folder." :
                    source is null ? "This folder was added inside a tree deleted on the other side. Choose a direction." :
                    creates ? "The receiving side needs this folder." : "Remove this folder after its approved contents are settled.",
                TwoWayReview = new(source, source is null, true, selection?.Choice, $"directory:{existing}:{defaultSource}")
            });
        }

        var binding = _metadata.Binding;
        return new SyncPlan
        {
            SchemaVersion = SyncPlan.TwoWaySchemaVersion,
            RunIdCandidate = _metadata.Id,
            LeftRoot = binding.LeftPath,
            RightRoot = binding.RightPath,
            EndpointPathRevision = binding.EndpointPathRevision.Length == 0 ? null : binding.EndpointPathRevision,
            JobDefinitionId = binding.JobDefinitionId,
            ReviewedFolderPairId = binding.FolderPairId,
            CompareMode = _metadata.CompareMode,
            SyncMode = SyncMode.TwoWay,
            ReviewedDeletePolicy = _metadata.Defaults?.DeletePolicy,
            MetadataOnlyRemovals = _metadata.SelectiveComparison && actions.Any(action => action.Type == SyncActionType.Delete),
            GeneratedAt = _metadata.CapturedAt,
            TwoWayReview = new(_metadata.Id, _metadata.PreviousGeneration, baseline is null || _startingChecksumHistory, RootRevision(), resolutions),
            Actions = actions.OrderBy(action => action.RelativePath).ToArray()
        };
    }

    // A direction override can recover a missing root without mirroring its absence to other rows.
    private bool DefaultCanRemove() =>
        _metadata.Defaults is { DeletePolicy: DeletePolicy.Delete } defaults &&
        (defaults.Mode.SourceSide() == EndpointSide.Left ? _left : _right).Root.Present;

    private FileResolution Classify(RelativeFilePath path, ManifestFileEntry? left, ManifestFileEntry? right)
    {
        if (_metadata.RequiresFreshChoices)
            return new(null, "The previous settlement could not be verified. Choose how to resolve this difference.");
        if (_incompleteHistory?.Contains(path) == true)
            return new(null, "The copy history is incomplete. Choose how to resolve this difference.");
        if (_priorOneWayCopies?.GetValueOrDefault(path) is { } prior &&
            ClassifyPriorCopy(left, right, prior) is { } known)
            return known;

        // A Fast baseline cannot explain a newly discovered content mismatch. It still records
        // the size and time needed to classify a missing or differently sized counterpart.
        if (_previousLeft is null || _previousRight is null ||
            (_startingChecksumHistory && left is not null && left.SizeBytes == right?.SizeBytes))
        {
            return new(null, left is null ? "Initial comparison found this file on the right only." :
                right is null ? "Initial comparison found this file on the left only." :
                left.SizeBytes != right.SizeBytes ? "Initial comparison found different file sizes." :
                _metadata.CompareMode == CompareMode.Fast ? "Initial comparison found different modification times." :
                "Initial comparison found different file contents.");
        }
        var oldLeft = _previousLeft.Files.GetValueOrDefault(path);
        var oldRight = _previousRight.Files.GetValueOrDefault(path);
        var historicalMode = _comparison.HistoryMode(left, right);
        var leftChanged = !TwoWayInventory.Matches(left, oldLeft, historicalMode);
        var rightChanged = !TwoWayInventory.Matches(right, oldRight, historicalMode);
        if ((left is null && oldRight is null && LostParent(path, _left, _previousLeft)) ||
            (right is null && oldLeft is null && LostParent(path, _right, _previousRight)))
            return new(null, "A new file is inside a tree deleted on the other side.");
        if (leftChanged != rightChanged)
        {
            var source = leftChanged ? EndpointSide.Left : EndpointSide.Right;
            var deleted = leftChanged ? left is null : right is null;
            return new(source, deleted
                ? $"The {source.ToString().ToLowerInvariant()} side deleted this file. Copy it back to keep it."
                : $"Only the {source.ToString().ToLowerInvariant()} side changed since the verified baseline.");
        }

        if (!leftChanged)
            return new(null, "The recorded versions differ under the active comparison mode. Choose a direction.");
        return new(null, left is null || right is null
            ? "One side removed the file while the other side edited it."
            : "Both sides changed this file since the verified baseline.");
    }

    private FileResolution? ClassifyPriorCopy(ManifestFileEntry? left, ManifestFileEntry? right, OneWayCopyProof prior)
    {
        if (!_comparison.CanUsePriorCopy(left, right, prior))
            return null;
        if (left is null || right is null)
        {
            if (!prior.SameFolders || (left ?? right) is not { } surviving)
                return null;
            if (!_comparison.MatchesPriorCopy(surviving, prior))
                return new(null, "One side removed the file while the other side edited it since the verified one-way copy.", prior);
            var missing = left is null ? EndpointSide.Left : EndpointSide.Right;
            return new(missing, $"The {missing.ToString().ToLowerInvariant()} side deleted this file since the verified one-way copy. Copy it back to keep it.", prior);
        }

        var leftMatches = _comparison.MatchesPriorCopy(left, prior);
        var rightMatches = _comparison.MatchesPriorCopy(right, prior);
        if (leftMatches == rightMatches)
            return new(null, "Both sides differ from the last verified one-way copy.", prior);
        var source = leftMatches ? EndpointSide.Right : EndpointSide.Left;
        return new(source, $"Only the {source.ToString().ToLowerInvariant()} side changed since the verified one-way copy.", prior);
    }

    private EndpointSide? DefaultDirectorySource(RelativeFilePath path, EndpointSide present)
    {
        if (_metadata.RequiresFreshChoices)
            return null;
        var previousMissing = present == EndpointSide.Left ? _previousRight : _previousLeft;
        var previousPresent = present == EndpointSide.Left ? _previousLeft : _previousRight;
        var missing = present == EndpointSide.Left ? _right : _left;
        if (previousMissing?.Directories.Contains(path) == true && previousPresent?.Directories.Contains(path) == true)
            return present.Opposite();
        return previousMissing is not null && previousPresent?.Directories.Contains(path) == false &&
               LostParent(path, missing, previousMissing) ? null : present;
    }

    private static bool LostParent(RelativeFilePath path, TwoWayInventory current, TwoWayInventory previous)
    {
        for (var parent = TwoWayInventory.ParentOf(path); parent is not null; parent = TwoWayInventory.ParentOf(parent))
            if (previous.Directories.Contains(parent) && !current.Directories.Contains(parent))
                return true;
        return false;
    }

    private SyncAction FileAction(
        RelativeFilePath path, ManifestFileEntry? left, ManifestFileEntry? right, FileResolution resolution,
        EndpointSide? source, TwoWayChoice? choice, bool tie)
    {
        var from = source == EndpointSide.Right ? right : left;
        var to = source == EndpointSide.Right ? left : right;
        var requiresDigest = from is null ? !_metadata.SelectiveComparison :
            !_comparison.MetadataOnly && from.SizeBytes == to?.SizeBytes;
        if (source is not null && to is not null && requiresDigest && !MirrorActions.IsSha256(to.Checksum, to.ChecksumAlgorithm))
            throw new InvalidDataException($"Missing reviewed SHA-256 evidence for changing '{path}'. Select Refresh in Review.");

        return new SyncAction
        {
            ActionId = Id(path, isFolder: false),
            RelativePath = path,
            Type = FileActionType(source, from, to),
            Reason = source is null ? ActionReason.SyncConflict :
                left is null ? ActionReason.MissingLeft : right is null ? ActionReason.MissingRight : _comparison.DifferenceReason(left, right),
            Message = tie ? "The files differ and have the same modification time. Choose a direction." : resolution.Message,
            ExpectedSizeBytes = from?.SizeBytes,
            ExpectedLastModifiedUtc = from?.LastModifiedUtc,
            ExpectedChecksum = from?.Checksum,
            ExpectedChecksumAlgorithm = from?.ChecksumAlgorithm,
            ExpectedDestinationSizeBytes = to?.SizeBytes,
            ExpectedDestinationLastModifiedUtc = to?.LastModifiedUtc,
            ExpectedDestinationChecksum = to?.Checksum,
            ExpectedDestinationChecksumAlgorithm = to?.ChecksumAlgorithm,
            TwoWayReview = new(source, source is null, false, choice, ObservationRevision(path, left, right, resolution))
        };
    }

    private static SyncActionType FileActionType(EndpointSide? source, ManifestFileEntry? from, ManifestFileEntry? to) =>
        source is null ? SyncActionType.Conflict : from is null ? SyncActionType.Delete :
        to is null ? SyncActionType.CopyNew : SyncActionType.CopyOverwrite;

    private static EndpointSide? ResolveFileDirection(
        TwoWayChoice? choice, ManifestFileEntry? left, ManifestFileEntry? right)
    {
        if (choice != TwoWayChoice.KeepLastModified)
            return Direction(choice);
        if (left is null)
            return EndpointSide.Right;
        if (right is null)
            return EndpointSide.Left;
        return left.LastModifiedUtc.CompareTo(right.LastModifiedUtc) switch
        {
            > 0 => EndpointSide.Left,
            < 0 => EndpointSide.Right,
            _ => null
        };
    }

    private static EndpointSide? Direction(TwoWayChoice? choice) => choice switch
    {
        TwoWayChoice.LeftToRight => EndpointSide.Left,
        TwoWayChoice.RightToLeft => EndpointSide.Right,
        _ => null
    };

    private static Dictionary<(RelativeFilePath Path, bool IsFolder), TwoWayResolution> ReadChoices(
        IReadOnlyList<TwoWayResolution> resolutions, IReadOnlyList<RelativeFilePath> files, IReadOnlyList<RelativeFilePath> dirs)
    {
        var choices = new Dictionary<(RelativeFilePath, bool), TwoWayResolution>();
        var filePaths = files.ToHashSet();
        var directoryPaths = dirs.ToHashSet();
        foreach (var resolution in resolutions)
        {
            var path = resolution.IsFolder && resolution.Path == "." ? RelativeFilePath.ConfiguredRoot : RelativeFilePath.Parse(resolution.Path);
            if (!(resolution.IsFolder ? directoryPaths : filePaths).Contains(path) ||
                !Enum.IsDefined(resolution.Choice) ||
                resolution.RetainedChoice is { } retained &&
                    (resolution.Choice != TwoWayChoice.Skip || retained == TwoWayChoice.Skip || !Enum.IsDefined(retained)) ||
                !choices.TryAdd((path, resolution.IsFolder), resolution))
                throw new WizardEngineValidationException("invalid-two-way-choice", $"The Review choice for '{path}' is invalid or duplicated.");
        }
        return choices;
    }

    private static TwoWayResolution? ChoiceFor(RelativeFilePath path, bool isFolder,
        Dictionary<(RelativeFilePath, bool), TwoWayResolution> choices)
    {
        if (!isFolder && choices.TryGetValue((path, false), out var fileChoice))
            return fileChoice;
        for (RelativeFilePath? parent = isFolder ? path : TwoWayInventory.ParentOf(path);
             parent is not null; parent = TwoWayInventory.ParentOf(parent))
            if (choices.TryGetValue((parent, true), out var folderChoice))
                return folderChoice;
        return null;
    }

    private static void KeepParents(RelativeFilePath path, HashSet<RelativeFilePath> keep)
    {
        for (var parent = TwoWayInventory.ParentOf(path); parent is not null && keep.Add(parent);
             parent = TwoWayInventory.ParentOf(parent)) { }
    }

    private static string Id(RelativeFilePath path, bool isFolder) =>
        ArtifactRevision.Compute(isFolder ? "two-way-folder/1" : "two-way-file/1", writer => writer.Write(path.Value))[..24];

    private string RootRevision() => ArtifactRevision.Compute("aegissync/two-way-roots/1", writer =>
    {
        writer.Write(_metadata.Binding.FolderPairId);
        writer.Write(_metadata.Binding.LeftEndpointId);
        writer.Write(_metadata.Binding.RightEndpointId);
        writer.Write(_metadata.Binding.TrackedScope);
        if (_metadata.Defaults is { } defaults)
        {
            writer.Write(defaults.Mode.ToString());
            writer.Write(defaults.DeletePolicy.ToString());
        }
        foreach (var root in new[] { _left.Root, _right.Root })
        {
            writer.Write(root.PhysicalPath);
            writer.Write(root.VolumeIdentity);
            writer.Write(root.Present);
            writer.Write(root.DirectoryIdentity ?? "");
        }
    });

    private static string ObservationRevision(
        RelativeFilePath path, ManifestFileEntry? left, ManifestFileEntry? right, FileResolution resolution) =>
        ArtifactRevision.Compute("aegissync/two-way-observation/1", writer =>
        {
            writer.Write(path.Value);
            writer.Write(resolution.AutomaticSource?.ToString() ?? "");
            writer.Write(resolution.Message);
            if (resolution.PriorCopy is { } proof)
            {
                writer.Write(proof.RunId);
                writer.Write(proof.SizeBytes);
                writer.Write(proof.Sha256);
                if (proof.LastModifiedUtc is { } modified)
                    writer.Write(modified.UtcTicks);
            }
            Write(left);
            Write(right);

            void Write(ManifestFileEntry? file)
            {
                writer.Write(file is not null);
                if (file is null)
                    return;
                writer.Write(file.SizeBytes);
                writer.Write(file.LastModifiedUtc.UtcTicks);
                writer.Write(file.Checksum ?? "");
            }
        });

    // Sets the default direction when the history proves a change on only one side.
    private sealed record FileResolution(EndpointSide? AutomaticSource, string Message, OneWayCopyProof? PriorCopy = null);
}
