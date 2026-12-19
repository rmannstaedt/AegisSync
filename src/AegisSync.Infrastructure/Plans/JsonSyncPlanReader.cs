namespace AegisSync.Infrastructure;

// Reads reviewed plan fields and rejects unsupported safety-sensitive values.
public sealed class JsonSyncPlanReader : ISyncPlanReader, IAdmissionPlanReader
{
    // Project the identifiers and earliest possible creation time. Processing the complete JSON stream rejects a second
    // identity after the actions array without constructing unrelated historical actions.
    private sealed record PlanIdentity(
        string? SchemaVersion, string? RunIdCandidate, string? JobDefinitionId, string? ReviewedFolderPairId,
        DateTimeOffset? GeneratedAt, string? LeftRoot, string? RightRoot);

    private static readonly JsonSerializerOptions IdentityOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false
    };

    internal Task<bool> MatchesHistoryAsync(
        string path, JobSummary job, CancellationToken ct, bool underAdmissionGate, Func<TimeSpan> readLimit) =>
        FileContention.RetryAsync(path, async () =>
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 4096, useAsync: true);
            var identity = await JsonSerializer.DeserializeAsync<PlanIdentity>(stream, IdentityOptions, ct);
            return identity is { SchemaVersion: SyncPlan.CurrentSchemaVersion or SyncPlan.TwoWaySchemaVersion } &&
                !string.IsNullOrWhiteSpace(identity.LeftRoot) && !string.IsNullOrWhiteSpace(identity.RightRoot) &&
                identity.GeneratedAt <= job.CreatedAt && identity.RunIdCandidate == job.RunId &&
                identity.JobDefinitionId == job.JobDefinitionId &&
                identity.ReviewedFolderPairId == job.FolderPairId;
        }, ct, underAdmissionGate: underAdmissionGate, readLimit: readLimit);

    public Task<SyncPlan> ReadForAdmissionAsync(string sourcePath, CancellationToken cancellationToken) =>
        ReadAsync(sourcePath, cancellationToken, underAdmissionGate: true);

    public Task<SyncPlan> ReadAsync(string sourcePath, CancellationToken cancellationToken = default) =>
        ReadAsync(sourcePath, cancellationToken, underAdmissionGate: false);

    internal Task<SyncPlan> ReadAsync(string sourcePath, CancellationToken cancellationToken, bool underAdmissionGate,
        TimeSpan? recordLimit = null, Func<TimeSpan>? readLimit = null) =>
        FileContention.RetryAsync(sourcePath, () => ReadCoreAsync(sourcePath, cancellationToken), cancellationToken,
            underAdmissionGate: underAdmissionGate, recordLimit: recordLimit, readLimit: readLimit);

    private static async Task<SyncPlan> ReadCoreAsync(string sourcePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4096,
            useAsync: true);

        // A second actions array or nested approval must never hide an earlier write.
        using var doc = await JsonDocument.ParseAsync(stream,
            new JsonDocumentOptions { AllowDuplicateProperties = false }, cancellationToken);
        var root = doc.RootElement;

        var schemaVersion = root.GetProperty("schemaVersion").GetString()!;
        if (schemaVersion is not (SyncPlan.CurrentSchemaVersion or SyncPlan.TwoWaySchemaVersion))
        {
            throw new NotSupportedException(
                $"Plan schemaVersion '{schemaVersion}' is not supported. Prepare and review the plan again.");
        }
        var leftEndpointId = ReadNullableString(root, "leftEndpointId");
        var rightEndpointId = ReadNullableString(root, "rightEndpointId");
        if (string.IsNullOrWhiteSpace(leftEndpointId) || string.IsNullOrWhiteSpace(rightEndpointId))
            throw new InvalidDataException("The plan has no endpoint binding. Prepare and review it again.");

        var twoWay = schemaVersion == SyncPlan.TwoWaySchemaVersion;
        var mode = StrictEnumParser.Parse<SyncMode>(root.GetProperty("syncMode").GetString(), "syncMode");
        if (twoWay != (mode == SyncMode.TwoWay))
            throw new InvalidDataException($"Sync mode '{mode}' cannot be executed from plan schema '{schemaVersion}'. Prepare the pair again.");

        var actions = new List<SyncAction>();
        foreach (var actionEl in root.GetProperty("actions").EnumerateArray())
        {
            var actionId = actionEl.GetProperty("actionId").GetString()!;
            EndpointJobLayout.EnsureSafeSegment(actionId);
            var relativePath = actionEl.GetProperty("relativePath").GetString()!;
            var review = ReadReview<TwoWayActionReview>(actionEl, twoWay);
            actions.Add(new SyncAction
            {
                ActionId = actionId,
                RelativePath = relativePath == "." && review?.IsDirectory == true
                    ? RelativeFilePath.ConfiguredRoot : RelativeFilePath.Parse(relativePath),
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
                Message = ReadNullableString(actionEl, "message"),
                TwoWayReview = review
            });
        }

        var runIdCandidate = root.GetProperty("runIdCandidate").GetString()!;
        EndpointJobLayout.EnsureSafeSegment(runIdCandidate);

        return new SyncPlan
        {
            SchemaVersion = schemaVersion,
            RunIdCandidate = runIdCandidate,
            LeftRoot = ReadRequiredRoot(root, "leftRoot"),
            RightRoot = ReadRequiredRoot(root, "rightRoot"),
            LeftEndpointId = leftEndpointId,
            RightEndpointId = rightEndpointId,
            EndpointPathRevision = ReadNullableString(root, "endpointPathRevision"),
            JobDefinitionId = ReadNullableString(root, "jobDefinitionId"),
            ReviewedFolderPairId = ReadNullableString(root, "reviewedFolderPairId"),
            MetadataOnlyRemovals = root.TryGetProperty("metadataOnlyRemovals", out var metadataOnly) && metadataOnly.GetBoolean(),
            ReviewedDeletePolicy = ReadNullableString(root, "reviewedDeletePolicy") is { } policy
                ? StrictEnumParser.Parse<DeletePolicy>(policy, "reviewedDeletePolicy") : null,
            SyncMode = mode,
            CompareMode = StrictEnumParser.Parse<CompareMode>(root.GetProperty("compareMode").GetString(), "compareMode"),
            GeneratedAt = root.GetProperty("generatedAt").GetDateTimeOffset(),
            Actions = actions,
            TwoWayReview = ReadReview<TwoWayReview>(root, twoWay)
        };
    }

    private static string ReadRequiredRoot(JsonElement root, string name)
    {
        var path = ReadNullableString(root, name);
        return !string.IsNullOrWhiteSpace(path) ? path :
            throw new InvalidDataException($"The plan has no valid '{name}'. Prepare the pair again.");
    }

    private static readonly JsonSerializerOptions ReviewOptions = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    private static T? ReadReview<T>(JsonElement element, bool required) where T : class
    {
        if (!element.TryGetProperty("twoWayReview", out var review) || review.ValueKind == JsonValueKind.Null)
            return required ? throw new InvalidDataException("The two-way Review evidence is missing.") : null;
        if (!required)
            throw new InvalidDataException("Two-way Review evidence cannot be used with a one-way plan.");
        // Nullable annotations alone cannot protect the plan revision writer
        // from null strings or list entries in an older or damaged artifact.
        var evidence = review.Deserialize<T>(ReviewOptions);
        if (evidence is null || evidence is TwoWayActionReview { ObservationRevision: null } ||
            evidence is TwoWayReview plan && (plan.SnapshotId is null || plan.RootRevision is null ||
                plan.Resolutions is null || plan.Resolutions.Any(item => item?.Path is null)))
            throw new InvalidDataException("Invalid two-way Review evidence.");
        return evidence;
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
