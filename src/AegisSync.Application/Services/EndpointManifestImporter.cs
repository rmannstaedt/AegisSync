namespace AegisSync.Application;

// Validates manifest identity before publishing the orchestrator's comparison input.
public sealed class EndpointManifestImporter : IEndpointManifestImporter
{
    private readonly IManifestReader _reader;
    private readonly IManifestWriter _writer;
    private readonly IFileSystem _fileSystem;
    private readonly WizardWorkspaceOptions _workspace;
    private readonly IClock _clock;
    private readonly EndpointSpoolAvailability? _availability;

    public EndpointManifestImporter(
        IManifestReader reader,
        IManifestWriter writer,
        IFileSystem fileSystem,
        WizardWorkspaceOptions workspace,
        IClock clock, EndpointSpoolAvailability? availability = null)
    {
        _reader = reader;
        _writer = writer;
        _fileSystem = fileSystem;
        _workspace = workspace;
        _clock = clock;
        _availability = availability;
    }

    public async Task<EndpointManifestImportResult> ImportManifestAsync(
        EndpointManifestResult manifest,
        CancellationToken cancellationToken = default)
    {
        var document = await ReadVerifiedAsync(manifest, cancellationToken);

        var scratch = _workspace.ResolveScratchFolder();
        _fileSystem.EnsureDirectory(scratch);
        var importedPath = Path.Combine(
            scratch,
            $"{_clock.UtcNow:yyyyMMddTHHmmssfff}-{Safe(manifest.EndpointId.Value)}-" +
            $"{Safe(manifest.FolderPairId)}-{manifest.Side.ToString().ToLowerInvariant()}-" +
            $"{Guid.NewGuid():N}.imported.manifest.jsonl");

        await using var session = _writer.Open(importedPath);
        // Validate the endpoint-local root first, then preserve the reviewed address in the plan.
        await session.WriteHeaderAsync(document.Header with
        {
            RootPath = manifest.ReviewedRootPath ?? document.Header.RootPath
        }, cancellationToken);
        var provenFiles = 0L;
        var provenBytes = 0L;
        foreach (var entry in document.Entries)
        {
            await session.WriteFileEntryAsync(entry, cancellationToken);
            if (entry.Status == FileStatus.Ok && MirrorActions.IsSha256(entry.Checksum, entry.ChecksumAlgorithm))
            {
                provenFiles++;
                provenBytes += entry.SizeBytes;
            }
        }
        foreach (var error in document.Errors)
            await session.WriteErrorEntryAsync(error, cancellationToken);
        foreach (var path in document.Directories)
            await session.WriteDirectoryEntryAsync(path, cancellationToken);
        await session.WriteFooterAsync(document.Footer, cancellationToken);

        return new EndpointManifestImportResult(
            manifest.OperationId,
            manifest.EndpointId,
            manifest.Side,
            manifest.FolderPairId,
            manifest.ManifestPath,
            importedPath,
            document.Footer.TotalFiles,
            document.Footer.TotalErrors,
            document.Entries.Sum(entry => entry.SizeBytes))
        {
            ProvenFiles = provenFiles,
            ProvenBytes = provenBytes
        };
    }

    public async Task<ManifestDocument> ReadVerifiedAsync(EndpointManifestResult manifest, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifest.ManifestPath);
        var spool = _availability is null ? null : _workspace.EndpointJobRoots.GetRequired(manifest.EndpointId);
        if (spool is not null)
        {
            _availability!.RequireAccess(spool);
            var expected = EndpointJobLayout.CompletedEndpointWorkManifestPath(spool, manifest.OperationId.Value);
            if (!string.Equals(Path.GetFullPath(manifest.ManifestPath), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unexpected endpoint manifest location.");
        }
        var document = await _reader.ReadAsync(manifest.ManifestPath, ct);
        if (spool is not null)
            _availability!.RequireAccess(spool);
        ValidateManifest(manifest, document);
        return document;
    }

    private static void ValidateManifest(
        EndpointManifestResult manifest,
        ManifestDocument document)
    {
        if (document.Header.RunId != manifest.OperationId.Value)
            throw new InvalidDataException("The endpoint manifest belongs to a different endpoint operation.");
        if (!string.Equals(document.Header.FolderPairId, manifest.FolderPairId, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Endpoint manifest folder pair '{document.Header.FolderPairId}' did not match expected '{manifest.FolderPairId}'.");
        }

        if (!PathsEqual(document.Header.RootPath, manifest.RootPath))
        {
            throw new InvalidDataException(
                $"Endpoint manifest root '{document.Header.RootPath}' did not match expected '{manifest.RootPath}'.");
        }

        if (document.Footer.TotalFiles != manifest.FileCount ||
            document.Footer.TotalErrors != manifest.ErrorCount)
        {
            throw new InvalidDataException(
                "Endpoint manifest footer totals did not match the endpoint result.");
        }

        var totalBytes = document.Entries.Sum(entry => entry.SizeBytes);
        if (totalBytes != manifest.TotalBytes)
        {
            throw new InvalidDataException(
                "Endpoint manifest entry bytes did not match the endpoint result.");
        }
    }

    private static bool PathsEqual(string? actual, string? expected)
    {
        if (string.IsNullOrWhiteSpace(actual) || string.IsNullOrWhiteSpace(expected))
            return false;

        return string.Equals(
            NormalizePath(actual),
            NormalizePath(expected),
            StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePath(string path)
    {
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        try
        {
            return Path.IsPathRooted(trimmed) ? Path.GetFullPath(trimmed) : trimmed;
        }
        catch (ArgumentException)
        {
            return trimmed;
        }
    }

    private static string Safe(string value)
    {
        var safe = string.IsNullOrWhiteSpace(value) ? "item" : value.Trim();
        foreach (var ch in Path.GetInvalidFileNameChars())
            safe = safe.Replace(ch, '_');
        safe = safe.Replace(Path.DirectorySeparatorChar, '_').Replace(Path.AltDirectorySeparatorChar, '_');
        return safe.Length <= 48 ? safe : safe[..48];
    }
}
