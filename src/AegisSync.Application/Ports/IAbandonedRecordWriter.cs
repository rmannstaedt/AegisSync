namespace AegisSync.Application;

public interface IAbandonedRecordWriter
{
    Task WriteAsync(AbandonedRecord record, string filePath, CancellationToken cancellationToken = default);
}

public interface IAbandonedRecordReader
{
    Task<AbandonedRecord?> TryReadAsync(string filePath, CancellationToken cancellationToken = default);
}
