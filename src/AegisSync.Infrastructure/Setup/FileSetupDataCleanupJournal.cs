namespace AegisSync.Infrastructure;

// Persists progress through an approved setup cleanup.
public sealed class FileSetupDataCleanupJournal(string submitFolder) : ISetupDataCleanupJournal
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public async Task SaveAsync(SetupDataCleanupAttempt attempt, CancellationToken cancellationToken = default)
    {
        var folder = Path.Combine(FileSetupWorkGate.StateDirectory(submitFolder), "cleanup");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{attempt.OperationId:N}.json");
        var temporary = path + ".tmp";
        try
        {
            await using (var stream = new FileStream(
                temporary, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, attempt, Options, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
