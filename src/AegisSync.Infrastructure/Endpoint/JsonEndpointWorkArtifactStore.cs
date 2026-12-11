namespace AegisSync.Infrastructure;

public sealed class JsonEndpointWorkArtifactStore : IEndpointWorkArtifactStore
{
    private readonly object _activityGate = new();

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };
    private static readonly JsonSerializerOptions ActivityLineOptions = new()
    {
        WriteIndented = false,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public EndpointRequestStamp? GetRequestStamp(string path)
    {
        var file = new FileInfo(path);
        var identity = new SystemFileSystem().TryGetFileIdentity(path);
        return file.Exists && identity is not null ? new(identity, file.Length, file.LastWriteTimeUtc) : null;
    }

    public async Task WriteRequestAsync(
        EndpointWorkRequest request,
        string path,
        CancellationToken cancellationToken = default) =>
        await WriteJsonAtomicAsync(path, RequestDto(request.Validate()), cancellationToken, flushToDisk: true);

    public async Task<EndpointWorkRequest> ReadRequestAsync(string path, CancellationToken cancellationToken = default)
    {
        using var doc = await ReadDocumentAsync(path, cancellationToken);
        var root = doc.RootElement;
        EnsureSchema(root, "Endpoint work request");

        var request = new EndpointWorkRequest
        {
            SchemaVersion = ReadSchema(root),
            OperationId = EndpointOperationId.Parse(root.GetProperty("operationId").GetString()!),
            OrchestratorId = OrchestratorIdentity.Parse(root.GetProperty("orchestratorId").GetString()!),
            EndpointId = EndpointIdentity.Parse(root.GetProperty("endpointId").GetString()!),
            OperationKind = Enum.Parse<EndpointOperationKind>(root.GetProperty("operationKind").GetString()!, ignoreCase: true),
            RunId = ReadNullableString(root, "runId"),
            Side = ReadNullableEnum<EndpointSide>(root, "side"),
            SourceEndpointId = ReadNullableEndpointIdentity(root, "sourceEndpointId"),
            DestinationEndpointId = ReadNullableEndpointIdentity(root, "destinationEndpointId"),
            SourceSide = ReadNullableEnum<EndpointSide>(root, "sourceSide"),
            DestinationSide = ReadNullableEnum<EndpointSide>(root, "destinationSide"),
            FolderPairId = ReadNullableString(root, "folderPairId"),
            RootPath = ReadNullableString(root, "rootPath"),
            ControlMode = ReadNullableEnum<JobControlMode>(root, "controlMode"),
            ControlRevision = ReadNullableLong(root, "controlRevision"),
            AllowMissingAsEmpty = ReadNullableBool(root, "allowMissingAsEmpty") ?? false,
            ComputeHash = ReadNullableBool(root, "computeHash") ?? true,
            HashRelativePaths = ReadNullableStringArray(root, "hashRelativePaths"),
            SourcePath = ReadNullableString(root, "sourcePath"),
            DestinationPath = ReadNullableString(root, "destinationPath"),
            StagedPayloadPath = ReadNullableString(root, "stagedPayloadPath"),
            ExpectedSizeBytes = ReadNullableLong(root, "expectedSizeBytes"),
            ExpectedLastModifiedUtc = ReadNullableDateTimeOffset(root, "expectedLastModifiedUtc"),
            ExpectedChecksum = ReadNullableString(root, "expectedChecksum"),
            ExpectedChecksumAlgorithm = ReadNullableString(root, "expectedChecksumAlgorithm") ?? "SHA-256",
            FinalizationMode = ReadNullableEnum<FinalizationMode>(root, "finalizationMode"),
            ExpectedDestinationSizeBytes = ReadNullableLong(root, "expectedDestinationSizeBytes"),
            ExpectedDestinationLastModifiedUtc = ReadNullableDateTimeOffset(root, "expectedDestinationLastModifiedUtc"),
            Items = ReadItems(root),
            RequestedAt = root.GetProperty("requestedAt").GetDateTimeOffset(),
            Authorization = ReadAuthorization(root)
        };

        return request.Validate();
    }

    public async Task WriteProgressAsync(
        EndpointWorkProgress progress,
        string path,
        CancellationToken cancellationToken = default) =>
        await WriteJsonAtomicAsync(path, ProgressDto(progress.Validate()), cancellationToken);

    public async Task<EndpointWorkProgress> ReadProgressAsync(string path, CancellationToken cancellationToken = default)
    {
        using var doc = await ReadDocumentAsync(path, cancellationToken);
        var root = doc.RootElement;
        EnsureSchema(root, "Endpoint work progress");

        return new EndpointWorkProgress
        {
            SchemaVersion = ReadSchema(root),
            OperationId = EndpointOperationId.Parse(root.GetProperty("operationId").GetString()!),
            EndpointId = EndpointIdentity.Parse(root.GetProperty("endpointId").GetString()!),
            Status = Enum.Parse<EndpointOperationStatus>(root.GetProperty("status").GetString()!, ignoreCase: true),
            SequenceNumber = root.GetProperty("sequenceNumber").GetInt64(),
            FilesDiscovered = ReadNullableLong(root, "filesDiscovered") ?? 0,
            FilesProcessed = ReadNullableLong(root, "filesProcessed") ?? 0,
            BytesProcessed = ReadNullableLong(root, "bytesProcessed") ?? 0,
            TotalBytesExpected = ReadNullableLong(root, "totalBytesExpected"),
            CurrentActionId = ReadNullableString(root, "currentActionId"),
            CurrentPath = ReadNullableString(root, "currentPath"),
            Message = ReadNullableString(root, "message"),
            Items = ReadResultItems(root),
            UpdatedAt = root.GetProperty("updatedAt").GetDateTimeOffset(),
            WorkerTiming = ReadWorkerTiming(root)
        }.Validate();
    }

    private static EndpointWorkerTiming? ReadWorkerTiming(JsonElement root)
    {
        try
        {
            return root.TryGetProperty("workerTiming", out var value)
                ? value.Deserialize<EndpointWorkerTiming>(Options)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public Task AppendActivityAsync(
        EndpointWorkActivity activity,
        string path,
        CancellationToken cancellationToken = default)
    {
        activity = activity.Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var json = JsonSerializer.Serialize(ActivityDto(activity), ActivityLineOptions);
        lock (_activityGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = new FileStream(
                path,
                FileMode.Append,
                FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 4096,
                useAsync: true);
            using var writer = new StreamWriter(stream);
            writer.WriteLine(json);
            writer.Flush();
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<EndpointWorkActivity>> ReadActivityAsync(
        string path,
        long afterSequenceNumber,
        CancellationToken cancellationToken = default)
    {
        lock (_activityGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(path))
                return Task.FromResult<IReadOnlyList<EndpointWorkActivity>>([]);

            var rows = new List<EndpointWorkActivity>();
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 4096,
                useAsync: true);
            using var reader = new StreamReader(stream);
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
                lines.Add(line);

            for (var index = 0; index < lines.Count; index++)
            {
                var line = lines[index];
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                JsonDocument doc;
                try
                {
                    doc = JsonDocument.Parse(line);
                }
                catch (JsonException) when (index == lines.Count - 1)
                {
                    continue;
                }

                using (doc)
                {
                    var root = doc.RootElement;
                    EnsureSchema(root, "Endpoint work activity");
                    var sequence = root.GetProperty("sequenceNumber").GetInt64();
                    if (sequence <= afterSequenceNumber)
                        continue;

                    rows.Add(new EndpointWorkActivity
                    {
                        SchemaVersion = ReadSchema(root),
                        OperationId = EndpointOperationId.Parse(root.GetProperty("operationId").GetString()!),
                        EndpointId = EndpointIdentity.Parse(root.GetProperty("endpointId").GetString()!),
                        SequenceNumber = sequence,
                        RelativePath = root.GetProperty("relativePath").GetString()!,
                        State = root.GetProperty("state").GetString()!,
                        Message = ReadNullableString(root, "message"),
                        Timestamp = root.GetProperty("timestamp").GetDateTimeOffset()
                    }.Validate());
                }
            }

            return Task.FromResult<IReadOnlyList<EndpointWorkActivity>>(
                rows.OrderBy(row => row.SequenceNumber).ToArray());
        }
    }

    public async Task WriteResultAsync(
        EndpointWorkResult result,
        string path,
        CancellationToken cancellationToken = default) =>
        await WriteJsonAtomicAsync(path, ResultDto(result.Validate()), cancellationToken);

    public bool ResultExists(string path) => File.Exists(path);

    public async Task<EndpointWorkResult> ReadResultAsync(string path, CancellationToken cancellationToken = default)
    {
        using var doc = await ReadDocumentAsync(path, cancellationToken);
        var root = doc.RootElement;
        EnsureSchema(root, "Endpoint work result");

        return new EndpointWorkResult
        {
            SchemaVersion = ReadSchema(root),
            OperationId = EndpointOperationId.Parse(root.GetProperty("operationId").GetString()!),
            EndpointId = EndpointIdentity.Parse(root.GetProperty("endpointId").GetString()!),
            Status = Enum.Parse<EndpointOperationStatus>(root.GetProperty("status").GetString()!, ignoreCase: true),
            CompletedAt = root.GetProperty("completedAt").GetDateTimeOffset(),
            FailureKind = ReadNullableEnum<EndpointFailureKind>(root, "failureKind"),
            Message = ReadNullableString(root, "message"),
            ManifestPath = ReadNullableString(root, "manifestPath"),
            FileCount = ReadNullableInt(root, "fileCount"),
            ErrorCount = ReadNullableInt(root, "errorCount"),
            TotalBytes = ReadNullableLong(root, "totalBytes"),
            ExpectedChecksum = ReadNullableString(root, "expectedChecksum"),
            ActualChecksum = ReadNullableString(root, "actualChecksum"),
            ChecksumAlgorithm = ReadNullableString(root, "checksumAlgorithm"),
            FinalSizeBytes = ReadNullableLong(root, "finalSizeBytes"),
            Items = ReadResultItems(root)
        }.Validate();
    }

    public async Task WriteItemStateAsync(
        EndpointWorkItemState state,
        string path,
        CancellationToken cancellationToken = default) =>
        await WriteJsonAtomicAsync(path, ItemStateDto(state.Validate()), cancellationToken);

    public async Task<EndpointWorkItemState?> TryReadItemStateAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
            return null;

        return await ReadItemStateAsync(path, cancellationToken);
    }

    public async Task<IReadOnlyList<EndpointWorkItemState>> ReadItemStatesAsync(
        string directory,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(directory))
            return [];

        var states = new List<EndpointWorkItemState>();
        foreach (var path in Directory
            .EnumerateFiles(directory, "*.endpoint-item-state.json", SearchOption.TopDirectoryOnly)
            .Order(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            states.Add(await ReadItemStateAsync(path, cancellationToken));
        }

        return states;
    }

    public async Task WriteSourceProofAsync(
        EndpointSourceProof proof,
        string path,
        CancellationToken cancellationToken = default) =>
        await WriteJsonAtomicAsync(path, SourceProofDto(proof.Validate()), cancellationToken);

    public async Task<EndpointSourceProof?> TryReadSourceProofAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
            return null;

        using var doc = await ReadDocumentAsync(path, cancellationToken);
        var root = doc.RootElement;
        EnsureSchema(root, "Endpoint source proof");

        return new EndpointSourceProof
        {
            SchemaVersion = ReadSchema(root),
            OperationId = EndpointOperationId.Parse(root.GetProperty("operationId").GetString()!),
            RunId = root.GetProperty("runId").GetString()!,
            ActionId = root.GetProperty("actionId").GetString()!,
            RelativePath = root.GetProperty("relativePath").GetString()!,
            SourceSide = Enum.Parse<EndpointSide>(root.GetProperty("sourceSide").GetString()!, ignoreCase: true),
            DestinationSide = Enum.Parse<EndpointSide>(root.GetProperty("destinationSide").GetString()!, ignoreCase: true),
            SourceEndpointId = EndpointIdentity.Parse(root.GetProperty("sourceEndpointId").GetString()!),
            DestinationEndpointId = EndpointIdentity.Parse(root.GetProperty("destinationEndpointId").GetString()!),
            StagedPayloadPath = root.GetProperty("stagedPayloadPath").GetString()!,
            FinalDestinationPath = root.GetProperty("finalDestinationPath").GetString()!,
            FinalSizeBytes = root.GetProperty("finalSizeBytes").GetInt64(),
            Checksum = root.GetProperty("checksum").GetString()!,
            ChecksumAlgorithm = root.GetProperty("checksumAlgorithm").GetString()!,
            ExpectedSourceSizeBytes = root.GetProperty("expectedSourceSizeBytes").GetInt64(),
            ExpectedSourceLastModifiedUtc = root.GetProperty("expectedSourceLastModifiedUtc").GetDateTimeOffset(),
            FinalizationMode = Enum.Parse<FinalizationMode>(root.GetProperty("finalizationMode").GetString()!, ignoreCase: true),
            CreatedAt = root.GetProperty("createdAt").GetDateTimeOffset()
        }.Validate();
    }

    public async Task WriteOwnershipMarkerAsync(
        EndpointWorkOwnershipMarker marker,
        string path,
        CancellationToken cancellationToken = default) =>
        await WriteJsonAtomicAsync(path, OwnershipDto(marker.Validate()), cancellationToken);

    public async Task<EndpointWorkOwnershipMarker> ReadOwnershipMarkerAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        using var doc = await ReadDocumentAsync(path, cancellationToken);
        var root = doc.RootElement;
        EnsureSchema(root, "Endpoint work ownership marker");

        return new EndpointWorkOwnershipMarker
        {
            SchemaVersion = ReadSchema(root),
            Owner = Enum.Parse<EndpointWorkArtifactOwner>(root.GetProperty("owner").GetString()!, ignoreCase: true),
            OwnerId = root.GetProperty("ownerId").GetString()!,
            Purpose = root.GetProperty("purpose").GetString()!,
            CreatedAt = root.GetProperty("createdAt").GetDateTimeOffset()
        }.Validate();
    }

    private static async Task<EndpointWorkItemState> ReadItemStateAsync(
        string path,
        CancellationToken cancellationToken)
    {
        using var doc = await ReadDocumentAsync(path, cancellationToken);
        var root = doc.RootElement;
        EnsureSchema(root, "Endpoint item state");

        return new EndpointWorkItemState
        {
            SchemaVersion = ReadSchema(root),
            OperationId = EndpointOperationId.Parse(root.GetProperty("operationId").GetString()!),
            EndpointId = EndpointIdentity.Parse(root.GetProperty("endpointId").GetString()!),
            RunId = root.GetProperty("runId").GetString()!,
            ActionId = root.GetProperty("actionId").GetString()!,
            RelativePath = root.GetProperty("relativePath").GetString()!,
            SourceSide = Enum.Parse<EndpointSide>(root.GetProperty("sourceSide").GetString()!, ignoreCase: true),
            DestinationSide = Enum.Parse<EndpointSide>(root.GetProperty("destinationSide").GetString()!, ignoreCase: true),
            Status = Enum.Parse<EndpointWorkItemStatus>(root.GetProperty("status").GetString()!, ignoreCase: true),
            AttemptCount = ReadNullableInt(root, "attemptCount") ?? 0,
            LastFailureKind = ReadNullableEnum<EndpointFailureKind>(root, "lastFailureKind"),
            LastFailureMessage = ReadNullableString(root, "lastFailureMessage"),
            SourceProofPath = ReadNullableString(root, "sourceProofPath"),
            StagedPayloadPath = ReadNullableString(root, "stagedPayloadPath"),
            FinalDestinationPath = ReadNullableString(root, "finalDestinationPath"),
            ExpectedChecksum = ReadNullableString(root, "expectedChecksum"),
            ActualChecksum = ReadNullableString(root, "actualChecksum"),
            ChecksumAlgorithm = ReadNullableString(root, "checksumAlgorithm"),
            FinalSizeBytes = ReadNullableLong(root, "finalSizeBytes"),
            UpdatedAt = root.GetProperty("updatedAt").GetDateTimeOffset()
        }.Validate();
    }

    public async Task<EndpointDestinationCursor?> ReadDestinationCursorAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            using var document = await ReadDocumentAsync(path, cancellationToken);
            return document.Deserialize<EndpointDestinationCursor>(Options);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return null;
        }
    }

    public Task WriteDestinationCursorAsync(
        EndpointDestinationCursor cursor, string path, CancellationToken cancellationToken) =>
        WriteJsonAtomicAsync(path, cursor, cancellationToken);

    public Task WriteFinalizationIntentAsync(
        EndpointFinalizationIntent intent, string path, CancellationToken cancellationToken) =>
        WriteJsonAtomicAsync(path, intent, cancellationToken, flushToDisk: true);

    public async Task<EndpointFinalizationIntent?> TryReadFinalizationIntentAsync(
        string path, CancellationToken cancellationToken)
    {
        try
        {
            using var document = await ReadDocumentAsync(path, cancellationToken);
            return document.Deserialize<EndpointFinalizationIntent>(Options)
                ?? throw new InvalidDataException("Finalization intent is empty.");
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static async Task<JsonDocument> ReadDocumentAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            useAsync: true);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private static async Task WriteJsonAtomicAsync(
        string path, object dto, CancellationToken cancellationToken, bool flushToDisk = false)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var tempPath = path + ".tmp";
        await using (var stream = new FileStream(
            tempPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            useAsync: true))
        {
            await JsonSerializer.SerializeAsync(stream, dto, Options, cancellationToken);
            await stream.FlushAsync(cancellationToken);
            if (flushToDisk)
                stream.Flush(flushToDisk: true);
        }

        // On Windows an open reader can block move-with-overwrite even when it shares deletes.
        if (File.Exists(path))
            File.Replace(tempPath, path, destinationBackupFileName: null);
        else
            File.Move(tempPath, path);
    }

    private static void EnsureSchema(JsonElement root, string artifactKind)
    {
        var schemaVersion = ReadSchema(root);
        if (!string.Equals(schemaVersion, EndpointWorkRequest.CurrentSchemaVersion, StringComparison.Ordinal))
            throw new NotSupportedException($"{artifactKind} schemaVersion '{schemaVersion}' not supported.");
    }

    private static string ReadSchema(JsonElement root) =>
        root.TryGetProperty("schemaVersion", out var sv) ? sv.GetString() ?? "1" : "1";

    private static EndpointWorkAuthorization? ReadAuthorization(JsonElement root)
    {
        if (!root.TryGetProperty("authorization", out var auth) ||
            auth.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return new EndpointWorkAuthorization
        {
            OrchestratorId = auth.GetProperty("orchestratorId").GetString()!,
            EndpointId = auth.GetProperty("endpointId").GetString()!,
            KeyId = auth.GetProperty("keyId").GetString()!,
            Algorithm = ReadNullableString(auth, "algorithm") ?? HmacEndpointWorkTrustService.DefaultAlgorithm,
            Signature = auth.GetProperty("signature").GetString()!
        };
    }

    private static EndpointIdentity? ReadNullableEndpointIdentity(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var el) && el.ValueKind != JsonValueKind.Null
            ? EndpointIdentity.Parse(el.GetString()!)
            : null;

    private static string? ReadNullableString(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var el) && el.ValueKind != JsonValueKind.Null
            ? el.GetString()
            : null;

    private static IReadOnlyList<string>? ReadNullableStringArray(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;

        return el.EnumerateArray()
            .Select(item => item.GetString() ?? "")
            .ToArray();
    }

    private static long? ReadNullableLong(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var el) && el.ValueKind != JsonValueKind.Null
            ? el.GetInt64()
            : null;

    private static int? ReadNullableInt(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var el) && el.ValueKind != JsonValueKind.Null
            ? el.GetInt32()
            : null;

    private static bool? ReadNullableBool(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var el) && el.ValueKind != JsonValueKind.Null
            ? el.GetBoolean()
            : null;

    private static DateTimeOffset? ReadNullableDateTimeOffset(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var el) && el.ValueKind != JsonValueKind.Null
            ? el.GetDateTimeOffset()
            : null;

    private static T? ReadNullableEnum<T>(JsonElement parent, string name)
        where T : struct, Enum =>
        parent.TryGetProperty(name, out var el) && el.ValueKind != JsonValueKind.Null
            ? Enum.Parse<T>(el.GetString()!, ignoreCase: true)
            : null;

    private static IReadOnlyList<EndpointWorkItem>? ReadItems(JsonElement parent)
    {
        if (!parent.TryGetProperty("items", out var el) || el.ValueKind == JsonValueKind.Null)
            return null;

        return el.EnumerateArray().Select(item => new EndpointWorkItem
        {
            ActionId = item.GetProperty("actionId").GetString()!,
            RelativePath = item.GetProperty("relativePath").GetString()!,
            SourceSide = ReadNullableEnum<EndpointSide>(item, "sourceSide"),
            DestinationSide = ReadNullableEnum<EndpointSide>(item, "destinationSide"),
            SourcePath = ReadNullableString(item, "sourcePath"),
            DestinationPath = ReadNullableString(item, "destinationPath"),
            StagedPayloadPath = ReadNullableString(item, "stagedPayloadPath"),
            SourceProofPath = ReadNullableString(item, "sourceProofPath"),
            ExpectedSizeBytes = ReadNullableLong(item, "expectedSizeBytes"),
            ExpectedLastModifiedUtc = ReadNullableDateTimeOffset(item, "expectedLastModifiedUtc"),
            ExpectedChecksum = ReadNullableString(item, "expectedChecksum"),
            ExpectedChecksumAlgorithm = ReadNullableString(item, "expectedChecksumAlgorithm") ?? "SHA-256",
            FinalizationMode = ReadNullableEnum<FinalizationMode>(item, "finalizationMode"),
            ExpectedDestinationSizeBytes = ReadNullableLong(item, "expectedDestinationSizeBytes"),
            ExpectedDestinationLastModifiedUtc = ReadNullableDateTimeOffset(item, "expectedDestinationLastModifiedUtc")
        }).ToArray();
    }

    private static IReadOnlyList<EndpointWorkResultItem>? ReadResultItems(JsonElement parent)
    {
        if (!parent.TryGetProperty("items", out var el) || el.ValueKind == JsonValueKind.Null)
            return null;

        return el.EnumerateArray().Select(item => new EndpointWorkResultItem
        {
            ActionId = item.GetProperty("actionId").GetString()!,
            RelativePath = item.GetProperty("relativePath").GetString()!,
            Status = Enum.Parse<EndpointOperationStatus>(item.GetProperty("status").GetString()!, ignoreCase: true),
            AttemptCount = ReadNullableInt(item, "attemptCount"),
            FailureKind = ReadNullableEnum<EndpointFailureKind>(item, "failureKind"),
            Message = ReadNullableString(item, "message"),
            StagedPayloadPath = ReadNullableString(item, "stagedPayloadPath"),
            DestinationPath = ReadNullableString(item, "destinationPath"),
            ExpectedChecksum = ReadNullableString(item, "expectedChecksum"),
            ActualChecksum = ReadNullableString(item, "actualChecksum"),
            ChecksumAlgorithm = ReadNullableString(item, "checksumAlgorithm"),
            FinalSizeBytes = ReadNullableLong(item, "finalSizeBytes")
        }).ToArray();
    }

    private static object RequestDto(EndpointWorkRequest request) => new
    {
        schemaVersion = request.SchemaVersion,
        operationId = request.OperationId.Value,
        orchestratorId = request.OrchestratorId.Value,
        endpointId = request.EndpointId.Value,
        operationKind = request.OperationKind.ToString(),
        runId = request.RunId,
        side = request.Side?.ToString(),
        sourceEndpointId = request.SourceEndpointId?.Value,
        destinationEndpointId = request.DestinationEndpointId?.Value,
        sourceSide = request.SourceSide?.ToString(),
        destinationSide = request.DestinationSide?.ToString(),
        folderPairId = request.FolderPairId,
        rootPath = request.RootPath,
        controlMode = request.ControlMode?.ToString(),
        controlRevision = request.ControlRevision,
        allowMissingAsEmpty = request.AllowMissingAsEmpty,
        computeHash = request.ComputeHash,
        hashRelativePaths = request.HashRelativePaths,
        sourcePath = request.SourcePath,
        destinationPath = request.DestinationPath,
        stagedPayloadPath = request.StagedPayloadPath,
        expectedSizeBytes = request.ExpectedSizeBytes,
        expectedLastModifiedUtc = request.ExpectedLastModifiedUtc,
        expectedChecksum = request.ExpectedChecksum,
        expectedChecksumAlgorithm = request.ExpectedChecksumAlgorithm,
        finalizationMode = request.FinalizationMode?.ToString(),
        expectedDestinationSizeBytes = request.ExpectedDestinationSizeBytes,
        expectedDestinationLastModifiedUtc = request.ExpectedDestinationLastModifiedUtc,
        items = request.Items?.Select(ItemDto).ToArray(),
        requestedAt = request.RequestedAt,
        authorization = request.Authorization is null
            ? null
            : new
            {
                orchestratorId = request.Authorization.OrchestratorId,
                endpointId = request.Authorization.EndpointId,
                keyId = request.Authorization.KeyId,
                algorithm = request.Authorization.Algorithm,
                signature = request.Authorization.Signature
            }
    };

    private static object ItemDto(EndpointWorkItem item) => new
    {
        actionId = item.ActionId,
        relativePath = item.RelativePath,
        sourceSide = item.SourceSide?.ToString(),
        destinationSide = item.DestinationSide?.ToString(),
        sourcePath = item.SourcePath,
        destinationPath = item.DestinationPath,
        stagedPayloadPath = item.StagedPayloadPath,
        sourceProofPath = item.SourceProofPath,
        expectedSizeBytes = item.ExpectedSizeBytes,
        expectedLastModifiedUtc = item.ExpectedLastModifiedUtc,
        expectedChecksum = item.ExpectedChecksum,
        expectedChecksumAlgorithm = item.ExpectedChecksumAlgorithm,
        finalizationMode = item.FinalizationMode?.ToString(),
        expectedDestinationSizeBytes = item.ExpectedDestinationSizeBytes,
        expectedDestinationLastModifiedUtc = item.ExpectedDestinationLastModifiedUtc
    };

    private static object ProgressDto(EndpointWorkProgress progress) => new
    {
        schemaVersion = progress.SchemaVersion,
        operationId = progress.OperationId.Value,
        endpointId = progress.EndpointId.Value,
        status = progress.Status.ToString(),
        sequenceNumber = progress.SequenceNumber,
        filesDiscovered = progress.FilesDiscovered,
        filesProcessed = progress.FilesProcessed,
        bytesProcessed = progress.BytesProcessed,
        totalBytesExpected = progress.TotalBytesExpected,
        currentActionId = progress.CurrentActionId,
        currentPath = progress.CurrentPath,
        message = progress.Message,
        items = progress.Items?.Select(ResultItemDto).ToArray(),
        workerTiming = progress.WorkerTiming,
        updatedAt = progress.UpdatedAt
    };

    private static object ActivityDto(EndpointWorkActivity activity) => new
    {
        schemaVersion = activity.SchemaVersion,
        operationId = activity.OperationId.Value,
        endpointId = activity.EndpointId.Value,
        sequenceNumber = activity.SequenceNumber,
        relativePath = activity.RelativePath,
        state = activity.State,
        message = activity.Message,
        timestamp = activity.Timestamp
    };

    private static object ItemStateDto(EndpointWorkItemState state) => new
    {
        schemaVersion = state.SchemaVersion,
        operationId = state.OperationId.Value,
        endpointId = state.EndpointId.Value,
        runId = state.RunId,
        actionId = state.ActionId,
        relativePath = state.RelativePath,
        sourceSide = state.SourceSide.ToString(),
        destinationSide = state.DestinationSide.ToString(),
        status = state.Status.ToString(),
        attemptCount = state.AttemptCount,
        lastFailureKind = state.LastFailureKind?.ToString(),
        lastFailureMessage = state.LastFailureMessage,
        sourceProofPath = state.SourceProofPath,
        stagedPayloadPath = state.StagedPayloadPath,
        finalDestinationPath = state.FinalDestinationPath,
        expectedChecksum = state.ExpectedChecksum,
        actualChecksum = state.ActualChecksum,
        checksumAlgorithm = state.ChecksumAlgorithm,
        finalSizeBytes = state.FinalSizeBytes,
        updatedAt = state.UpdatedAt
    };

    private static object SourceProofDto(EndpointSourceProof proof) => new
    {
        schemaVersion = proof.SchemaVersion,
        operationId = proof.OperationId.Value,
        runId = proof.RunId,
        actionId = proof.ActionId,
        relativePath = proof.RelativePath,
        sourceSide = proof.SourceSide.ToString(),
        destinationSide = proof.DestinationSide.ToString(),
        sourceEndpointId = proof.SourceEndpointId.Value,
        destinationEndpointId = proof.DestinationEndpointId.Value,
        stagedPayloadPath = proof.StagedPayloadPath,
        finalDestinationPath = proof.FinalDestinationPath,
        finalSizeBytes = proof.FinalSizeBytes,
        checksum = proof.Checksum,
        checksumAlgorithm = proof.ChecksumAlgorithm,
        expectedSourceSizeBytes = proof.ExpectedSourceSizeBytes,
        expectedSourceLastModifiedUtc = proof.ExpectedSourceLastModifiedUtc,
        finalizationMode = proof.FinalizationMode.ToString(),
        createdAt = proof.CreatedAt
    };

    private static object ResultDto(EndpointWorkResult result) => new
    {
        schemaVersion = result.SchemaVersion,
        operationId = result.OperationId.Value,
        endpointId = result.EndpointId.Value,
        status = result.Status.ToString(),
        completedAt = result.CompletedAt,
        failureKind = result.FailureKind?.ToString(),
        message = result.Message,
        manifestPath = result.ManifestPath,
        fileCount = result.FileCount,
        errorCount = result.ErrorCount,
        totalBytes = result.TotalBytes,
        expectedChecksum = result.ExpectedChecksum,
        actualChecksum = result.ActualChecksum,
        checksumAlgorithm = result.ChecksumAlgorithm,
        finalSizeBytes = result.FinalSizeBytes,
        items = result.Items?.Select(ResultItemDto).ToArray()
    };

    private static object ResultItemDto(EndpointWorkResultItem item) => new
    {
        actionId = item.ActionId,
        relativePath = item.RelativePath,
        status = item.Status.ToString(),
        failureKind = item.FailureKind?.ToString(),
        message = item.Message,
        stagedPayloadPath = item.StagedPayloadPath,
        destinationPath = item.DestinationPath,
        expectedChecksum = item.ExpectedChecksum,
        actualChecksum = item.ActualChecksum,
        checksumAlgorithm = item.ChecksumAlgorithm,
        attemptCount = item.AttemptCount,
        finalSizeBytes = item.FinalSizeBytes
    };

    private static object OwnershipDto(EndpointWorkOwnershipMarker marker) => new
    {
        schemaVersion = marker.SchemaVersion,
        owner = marker.Owner.ToString(),
        ownerId = marker.OwnerId,
        purpose = marker.Purpose,
        createdAt = marker.CreatedAt
    };
}
