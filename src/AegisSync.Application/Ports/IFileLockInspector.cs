namespace AegisSync.Application;

// Each endpoint can identify local contention and optionally name applications using the file.
public interface IFileLockInspector
{
    bool IsFileLocked(Exception error);
    string? DescribeFileUsers(string path);
}

// Distinguishes temporary contention on an internal record from absence or corrupt data.
public sealed class FileBusyException(string path, Exception cause)
    : IOException($"Temporarily locked, waiting for access to '{path}'. {cause.Message}", cause)
{
    public string FilePath { get; } = path;
    public bool TransferRecord { get; init; }
    public static readonly TimeSpan RecordInterval = TimeSpan.FromMilliseconds(50);
    public static readonly TimeSpan RecordLimit = TimeSpan.FromMinutes(WaitLimits.Defaults.JobRecordMinutes);
}
