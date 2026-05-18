namespace AegisSync.Infrastructure;

public sealed class JsonProfileRepository : IProfileRepository
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public async Task<SyncProfile> ReadAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(sourcePath);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = doc.RootElement;

        var schemaVersion = root.TryGetProperty("schemaVersion", out var sv) ? sv.GetString() ?? "1" : "1";
        if (schemaVersion != "1")
            throw new NotSupportedException($"Profile schemaVersion '{schemaVersion}' not supported.");

        var pairs = new List<FolderPair>();
        if (root.TryGetProperty("folderPairs", out var pairArr) && pairArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in pairArr.EnumerateArray())
            {
                pairs.Add(new FolderPair
                {
                    Id = ReadString(p, "id"),
                    DisplayName = ReadString(p, "displayName"),
                    IsEnabled = p.TryGetProperty("isEnabled", out var e) ? e.GetBoolean() : true,
                    LeftPath = ReadString(p, "leftPath"),
                    RightPath = ReadString(p, "rightPath"),
                    LeftEndpointId = ReadNullableString(p, "leftEndpointId"),
                    RightEndpointId = ReadNullableString(p, "rightEndpointId"),
                    SyncMode = ReadEnum(p, "syncMode", SyncMode.VerifyOnly),
                    CompareMode = ReadEnum(p, "compareMode", CompareMode.Fast),
                    VerificationMode = ReadEnum(p, "verificationMode", VerificationMode.ModifiedAndNewFilesOnly),
                    DeletePolicy = ReadEnum(p, "deletePolicy", DeletePolicy.ReportOnly),
                    ConflictPolicy = ReadEnum(p, "conflictPolicy", ConflictPolicy.LeaveUnresolved)
                });
            }
        }

        var endpoints = new List<EndpointDefinition>();
        if (root.TryGetProperty("endpoints", out var epArr) && epArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in epArr.EnumerateArray())
            {
                endpoints.Add(new EndpointDefinition
                {
                    Id = ReadString(e, "id"),
                    MachineName = ReadString(e, "machineName")
                });
            }
        }

        return new SyncProfile
        {
            SchemaVersion = schemaVersion,
            Id = ReadString(root, "id"),
            Name = ReadString(root, "name"),
            FolderPairs = pairs,
            Endpoints = endpoints
        };
    }

    public async Task WriteAsync(SyncProfile profile, string outputPath, CancellationToken cancellationToken = default)
    {
        var dto = new
        {
            schemaVersion = profile.SchemaVersion,
            id = profile.Id,
            name = profile.Name,
            folderPairs = profile.FolderPairs.Select(p => new
            {
                id = p.Id,
                displayName = p.DisplayName,
                isEnabled = p.IsEnabled,
                leftPath = p.LeftPath,
                rightPath = p.RightPath,
                leftEndpointId = p.LeftEndpointId,
                rightEndpointId = p.RightEndpointId,
                syncMode = p.SyncMode.ToString(),
                compareMode = p.CompareMode.ToString(),
                verificationMode = p.VerificationMode.ToString(),
                deletePolicy = p.DeletePolicy.ToString(),
                conflictPolicy = p.ConflictPolicy.ToString()
            }).ToArray(),
            endpoints = profile.Endpoints.Select(e => new { id = e.Id, machineName = e.MachineName }).ToArray()
        };

        await using var stream = new FileStream(
            outputPath, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 4096, useAsync: true);
        await JsonSerializer.SerializeAsync(stream, dto, Options, cancellationToken);
    }

    private static string ReadString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetString() ?? "" : "";

    private static string? ReadNullableString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetString() : null;

    private static T ReadEnum<T>(JsonElement el, string name, T fallback) where T : struct, Enum =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String &&
        Enum.TryParse<T>(v.GetString(), out var parsed) ? parsed : fallback;
}
