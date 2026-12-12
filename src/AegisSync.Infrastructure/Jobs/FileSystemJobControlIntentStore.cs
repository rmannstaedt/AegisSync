namespace AegisSync.Infrastructure;

// Stores durable operator intents for delivery after an orchestrator restart.
public sealed class FileSystemJobControlIntentStore(string jobsRoot) : IJobControlIntentStore
{
    private readonly string _path = Path.Combine(jobsRoot, ".aegissync-control", "intents.json");
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public IReadOnlyList<JobControlIntent> Read()
    {
        try
        {
            using var stream = File.OpenRead(_path);
            var intents = JsonSerializer.Deserialize<JobControlIntent[]>(stream, Options)
                ?? throw new InvalidDataException("The job control ledger is empty.");
            if (intents.Any(intent => !EndpointJobLayout.IsSafeSegment(intent.RunId) ||
                intent.Revision <= 0 || !Enum.IsDefined(intent.Mode)))
                throw new InvalidDataException("The job control ledger contains an invalid entry.");
            return intents;
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    public void Save(IReadOnlyCollection<JobControlIntent> intents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, intents, Options);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, _path, overwrite: true);
    }
}
