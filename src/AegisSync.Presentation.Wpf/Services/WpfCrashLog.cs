using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace AegisSync.Presentation.Wpf.Services;

// Captures dispatcher and process errors for desktop diagnostics.
internal static class WpfCrashLog
{
    private const string PathEnvironmentVariable = "AEGISSYNC_WPF_CRASH_LOG";
    private static readonly TimeSpan Retention = TimeSpan.FromHours(24);
    private static readonly object WriteGate = new();

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AegisSync",
        "crash.log");

    public static void Register(System.Windows.Application application)
    {
        CleanupExpired(ResolvePath(), () => DateTimeOffset.Now, Retention);
        application.DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    internal static void CleanupExpiredForTesting(
        string path,
        Func<DateTimeOffset> clock,
        TimeSpan retention) =>
        CleanupExpired(path, clock, retention);

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e) =>
        Write("DispatcherUnhandledException", e.Exception);

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e) =>
        Write(
            e.IsTerminating ? "UnhandledException terminating" : "UnhandledException",
            e.ExceptionObject as Exception,
            e.ExceptionObject?.ToString());

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e) =>
        Write("UnobservedTaskException", e.Exception);

    private static void Write(string kind, Exception? exception, string? fallback = null)
    {
        try
        {
            var path = ResolvePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            CleanupExpired(path, () => DateTimeOffset.Now, Retention);

            var builder = new StringBuilder()
                .AppendLine($"[{DateTimeOffset.Now:O}] {kind}")
                .AppendLine(exception?.ToString() ?? fallback ?? "<no exception object>")
                .AppendLine();

            lock (WriteGate)
            {
                using var stream = new FileStream(
                    path,
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete);
                using var writer = new StreamWriter(stream, Encoding.UTF8);
                writer.Write(builder.ToString());
            }
        }
        catch
        {
            // Crash logging must never become the crash.
        }
    }

    private static void CleanupExpired(string path, Func<DateTimeOffset> clock, TimeSpan retention)
    {
        try
        {
            if (File.Exists(path) && File.GetLastWriteTimeUtc(path) < clock().UtcDateTime - retention)
                File.Delete(path);
        }
        catch
        {
            // Crash-log cleanup is best-effort diagnostics hygiene.
        }
    }

    private static string ResolvePath()
    {
        var configured = Environment.GetEnvironmentVariable(PathEnvironmentVariable);
        return string.IsNullOrWhiteSpace(configured) ? DefaultPath : configured;
    }
}
