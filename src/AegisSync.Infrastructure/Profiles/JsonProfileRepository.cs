namespace AegisSync.Infrastructure;

// Persists profiles and validates stored enum fields before workflow use.
public sealed class JsonProfileRepository : IProfileRepository
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    // Reads can run under the setup gate. Report contention immediately so admission
    // and dispatch can release the gate before retrying the complete approval check.
    public Task<SyncProfile> ReadAsync(string sourcePath, CancellationToken cancellationToken = default) =>
        FileContention.RetryAsync(sourcePath, () => ReadOnceAsync(sourcePath, cancellationToken),
            cancellationToken, underAdmissionGate: true);

    private static async Task<SyncProfile> ReadOnceAsync(string sourcePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            bufferSize: 4096, useAsync: true);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = doc.RootElement;

        var schemaVersion = root.TryGetProperty("schemaVersion", out var sv) ? sv.GetString() ?? SyncProfile.CurrentSchemaVersion
            : SyncProfile.CurrentSchemaVersion;
        if (schemaVersion != SyncProfile.CurrentSchemaVersion)
            throw new NotSupportedException($"Profile schemaVersion '{schemaVersion}' not supported.");

        var pairs = new List<FolderPair>();
        if (root.TryGetProperty("folderPairs", out var pairArr) && pairArr.ValueKind == JsonValueKind.Array)
        {
            var pairIndex = 0;
            foreach (var p in pairArr.EnumerateArray())
            {
                var mode = ReadEnum<SyncMode>(p, "syncMode", $"folderPairs[{pairIndex}].syncMode");
                pairs.Add(new FolderPair
                {
                    Id = ReadString(p, "id"),
                    DisplayName = ReadString(p, "displayName"),
                    IsEnabled = p.TryGetProperty("isEnabled", out var e) ? e.GetBoolean() : true,
                    LeftPath = ReadString(p, "leftPath"),
                    RightPath = ReadString(p, "rightPath"),
                    LeftEndpointId = ReadNullableString(p, "leftEndpointId"),
                    RightEndpointId = ReadNullableString(p, "rightEndpointId"),
                    SyncMode = mode,
                    CompareMode = ReadEnum<CompareMode>(p, "compareMode", $"folderPairs[{pairIndex}].compareMode"),
                    VerificationMode = ReadEnum<VerificationMode>(p, "verificationMode", $"folderPairs[{pairIndex}].verificationMode"),
                    DeletePolicy = DeletePolicies.ForSavedPair(mode),
                    ConflictPolicy = ReadEnum<ConflictPolicy>(p, "conflictPolicy", $"folderPairs[{pairIndex}].conflictPolicy")
                });
                pairIndex++;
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
        if (profile.SchemaVersion != SyncProfile.CurrentSchemaVersion)
            throw new NotSupportedException($"Profile schemaVersion '{profile.SchemaVersion}' not supported.");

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
                conflictPolicy = p.ConflictPolicy.ToString()
            }).ToArray(),
            endpoints = profile.Endpoints.Select(e => new { id = e.Id, machineName = e.MachineName }).ToArray()
        };

        var tempPath = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(
                tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, dto, Options, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            await FileContention.RetryAsync(outputPath, () =>
            {
                FileContention.Publish(tempPath, outputPath);
                return Task.FromResult(true);
            }, cancellationToken, underAdmissionGate: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    private static string ReadString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetString() ?? "" : "";

    private static string? ReadNullableString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetString() : null;

    private static T ReadEnum<T>(JsonElement el, string name, string fieldPath) where T : struct, Enum
    {
        if (!el.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"Missing or invalid profile enum field '{fieldPath}'.");

        var value = v.GetString();
        if (string.IsNullOrWhiteSpace(value) || !Enum.GetNames<T>().Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Invalid profile enum value for '{fieldPath}': '{value}'. " +
                $"Valid values: {string.Join(", ", Enum.GetNames<T>())}.");
        }

        return Enum.Parse<T>(value, ignoreCase: true);
    }
}
