namespace AegisSync.Infrastructure;

// Each receipt binds one generated scratch file to its Windows object, revision and preparation.
// A suffix or a user-supplied path alone cannot establish cleanup authority.
public sealed class FileReviewArtifacts(WizardWorkspaceOptions workspace) : IReviewArtifacts
{
    private const string Suffix = ".aegis-review";
    private readonly string _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace.ResolveScratchFolder()));
    private static readonly JsonSerializerOptions MarkerOptions = new()
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    // Detect accidental changes to the binding, including a change to an explicitly standalone plan.
    // Cleanup still requires live reference checks and the exact Windows file identity.
    private sealed record Receipt(string Name, string Identity, string? TaskId, string Checksum)
    {
        public static Receipt Create(string name, string identity, string? taskId)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { name, identity, taskId });
            return new(name, identity, taskId, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
        }
    }
    private sealed record Owned(string Path, Receipt Receipt, string MarkerIdentity);

    public void Register(string path, string? taskId)
    {
        if (!IsScratchFile(_root, path) || taskId is not null && !EndpointJobLayout.IsSafeSegment(taskId))
            throw new InvalidDataException("A Review artifact must belong to the scratch workspace.");

        var receipt = Receipt.Create(Path.GetFileName(path), Identity(path), taskId);
        using var output = new FileStream(path + Suffix, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(output, receipt);
        output.Flush(flushToDisk: true);
    }

    public string? ReviewTask(string planPath)
    {
        if (!IsScratchFile(_root, planPath)) return null;
        if (!MaintenanceRecords.Exists(planPath + Suffix))
        {
            // Generated plans carry a timestamp prefix. Losing a receipt cannot turn one
            // into a standalone plan that another desktop is free to adopt.
            var name = Path.GetFileName(planPath);
            if (name.Length > 18 && name[18] == '-' && DateTime.TryParseExact(name[..18], "yyyyMMddTHHmmssfff",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
                throw new InvalidDataException("Review ownership is unavailable. Prepare the job again.");
            return null;
        }
        var entry = Read(planPath) ??
            throw new InvalidDataException($"The generated Review changed. Refresh before using '{planPath}'.");
        return entry.Receipt.TaskId;
    }

    public void LogClosure(string taskId, string reason, DateTimeOffset at)
    {
        var path = Path.Combine(workspace.TasksRoot, "review-history.jsonl");
        if (MaintenanceRecords.Exists(path)) _ = Identity(path);
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        JsonSerializer.Serialize(stream, new { taskId, reason, at });
        stream.WriteByte((byte)'\n');
        stream.Flush(flushToDisk: true);
    }

    public void Reclaim(IReadOnlySet<string> tasks, IReadOnlySet<string> protectedPlans, CancellationToken ct)
    {
        var entries = Inspect(_root, ct).ToArray();
        // A valid standalone receipt has no task to retire. It remains protected in its own right.
        var known = entries.Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in protectedPlans)
            if (IsScratchFile(_root, path) && !known.Contains(Path.GetFullPath(path)))
                throw new InvalidDataException($"Cannot establish ownership of referenced Review plan '{path}'.");
        // One referenced revision protects every import and sidecar from its preparation.
        var retained = entries.Where(file => protectedPlans.Contains(file.Path))
            .Select(file => file.Receipt.TaskId).ToHashSet(StringComparer.Ordinal);
        foreach (var file in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (file.Receipt.TaskId is not { } id || !tasks.Contains(id) || retained.Contains(id)) continue;
            SystemFileSystem.InspectSetupEntry(Entry(file.Path), file.Receipt.Identity);
            SystemFileSystem.InspectSetupEntry(Entry(file.Path + Suffix), file.MarkerIdentity);
        }
    }

    internal static IEnumerable<SetupDataResetPreviewItem> Preview(string root, CancellationToken ct)
    {
        foreach (var file in Inspect(root, ct))
        {
            yield return Entry(file.Path);
            yield return Entry(file.Path + Suffix);
        }
    }

    private static IEnumerable<Owned> Inspect(string root, CancellationToken ct)
    {
        if (!MaintenanceRecords.Exists(root, directory: true)) yield break;
        foreach (var marker in Directory.EnumerateFiles(root, "*" + Suffix))
        {
            ct.ThrowIfCancellationRequested();
            var path = marker[..^Suffix.Length];
            if (IsScratchFile(root, path) && Read(path) is { } file)
                yield return file;
        }
    }

    private static Owned? Read(string path)
    {
        var marker = path + Suffix;
        var markerIdentity = Identity(marker);
        try
        {
            using var input = File.OpenRead(marker);
            if (input.Length > 8192) return null;
            var receipt = JsonSerializer.Deserialize<Receipt>(input, MarkerOptions);
            if (receipt is null || receipt.Name != Path.GetFileName(path) ||
                receipt != Receipt.Create(receipt.Name, receipt.Identity, receipt.TaskId) ||
                receipt.TaskId is not null && !EndpointJobLayout.IsSafeSegment(receipt.TaskId) ||
                !MaintenanceRecords.Exists(path) || receipt.Identity != Identity(path)) return null;
            return new(path, receipt, markerIdentity);
        }
        catch (JsonException) { return null; }
    }

    private static bool IsScratchFile(string root, string path) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.TrimEndingDirectorySeparator(root),
            StringComparison.OrdinalIgnoreCase) &&
        (path.EndsWith(".plan.json", StringComparison.OrdinalIgnoreCase) ||
         path.EndsWith(".imported.manifest.jsonl", StringComparison.Ordinal) ||
         path.EndsWith(".review-inventory.json", StringComparison.Ordinal));

    private static SetupDataResetPreviewItem Entry(string path) => new(path, SetupDataResetPreviewItemKind.File);
    private static string Identity(string path) => SystemFileSystem.InspectSetupEntry(Entry(path));
}
