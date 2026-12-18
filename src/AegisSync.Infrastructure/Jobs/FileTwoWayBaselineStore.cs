using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace AegisSync.Infrastructure;

// Keeps captured reviews and settled generations immutable. Only the current-generation pointer is replaced.
public sealed class FileTwoWayBaselineStore(string jobsRoot) : ITwoWayBaselineStore
{
    public const string DirectoryName = "_two-way";
    internal const string MarkerName = "baseline-store.json";
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
    private readonly string _root = Path.Combine(jobsRoot, DirectoryName);
    private readonly JsonlManifestWriter _writer = new();
    private readonly JsonlManifestReader _reader = new();

    public async Task<TwoWaySnapshot?> ReadCurrentAsync(TwoWayPairBinding pair, CancellationToken cancellationToken)
    {
        var path = PairPath(pair);
        var head = await ReadHeadAsync(path, cancellationToken);
        return head?.Generation is { } id
            ? await ReadGenerationAsync(path, id, pair, cancellationToken)
            : null;
    }

    public Task<TwoWaySnapshot> ReadReviewAsync(string snapshotId, CancellationToken cancellationToken) =>
        ReadSnapshotAsync(Path.Combine(_root, "reviews", Id(snapshotId)), snapshotId, cancellationToken);

    public async Task SaveReviewAsync(TwoWaySnapshot snapshot, CancellationToken cancellationToken)
    {
        await EnsureStoreAsync(cancellationToken);
        await WriteSnapshotAsync(Path.Combine(_root, "reviews", Id(snapshot.Metadata.Id)), snapshot, cancellationToken);
    }

    public async Task<TwoWaySnapshot?> FindSettlementAsync(string id, CancellationToken cancellationToken)
    {
        var path = Path.Combine(_root, "settlements", Id(id));
        if (!MaintenanceRecords.Exists(path, directory: true))
            return null;
        return await ReadSnapshotAsync(path, id, cancellationToken);
    }

    public async Task SaveSettlementAsync(TwoWaySnapshot snapshot, CancellationToken cancellationToken)
    {
        await EnsureStoreAsync(cancellationToken);
        await WriteSnapshotAsync(Path.Combine(_root, "settlements", Id(snapshot.Metadata.Id)), snapshot, cancellationToken);
    }

    public async Task PublishAsync(TwoWaySnapshot settled, CancellationToken cancellationToken)
    {
        var metadata = settled.Metadata;
        if (string.IsNullOrWhiteSpace(metadata.SettlementRunId))
            throw new InvalidDataException("A verified settlement must record its run ID.");

        await EnsureStoreAsync(cancellationToken);
        var pair = PairPath(metadata.Binding);
        Directory.CreateDirectory(pair);
        await using var lease = await ExclusiveFileLease.EnterAsync(
            Path.Combine(pair, "publication.lock"), TimeSpan.FromMilliseconds(50), cancellationToken);
        var headPath = Path.Combine(pair, "current.json");
        var previous = await ReadHeadAsync(pair, cancellationToken);
        if (previous?.Generation is { } currentId)
        {
            var current = await ReadGenerationAsync(pair, currentId, metadata.Binding, cancellationToken);
            if (current.Metadata.SettlementRunId == metadata.SettlementRunId)
            {
                if (current.Metadata != metadata)
                    throw new InvalidDataException("The same run supplied a different baseline settlement.");
                return;
            }
        }

        if (previous?.Generation != metadata.PreviousGeneration)
            throw new InvalidOperationException("The verified baseline changed after Review. Select Refresh in Review.");
        if (previous is null)
            await WriteJsonAsync(headPath, new Head(TwoWaySnapshotMetadata.CurrentVersion, null), false, cancellationToken);

        var path = GenerationPath(pair, metadata.Id);
        if (!Directory.Exists(path))
            await WriteSnapshotAsync(path, settled, cancellationToken);
        else
        {
            var recovered = await ReadGenerationAsync(pair, metadata.Id, metadata.Binding, cancellationToken);
            if (recovered.Metadata != metadata)
                throw new InvalidDataException("The interrupted baseline publication does not match the verified run.");
        }

        // A restart before this replacement leaves the old head in force. Replay can use the completed generation.
        await WriteJsonAsync(headPath, new Head(TwoWaySnapshotMetadata.CurrentVersion, metadata.Id), true, cancellationToken);
    }

    private async Task EnsureStoreAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(_root);
        var marker = Path.Combine(_root, MarkerName);
        await using var lease = await ExclusiveFileLease.EnterAsync(
            Path.Combine(_root, "store.lock"), TimeSpan.FromMilliseconds(50), ct);
        if (!File.Exists(marker))
            await WriteJsonAsync(marker, new StoreMarker(TwoWaySnapshotMetadata.CurrentVersion), false, ct);
        if ((await ReadJsonAsync<StoreMarker>(marker, ct)).Version != TwoWaySnapshotMetadata.CurrentVersion)
            throw new InvalidDataException("The two-way baseline store version is unsupported.");
    }

    private async Task WriteSnapshotAsync(string target, TwoWaySnapshot snapshot, CancellationToken ct)
    {
        var parent = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent);
        var pending = Path.Combine(parent, $".pending-{Guid.NewGuid():N}");
        Directory.CreateDirectory(pending);
        var left = Path.Combine(pending, "left.jsonl");
        var right = Path.Combine(pending, "right.jsonl");
        await WriteManifestAsync(left, snapshot.Left, ct);
        await WriteManifestAsync(right, snapshot.Right, ct);
        await WriteJsonAsync(Path.Combine(pending, "snapshot.json"), new Descriptor(
            snapshot.Metadata, await DigestAsync(left, ct), await DigestAsync(right, ct), snapshot.PriorOneWayCopies,
            snapshot.IncompleteHistoryPaths), false, ct);
        ct.ThrowIfCancellationRequested();
        Directory.Move(pending, target);
    }

    private async Task<TwoWaySnapshot> ReadSnapshotAsync(string directory, string id, CancellationToken ct)
    {
        var descriptor = await ReadJsonAsync<Descriptor>(Path.Combine(directory, "snapshot.json"), ct);
        if (descriptor.Metadata is not { Binding: not null } metadata ||
            metadata.Id != id || metadata.Version != TwoWaySnapshotMetadata.CurrentVersion ||
            !Enum.IsDefined(metadata.CompareMode) ||
            (metadata.Defaults is { } defaults && (!defaults.Mode.IsOneWay() || !Enum.IsDefined(defaults.DeletePolicy))))
            throw new InvalidDataException("The two-way snapshot identity or version is invalid.");

        var left = Path.Combine(directory, "left.jsonl");
        var right = Path.Combine(directory, "right.jsonl");
        if (await DigestAsync(left, ct) != descriptor.LeftSha256 || await DigestAsync(right, ct) != descriptor.RightSha256)
            throw new InvalidDataException("The stored two-way snapshot was damaged.");
        var leftDocument = await _reader.ReadAsync(left, ct);
        var rightDocument = await _reader.ReadAsync(right, ct);
        var binding = metadata.Binding;
        if (!ManagedEndpointRoles.Matches(binding.LeftEndpointId, binding.RightEndpointId) ||
            binding.TrackedScope != TwoWayPairBinding.FullTree ||
            !MatchesBinding(leftDocument, binding.FolderPairId, binding.LeftPath, binding.LeftPhysicalPath, binding.LeftVolumeIdentity) ||
            !MatchesBinding(rightDocument, binding.FolderPairId, binding.RightPath, binding.RightPhysicalPath, binding.RightVolumeIdentity))
            throw new InvalidDataException("A stored inventory does not match the two-way snapshot binding.");
        return new TwoWaySnapshot(metadata, leftDocument, rightDocument)
        {
            PriorOneWayCopies = descriptor.PriorOneWayCopies,
            IncompleteHistoryPaths = descriptor.IncompleteHistoryPaths
        };
    }

    private static bool MatchesBinding(ManifestDocument document, string pair, string root, string physical, string volume) =>
        !document.Header.RootObservationOnly && document.Header.FolderPairId == pair && document.Header.RootPath == root &&
        document.Header.ObservedRoot is { } observed &&
        string.Equals(observed.PhysicalPath, physical, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(observed.VolumeIdentity, volume, StringComparison.OrdinalIgnoreCase);

    private async Task<TwoWaySnapshot> ReadGenerationAsync(
        string pairPath, string id, TwoWayPairBinding expected, CancellationToken ct)
    {
        var snapshot = await ReadSnapshotAsync(GenerationPath(pairPath, id), id, ct);
        var binding = snapshot.Metadata.Binding;
        if (binding.JobDefinitionId != expected.JobDefinitionId || binding.FolderPairId != expected.FolderPairId ||
            string.IsNullOrWhiteSpace(snapshot.Metadata.SettlementRunId))
            throw new InvalidDataException("The settled baseline belongs to a different pair or does not carry a settlement.");
        return snapshot;
    }

    private static async Task<Head?> ReadHeadAsync(string pairPath, CancellationToken ct)
    {
        try
        {
            var head = await ReadJsonAsync<Head>(Path.Combine(pairPath, "current.json"), ct);
            if (head.Version != TwoWaySnapshotMetadata.CurrentVersion)
                throw new InvalidDataException("The current two-way baseline pointer has an unsupported version.");
            return head;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            if (Directory.Exists(Path.Combine(pairPath, "generations")))
                throw new InvalidDataException("The current two-way baseline pointer is missing. Restore the baseline store before continuing.", ex);
            return null;
        }
    }

    private async Task WriteManifestAsync(string path, ManifestDocument document, CancellationToken ct)
    {
        await using (var session = _writer.Open(path))
        {
            await session.WriteHeaderAsync(document.Header, ct);
            foreach (var file in document.Entries)
                await session.WriteFileEntryAsync(file, ct);
            foreach (var directory in document.Directories)
                await session.WriteDirectoryEntryAsync(directory, ct);
            await session.WriteFooterAsync(document.Footer, ct);
        }
        using var persisted = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
        persisted.Flush(flushToDisk: true);
    }

    private static async Task<T> ReadJsonAsync<T>(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(stream, Options, ct)
                   ?? throw new InvalidDataException($"Missing two-way metadata at '{path}'.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Invalid two-way metadata at '{path}'.", ex);
        }
    }

    private static async Task WriteJsonAsync<T>(string path, T value, bool overwrite, CancellationToken ct)
    {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, value, Options, ct);
                stream.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static async Task<string> DigestAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
    }

    private string PairPath(TwoWayPairBinding pair) =>
        Path.Combine(_root, "pairs", Convert.ToHexString(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new[] { pair.JobDefinitionId, pair.FolderPairId }))));

    private static string GenerationPath(string pairPath, string id) => Path.Combine(pairPath, "generations", Id(id));

    private static string Id(string value) =>
        Guid.TryParseExact(value, "N", out _) ? value : throw new InvalidDataException("Invalid two-way snapshot ID.");

    // Marks directories owned by this store for explicit cleanup previews.
    private sealed record StoreMarker([property: JsonRequired] int Version);

    // Remains stable across reads and is moved into place only after the generation is complete.
    private sealed record Head([property: JsonRequired] int Version, [property: JsonRequired] string? Generation);

    // A streaming digest per inventory detects damage before the records become planning input.
    private sealed record Descriptor(TwoWaySnapshotMetadata Metadata, string LeftSha256, string RightSha256,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<OneWayCopyProof>? PriorOneWayCopies = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? IncompleteHistoryPaths = null);
}
