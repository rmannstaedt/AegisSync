using System.IO;

namespace AegisSync.Presentation.Wpf.Services;

// Writes WPF diagnostic events without affecting service execution.
public sealed class UiRuntimeLog
{
    private const string Prefix = "aegissync-ui";
    private static readonly TimeSpan Retention = TimeSpan.FromHours(24);
    private const long MaxBytes = 10 * 1024 * 1024;

    public static string DefaultDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AegisSync",
            "logs");

    public static string DefaultPath =>
        RuntimeLogFile.BuildPath(DefaultDirectory, Prefix, DateTimeOffset.Now, Environment.ProcessId, 0);

    private readonly RuntimeLogFile _logFile;

    public UiRuntimeLog()
        : this(new RuntimeLogFile(DefaultDirectory, Prefix, () => DateTimeOffset.Now, Retention, MaxBytes))
    {
    }

    public UiRuntimeLog(string path)
        : this(new RuntimeLogFile(
            Path.GetDirectoryName(path) ?? Environment.CurrentDirectory,
            Path.GetFileNameWithoutExtension(path),
            () => DateTimeOffset.Now,
            Retention,
            MaxBytes))
    {
    }

    private UiRuntimeLog(RuntimeLogFile logFile)
    {
        _logFile = logFile;
    }

    public string FilePath => _logFile.FilePath;

    internal static UiRuntimeLog CreateForTesting(
        string directory,
        Func<DateTimeOffset> clock,
        TimeSpan retention,
        long maxBytes) =>
        new(new RuntimeLogFile(directory, Prefix, clock, retention, maxBytes));

    public void Write(string message) => _logFile.Append(message);

    // Keeps runtime log file information together while UI runtime log processes it.
    private sealed class RuntimeLogFile(
        string directory,
        string prefix,
        Func<DateTimeOffset> clock,
        TimeSpan retention,
        long maxBytes)
    {
        private readonly object _gate = new();
        private int _rotationIndex;
        private string _path = BuildPath(directory, prefix, clock(), Environment.ProcessId, 0);

        public string FilePath => _path;

        public static string BuildPath(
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

        public void Append(string message)
        {
            lock (_gate)
            {
                try
                {
                    Directory.CreateDirectory(directory);
                    CleanupExpired();
                    RotateIfNeeded();
                    var line = $"[{clock():O}] {message}{Environment.NewLine}";
                    using var stream = new FileStream(
                        _path,
                        FileMode.Append,
                        FileAccess.Write,
                        FileShare.ReadWrite | FileShare.Delete);
                    using var writer = new StreamWriter(stream);
                    writer.Write(line);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.WriteLine(
                        $"[AegisSync.UI] Failed to write runtime log '{_path}': {ex.Message}");
                }
            }
        }

        private void CleanupExpired()
        {
            var cutoff = clock().UtcDateTime - retention;
            DeleteIfExpired(Path.Combine(directory, $"{prefix}.log"), cutoff);
            foreach (var file in Directory.EnumerateFiles(directory, $"{prefix}-*.log"))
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
            if (!File.Exists(_path) || new FileInfo(_path).Length < maxBytes)
                return;

            _rotationIndex++;
            _path = BuildPath(directory, prefix, clock(), Environment.ProcessId, _rotationIndex);
        }
    }
}
