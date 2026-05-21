namespace AegisSync.Application.Tests;

public sealed class FakeAbandonedRecordWriter : IAbandonedRecordWriter
{
    private readonly FakeFileSystem? _fs;
    public List<(AbandonedRecord Record, string Path)> Written { get; } = [];

    public FakeAbandonedRecordWriter(FakeFileSystem? fs = null) => _fs = fs;

    public Task WriteAsync(AbandonedRecord record, string filePath, CancellationToken cancellationToken = default)
    {
        Written.Add((record, filePath));
        _fs?.AddFile(filePath, "{}"u8.ToArray(), DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }
}
