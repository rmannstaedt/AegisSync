namespace AegisSync.Service.Logging;

// Manages the service diagnostic log and its rotation and retention.
internal sealed class DiagnosticLogFile
{
    private const string DefaultPrefix = "aegissync-service";
    private static readonly TimeSpan Retention = TimeSpan.FromHours(24);
    private const long MaxBytes = 10 * 1024 * 1024;
    private static readonly Dictionary<string, DiagnosticLogFile> Logs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object LogsGate = new();

    private readonly object _gate = new();
    private readonly string _directory;
    private readonly string _prefix;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _retention;
    private readonly long _maxBytes;
    private int _rotationIndex;
    private string _path;

    private DiagnosticLogFile(
        string directory,
        string prefix,
        Func<DateTimeOffset> clock,
        TimeSpan retention,
        long maxBytes)
    {
        _directory = directory;
        _prefix = prefix;
        _clock = clock;
        _retention = retention;
        _maxBytes = maxBytes;
        _path = BuildPath(_directory, _prefix, _clock(), Environment.ProcessId, 0);
    }

    public string FilePath => _path;

    public static void Append(string path, string text)
    {
        ForBasePath(path).Append(text);
    }

    public static string CurrentPath(string path) => ForBasePath(path).FilePath;

    internal static DiagnosticLogFile CreateForTesting(
        string directory,
        Func<DateTimeOffset> clock,
        TimeSpan retention,
        long maxBytes) =>
        new(directory, DefaultPrefix, clock, retention, maxBytes);

    public void Append(string text)
    {
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(_directory);
                CleanupExpired();
                RotateIfNeeded();
                using var stream = new FileStream(
                    _path,
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.ReadWrite);
                using var writer = new StreamWriter(stream);
                writer.Write(text);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine(
                $"[AegisSync.Service] Failed to write diagnostic log '{_path}': {ex.Message}");
        }
    }

    private static DiagnosticLogFile ForBasePath(string path)
    {
        lock (LogsGate)
        {
            if (Logs.TryGetValue(path, out var log))
                return log;

            var directory = Path.GetDirectoryName(path) ?? Environment.CurrentDirectory;
            var prefix = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrWhiteSpace(prefix))
                prefix = DefaultPrefix;

            log = new DiagnosticLogFile(directory, prefix, () => DateTimeOffset.Now, Retention, MaxBytes);
            Logs[path] = log;
            return log;
        }
    }

    private static string BuildPath(
        string directory,
        string prefix,
        DateTimeOffset timestamp,
        int processId,
        int rotationIndex)
    {
        var suffix = rotationIndex == 0 ? "" : $"-{rotationIndex}";
        return Path.Combine(
            directory,
            $"{prefix}-{timestamp:yyyyMMdd-HHmmss}-{processId}{suffix}.log");
    }

    private void CleanupExpired()
    {
        var cutoff = _clock().UtcDateTime - _retention;
        DeleteIfExpired(Path.Combine(_directory, $"{_prefix}.log"), cutoff);
        foreach (var file in Directory.EnumerateFiles(_directory, $"{_prefix}-*.log"))
        {
            if (string.Equals(file, _path, StringComparison.OrdinalIgnoreCase))
                continue;

            DeleteIfExpired(file, cutoff);
        }
    }

    private static void DeleteIfExpired(string path, DateTime cutoffUtc)
    {
        if (File.Exists(path) && File.GetLastWriteTimeUtc(path) < cutoffUtc)
            File.Delete(path);
    }

    private void RotateIfNeeded()
    {
        if (!File.Exists(_path) || new FileInfo(_path).Length < _maxBytes)
            return;

        _rotationIndex++;
        _path = BuildPath(_directory, _prefix, _clock(), Environment.ProcessId, _rotationIndex);
    }
}
