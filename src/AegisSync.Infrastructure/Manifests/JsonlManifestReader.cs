namespace AegisSync.Infrastructure;

public sealed class JsonlManifestReader : IManifestReader
{
    public async Task<ManifestDocument> ReadAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        ManifestHeader? header = null;
        var entries = new List<ManifestFileEntry>();
        var errors = new List<ManifestErrorEntry>();
        var footer = new ManifestFooter();

        using var reader = new StreamReader(sourcePath, Encoding.UTF8);
        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken)) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            using var doc = JsonDocument.Parse(line);
            var type = doc.RootElement.GetProperty("type").GetString();
            switch (type)
            {
                case "header":
                    header = ParseHeader(doc.RootElement);
                    break;
                case "file":
                    entries.Add(ParseFileEntry(doc.RootElement));
                    break;
                case "error":
                    errors.Add(ParseErrorEntry(doc.RootElement));
                    break;
                case "footer":
                    footer = ParseFooter(doc.RootElement);
                    break;
            }
        }

        if (header is null)
            throw new InvalidDataException("Manifest is missing a header line.");

        if (header.SchemaVersion != "1")
            throw new NotSupportedException(
                $"Manifest schema version '{header.SchemaVersion}' is not supported by this reader.");

        return new ManifestDocument(header, entries, errors, footer);
    }

    private static ManifestHeader ParseHeader(JsonElement el) => new()
    {
        SchemaVersion = el.GetProperty("schemaVersion").GetString()!,
        RunId = el.GetProperty("runId").GetString()!,
        FolderPairId = el.GetProperty("folderPairId").GetString()!,
        RootPath = el.GetProperty("rootPath").GetString()!,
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
        CompletedAt = el.GetProperty("completedAt").GetDateTimeOffset()
    };
}
