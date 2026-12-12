namespace AegisSync.Infrastructure;

// Reads reviewed plan fields and rejects unsupported safety-sensitive values.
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
        if (schemaVersion != SyncPlan.CurrentSchemaVersion)
        {
            throw new NotSupportedException(
                $"Plan schemaVersion '{schemaVersion}' is not supported. Prepare and review the plan again.");
        }

        var leftEndpointId = ReadNullableString(root, "leftEndpointId");
        var rightEndpointId = ReadNullableString(root, "rightEndpointId");
        if (string.IsNullOrWhiteSpace(leftEndpointId) || string.IsNullOrWhiteSpace(rightEndpointId))
            throw new InvalidDataException("The plan has no endpoint binding. Prepare and review it again.");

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
                Reason = ReadActionReason(actionEl),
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
            LeftEndpointId = leftEndpointId,
            RightEndpointId = rightEndpointId,
            EndpointPathRevision = ReadNullableString(root, "endpointPathRevision"),
            JobDefinitionId = ReadNullableString(root, "jobDefinitionId"),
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

    private static ActionReason ReadActionReason(JsonElement actionEl)
    {
        if (!actionEl.TryGetProperty("reason", out var el))
            throw new InvalidDataException("Plan action is missing required 'reason'.");

        if (el.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException(
                $"Plan action has invalid 'reason' value. Expected one of: {string.Join(", ", Enum.GetNames<ActionReason>())}.");
        }

        var value = el.GetString();
        if (StrictEnumParser.TryParse<ActionReason>(value, out var reason))
            return reason;

        return value switch
        {
            "OnlyInLeft" => ActionReason.MissingRight,
            "OnlyInRight" => ActionReason.MissingLeft,
            "Different" => InferReasonForLegacyDifferent(actionEl),
            _ => StrictEnumParser.Parse<ActionReason>(value, "reason")
        };
    }

    private static ActionReason InferReasonForLegacyDifferent(JsonElement actionEl)
    {
        var expectedModified = ReadNullableDateTimeOffset(actionEl, "expectedLastModifiedUtc");
        var destinationModified = ReadNullableDateTimeOffset(actionEl, "expectedDestinationLastModifiedUtc");
        if (expectedModified is { } leftModified && destinationModified is { } rightModified)
        {
            var leftUtc = leftModified.ToUniversalTime();
            var rightUtc = rightModified.ToUniversalTime();
            if (leftUtc > rightUtc)
                return ActionReason.NewerLeft;
            if (rightUtc > leftUtc)
                return ActionReason.NewerRight;
        }

        var expectedSize = ReadNullableLong(actionEl, "expectedSizeBytes");
        var destinationSize = ReadNullableLong(actionEl, "expectedDestinationSizeBytes");
        if (expectedSize is { } leftSize &&
            destinationSize is { } rightSize &&
            leftSize != rightSize)
        {
            return ActionReason.SizeDiffers;
        }

        var expectedChecksum = ReadNullableString(actionEl, "expectedChecksum");
        var destinationChecksum = ReadNullableString(actionEl, "expectedDestinationChecksum");
        if (!string.IsNullOrWhiteSpace(expectedChecksum) &&
            !string.IsNullOrWhiteSpace(destinationChecksum) &&
            !string.Equals(expectedChecksum, destinationChecksum, StringComparison.OrdinalIgnoreCase))
        {
            return ActionReason.HashDiffers;
        }

        return ActionReason.HashDiffers;
    }
}
