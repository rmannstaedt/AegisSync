namespace AegisSync.Application;

// Rebuilds the reviewable effects from immutable inventories and explicit operator choices.
internal sealed class TwoWayPlanner(TwoWaySnapshot captured, TwoWaySnapshot? baseline)
{
    private readonly TwoWaySnapshotMetadata _metadata = captured.Metadata;
    private readonly TwoWayInventory _left = new(captured.Left, captured.Metadata.CompareMode);
    private readonly TwoWayInventory _right = new(captured.Right, captured.Metadata.CompareMode);
    private readonly TwoWayInventory? _previousLeft = baseline is null ? null : new(baseline.Left, baseline.Metadata.CompareMode);
    private readonly TwoWayInventory? _previousRight = baseline is null ? null : new(baseline.Right, baseline.Metadata.CompareMode);

    public SyncPlan Generate(IReadOnlyList<TwoWayResolution> resolutions)
    {
        TwoWayInventory.CheckCompatible(_left, _right);
        var files = _left.Files.Keys.Union(_right.Files.Keys).Order().ToArray();
        var directories = _left.Directories.Union(_right.Directories).Order().ToArray();
        var choices = ReadChoices(resolutions, files, directories);
        var actions = new List<SyncAction>();
        var keep = new HashSet<RelativeFilePath>();

        foreach (var path in files)
        {
            var left = _left.Files.GetValueOrDefault(path);
            var right = _right.Files.GetValueOrDefault(path);
            if (TwoWayInventory.Matches(left, right, _metadata.CompareMode))
            {
                KeepParents(path, keep);
                continue;
            }

            var resolution = Classify(path, left, right);
            var choice = ChoiceFor(path, isFolder: false, choices);
            var source = ResolveFileDirection(choice, left, right) ?? (choice is null ? resolution.AutomaticSource : null);
            var tie = choice == TwoWayChoice.KeepLastModified && source is null;
            var action = FileAction(path, left, right, resolution, source, choice, tie);
            actions.Add(action);
            if (action.Type != SyncActionType.Delete)
                KeepParents(path, keep);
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
            var choice = ChoiceFor(path, isFolder: true, choices);
            var defaultSource = DefaultDirectorySource(path, existing);
            var source = Direction(choice) ?? (choice == TwoWayChoice.KeepLastModified ? existing : defaultSource);
            if (keep.Contains(path))
                source = existing;

            var creates = source == existing;
            if (creates || source is null)
                KeepParents(path, keep);
            actions.Add(new SyncAction
            {
                ActionId = Id(path, isFolder: true),
                RelativePath = path,
                Type = source is null ? SyncActionType.Report :
                    creates ? SyncActionType.CreateDirectory : SyncActionType.RemoveEmptyDirectory,
                Reason = existing.Opposite().MissingReason(),
                Message = source is null ? "This folder was added inside a tree deleted on the other side. Choose a direction." :
                    creates ? "The receiving side needs this folder." : "Remove this folder after its approved contents are settled.",
                TwoWayReview = new(source, source is null, true, choice, $"directory:{existing}:{defaultSource}")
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
            GeneratedAt = _metadata.CapturedAt,
            TwoWayReview = new(_metadata.Id, _metadata.PreviousGeneration, baseline is null, RootRevision(), resolutions),
            Actions = actions.OrderBy(action => action.RelativePath).ToArray()
        };
    }

    private FileResolution Classify(RelativeFilePath path, ManifestFileEntry? left, ManifestFileEntry? right)
    {
        if (_previousLeft is null || _previousRight is null)
            return new(null, left is null ? "Initial comparison found this file on the right only." :
                right is null ? "Initial comparison found this file on the left only." :
                left.SizeBytes != right.SizeBytes ? "Initial comparison found different file sizes." :
                _metadata.CompareMode == CompareMode.Fast ? "Initial comparison found different modification times." :
                "Initial comparison found different file contents.");
        var oldLeft = _previousLeft.Files.GetValueOrDefault(path);
        var oldRight = _previousRight.Files.GetValueOrDefault(path);
        var leftChanged = !TwoWayInventory.Matches(left, oldLeft, _metadata.CompareMode);
        var rightChanged = !TwoWayInventory.Matches(right, oldRight, _metadata.CompareMode);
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

    private EndpointSide? DefaultDirectorySource(RelativeFilePath path, EndpointSide present)
    {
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

    private static SyncAction FileAction(
        RelativeFilePath path, ManifestFileEntry? left, ManifestFileEntry? right, FileResolution resolution,
        EndpointSide? source, TwoWayChoice? choice, bool tie)
    {
        var from = source == EndpointSide.Right ? right : left;
        var to = source == EndpointSide.Right ? left : right;
        if (source is not null && to is not null && !MirrorActions.IsSha256(to.Checksum, to.ChecksumAlgorithm))
            throw new InvalidDataException($"Missing reviewed SHA-256 evidence for changing '{path}'. Rescan the pair.");

        return new SyncAction
        {
            ActionId = Id(path, isFolder: false),
            RelativePath = path,
            Type = source is null ? SyncActionType.Report : from is null ? SyncActionType.Delete :
                to is null ? SyncActionType.CopyNew : SyncActionType.CopyOverwrite,
            Reason = source is null ? ActionReason.SyncConflict :
                left is null ? ActionReason.MissingLeft : right is null ? ActionReason.MissingRight : ActionReason.HashDiffers,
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

    private static Dictionary<(RelativeFilePath Path, bool IsFolder), TwoWayChoice> ReadChoices(
        IReadOnlyList<TwoWayResolution> resolutions, IReadOnlyList<RelativeFilePath> files, IReadOnlyList<RelativeFilePath> dirs)
    {
        var choices = new Dictionary<(RelativeFilePath, bool), TwoWayChoice>();
        var filePaths = files.ToHashSet();
        var directoryPaths = dirs.ToHashSet();
        foreach (var resolution in resolutions)
        {
            var path = resolution.IsFolder && resolution.Path == "." ? RelativeFilePath.ConfiguredRoot : RelativeFilePath.Parse(resolution.Path);
            if (!(resolution.IsFolder ? directoryPaths : filePaths).Contains(path) ||
                !Enum.IsDefined(resolution.Choice) || !choices.TryAdd((path, resolution.IsFolder), resolution.Choice))
                throw new WizardEngineValidationException("invalid-two-way-choice", $"The Review choice for '{path}' is invalid or duplicated.");
        }
        return choices;
    }

    private static TwoWayChoice? ChoiceFor(RelativeFilePath path, bool isFolder,
        Dictionary<(RelativeFilePath, bool), TwoWayChoice> choices)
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
    private sealed record FileResolution(EndpointSide? AutomaticSource, string Message);
}
