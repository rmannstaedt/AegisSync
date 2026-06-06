namespace AegisSync.Infrastructure;

public sealed class JsonSyncPlanReader : ISyncPlanReader
{
    public async Task<SyncPlan> ReadAsync(
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4096,
            useAsync: true);

        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = doc.RootElement;

        var schemaVersion = root.GetProperty("schemaVersion").GetString()!;
        if (schemaVersion != "1")
        {
            throw new NotSupportedException(
                $"Plan schemaVersion '{schemaVersion}' is not supported by this reader.");
        }

        var actions = new List<SyncAction>();
        foreach (var actionEl in root.GetProperty("actions").EnumerateArray())
        {
            var actionId = actionEl.GetProperty("actionId").GetString()!;
            EndpointJobLayout.EnsureSafeSegment(actionId);
            actions.Add(new SyncAction
            {
                ActionId = actionId,
                RelativePath = RelativeFilePath.Parse(actionEl.GetProperty("relativePath").GetString()!),
                Type = ReadRequiredEnum<SyncActionType>(actionEl, "type"),
                Reason = ReadRequiredEnum<ActionReason>(actionEl, "reason"),
                Approval = ReadRequiredEnum<PlanActionApproval>(actionEl, "approval"),
                ExpectedSizeBytes = ReadNullableLong(actionEl, "expectedSizeBytes"),
                ExpectedLastModifiedUtc = ReadNullableDateTimeOffset(actionEl, "expectedLastModifiedUtc"),
                ExpectedChecksum = ReadNullableString(actionEl, "expectedChecksum"),
                ExpectedChecksumAlgorithm = ReadNullableString(actionEl, "expectedChecksumAlgorithm"),
                ExpectedDestinationSizeBytes = ReadNullableLong(actionEl, "expectedDestinationSizeBytes"),
                ExpectedDestinationLastModifiedUtc = ReadNullableDateTimeOffset(actionEl, "expectedDestinationLastModifiedUtc"),
                ExpectedDestinationChecksum = ReadNullableString(actionEl, "expectedDestinationChecksum"),
                ExpectedDestinationChecksumAlgorithm = ReadNullableString(actionEl, "expectedDestinationChecksumAlgorithm"),
                Message = ReadNullableString(actionEl, "message")
            });
        }

        var runIdCandidate = root.GetProperty("runIdCandidate").GetString()!;
        EndpointJobLayout.EnsureSafeSegment(runIdCandidate);

        return new SyncPlan
        {
            SchemaVersion = schemaVersion,
            RunIdCandidate = runIdCandidate,
            LeftRoot = root.GetProperty("leftRoot").GetString()!,
            RightRoot = root.GetProperty("rightRoot").GetString()!,
            SyncMode = StrictEnumParser.Parse<SyncMode>(root.GetProperty("syncMode").GetString(), "syncMode"),
            CompareMode = StrictEnumParser.Parse<CompareMode>(root.GetProperty("compareMode").GetString(), "compareMode"),
            GeneratedAt = root.GetProperty("generatedAt").GetDateTimeOffset(),
            Actions = actions
        };
    }

    private static long? ReadNullableLong(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var el) && el.ValueKind != JsonValueKind.Null
            ? el.GetInt64()
            : null;

    private static DateTimeOffset? ReadNullableDateTimeOffset(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var el) && el.ValueKind != JsonValueKind.Null
            ? el.GetDateTimeOffset()
            : null;

    private static string? ReadNullableString(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var el) && el.ValueKind != JsonValueKind.Null
            ? el.GetString()
            : null;

    private static T ReadRequiredEnum<T>(JsonElement parent, string name)
        where T : struct, Enum
    {
        if (!parent.TryGetProperty(name, out var el))
            throw new InvalidDataException($"Plan action is missing required '{name}'.");

        if (el.ValueKind == JsonValueKind.String)
            return StrictEnumParser.Parse<T>(el.GetString(), name);

        throw new InvalidDataException(
            $"Plan action has invalid '{name}' value. Expected one of: {string.Join(", ", Enum.GetNames<T>())}.");
    }
}
