namespace AegisSync.Infrastructure;

// Identifies roots created by the application before full-root cleanup is considered.
public static class FileSystemSetupDataOwnershipMarkerStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static bool HasValidMarker(string root, SetupDataResetTargetKind kind)
    {
        if (string.IsNullOrWhiteSpace(root))
            return false;

        var markerPath = Path.Combine(root, SetupDataOwnershipMarker.FileName);
        if (!File.Exists(markerPath))
            return false;

        try
        {
            var document = JsonSerializer.Deserialize<MarkerDocument>(File.ReadAllText(markerPath), JsonOptions);
            var marker = document?.ToMarker();
            return marker?.IsValidFor(kind) == true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    public static bool EnsureCreatedOwnedRoot(
        string root,
        SetupDataResetTargetKind kind,
        string purpose,
        DateTimeOffset createdAt)
    {
        if (string.IsNullOrWhiteSpace(root) || Directory.Exists(root))
            return false;

        Directory.CreateDirectory(root);
        WriteMarker(root, kind, purpose, createdAt);
        return true;
    }

    public static void WriteMarker(
        string root,
        SetupDataResetTargetKind kind,
        string purpose,
        DateTimeOffset createdAt)
    {
        Directory.CreateDirectory(root);
        var marker = SetupDataOwnershipMarker.Create(kind, purpose, createdAt);
        var document = MarkerDocument.FromMarker(marker);
        var markerPath = Path.Combine(root, SetupDataOwnershipMarker.FileName);
        var tempPath = markerPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(document, JsonOptions));
            File.Move(tempPath, markerPath, overwrite: true);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }

    // Keeps marker document information together while file system setup data ownership marker store processes it.
    private sealed record MarkerDocument(
        string? SchemaVersion,
        string? Application,
        string? Category,
        string? Purpose,
        DateTimeOffset? CreatedAt)
    {
        public static MarkerDocument FromMarker(SetupDataOwnershipMarker marker) =>
            new(
                marker.SchemaVersion,
                marker.Application,
                marker.Category,
                marker.Purpose,
                marker.CreatedAt);

        public SetupDataOwnershipMarker? ToMarker()
        {
            if (SchemaVersion is null ||
                Application is null ||
                Category is null ||
                Purpose is null ||
                CreatedAt is null)
            {
                return null;
            }

            return new SetupDataOwnershipMarker(
                SchemaVersion,
                Application,
                Category,
                Purpose,
                CreatedAt.Value);
        }
    }
}
