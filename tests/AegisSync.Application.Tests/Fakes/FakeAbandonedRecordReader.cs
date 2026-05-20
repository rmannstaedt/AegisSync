namespace AegisSync.Application.Tests;

public sealed class FakeAbandonedRecordReader : IAbandonedRecordReader
{
    public Dictionary<string, AbandonedRecord> Records { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public Task<AbandonedRecord?> TryReadAsync(string filePath, CancellationToken cancellationToken = default) =>
        Task.FromResult(Records.TryGetValue(filePath, out var rec) ? rec : null);
}
