namespace AegisSync.Infrastructure;

// Decodes manifest records for planning and verification.
public sealed class JsonlManifestReader : IManifestReader
{
    public async Task<ManifestDocument> ReadAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        ManifestHeader? header = null;
        var entries = new List<ManifestFileEntry>();
        var errors = new List<ManifestErrorEntry>();
        var directories = new List<RelativeFilePath>();
        ManifestFooter? footer = null;

        using var reader = new StreamReader(sourcePath, Encoding.UTF8);
        string? line;
        var lineNumber = 0;
        while ((line = await reader.ReadLineAsync(cancellationToken)) is not null)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line)) continue;

            try
            {
                using var doc = JsonDocument.Parse(line);
                var type = doc.RootElement.GetProperty("type").GetString();
                switch (type)
                {
                    case "header" when header is null:
                        header = ParseHeader(doc.RootElement);
                        if (header.SchemaVersion != "1")
                            throw new NotSupportedException($"Manifest schema version '{header.SchemaVersion}' is not supported.");
                        break;
                    case "file" when header is not null && footer is null:
                        entries.Add(ParseFileEntry(doc.RootElement));
                        break;
                    case "error" when header is not null && footer is null:
                        errors.Add(ParseErrorEntry(doc.RootElement));
                        break;
                    case "directory" when header is not null && footer is null:
                        directories.Add(RelativeFilePath.Parse(doc.RootElement.GetProperty("relativePath").GetString()!));
                        break;
                    case "footer" when header is not null && footer is null:
                        footer = ParseFooter(doc.RootElement);
                        break;
                    default:
                        throw new InvalidDataException($"Unexpected manifest record '{type}' at line {lineNumber}.");
                }
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or InvalidOperationException or ArgumentException)
            {
                throw new InvalidDataException($"Invalid manifest record at line {lineNumber} in '{sourcePath}'.", ex);
            }
        }

        if (header is null)
            throw new InvalidDataException("Manifest is missing a header line.");

        if (footer is null)
            throw new InvalidDataException($"Manifest '{sourcePath}' is incomplete. Its completion footer is missing.");

        if (footer.TotalFiles != entries.Count || footer.TotalErrors != errors.Count ||
            (footer.TotalDirectories ?? 0) != directories.Count)
            throw new InvalidDataException($"Manifest '{sourcePath}' has counts that differ from its completion footer.");

        return new ManifestDocument(header, entries, errors, footer) { Directories = directories };
    }

    private static ManifestHeader ParseHeader(JsonElement el) => new()
    {
        SchemaVersion = el.GetProperty("schemaVersion").GetString()!,
        RunId = el.GetProperty("runId").GetString()!,
        FolderPairId = el.GetProperty("folderPairId").GetString()!,
        RootPath = el.GetProperty("rootPath").GetString()!,
        ObservedRoot = el.TryGetProperty("observedRoot", out var observed)
            ? observed.Deserialize<ObservedSyncRoot>() : null,
        RootObservationOnly = el.TryGetProperty("rootObservationOnly", out var observationOnly) && observationOnly.GetBoolean(),
        ScannedAt = el.GetProperty("scannedAt").GetDateTimeOffset()
    };

    private static ManifestFileEntry ParseFileEntry(JsonElement el) => new()
    {
        RelativePath = RelativeFilePath.Parse(el.GetProperty("relativePath").GetString()!),
        SizeBytes = el.GetProperty("sizeBytes").GetInt64(),
        LastModifiedUtc = el.GetProperty("lastModifiedUtc").GetDateTimeOffset(),
        Checksum = el.TryGetProperty("checksum", out var cs) && cs.ValueKind != JsonValueKind.Null
            ? cs.GetString()
            : null,
        ChecksumAlgorithm = el.TryGetProperty("checksumAlgorithm", out var ca) && ca.ValueKind != JsonValueKind.Null
            ? ca.GetString()
            : null,
        Status = el.TryGetProperty("status", out var st)
            ? StrictEnumParser.Parse<FileStatus>(st.GetString(), "status")
            : FileStatus.Ok
    };

    private static ManifestErrorEntry ParseErrorEntry(JsonElement el) => new()
    {
        RelativePath = RelativeFilePath.Parse(el.GetProperty("relativePath").GetString()!),
        Error = el.GetProperty("error").GetString()!
    };

    private static ManifestFooter ParseFooter(JsonElement el) => new()
    {
        TotalFiles = el.GetProperty("totalFiles").GetInt32(),
        TotalErrors = el.GetProperty("totalErrors").GetInt32(),
        TotalDirectories = el.TryGetProperty("totalDirectories", out var dc) && dc.ValueKind != JsonValueKind.Null
            ? dc.GetInt32()
            : null,
        CompletedAt = el.GetProperty("completedAt").GetDateTimeOffset()
    };
}
