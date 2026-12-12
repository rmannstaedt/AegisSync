namespace AegisSync.Infrastructure;

// Persists bounded performance observations independently of job evidence.
public sealed class JsonPerformanceHistoryStore : IPerformanceHistoryStore
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> WriteLocks =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly string _profilesFolder;
    private readonly string _performanceFolder;
    private readonly IClock _clock;

    public JsonPerformanceHistoryStore(string profilesFolder, IClock clock)
    {
        if (string.IsNullOrWhiteSpace(profilesFolder))
            throw new ArgumentException("Profiles folder is required for performance history storage.", nameof(profilesFolder));

        _profilesFolder = profilesFolder;
        _performanceFolder = Path.Combine(_profilesFolder, "performance");
        _clock = clock;
    }

    public async Task<PerformanceHistoryRecord?> TryLoadAsync(
        PerformanceHistoryKey key,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);

        var document = await ReadDocumentOrNullAsync(PathFor(key.ProfileId), cancellationToken);
        return document?.Records.FirstOrDefault(r => r.Key == key);
    }

    public async Task SaveObservationAsync(
        PerformanceObservation observation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(observation);

        var path = PathFor(observation.Key.ProfileId);
        var gate = WriteLocks.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(_performanceFolder);

            var document = await ReadDocumentOrNullAsync(path, cancellationToken) ??
                           EmptyDocument(observation.Key.ProfileId);
            var records = document.Records.ToList();
            var existingIndex = records.FindIndex(r => r.Key == observation.Key);
            var existing = existingIndex >= 0 ? records[existingIndex] : null;
            var updatedRecord = PerformanceHistoryPolicy.ApplyObservation(
                existing,
                observation,
                _clock.UtcNow);

            if (updatedRecord is null)
                return;

            if (existingIndex >= 0)
                records[existingIndex] = updatedRecord;
            else
                records.Add(updatedRecord);

            var updatedDocument = new PerformanceHistoryDocument(
                PerformanceHistoryPolicy.SchemaVersion,
                observation.Key.ProfileId,
                observation.Key.ProfileId,
                _clock.UtcNow,
                records);

            await WriteDocumentAsync(path, updatedDocument, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    private string PathFor(string profileId)
    {
        EndpointJobLayout.EnsureSafeSegment(profileId);
        return Path.Combine(_performanceFolder, profileId + ".performance.json");
    }

    private static PerformanceHistoryDocument EmptyDocument(string profileId) =>
        new(PerformanceHistoryPolicy.SchemaVersion, profileId, profileId, DateTimeOffset.MinValue, []);

    private static async Task<PerformanceHistoryDocument?> ReadDocumentOrNullAsync(
        string path,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 4096,
                useAsync: true);
            var document = await JsonSerializer.DeserializeAsync<PerformanceHistoryDocument>(
                stream,
                Options,
                cancellationToken);

            return document?.SchemaVersion == PerformanceHistoryPolicy.SchemaVersion
                ? document
                : null;
        }
        catch (Exception ex) when (
            ex is JsonException ||
            ex is NotSupportedException ||
            ex is InvalidDataException ||
            ex is IOException)
        {
            return null;
        }
    }

    private static async Task WriteDocumentAsync(
        string path,
        PerformanceHistoryDocument document,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path)!;
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, document, Options, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            if (File.Exists(path))
                File.Replace(tempPath, path, destinationBackupFileName: null);
            else
                File.Move(tempPath, path);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }
}
