using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace AegisSync.Presentation.Wpf.Services;

internal static class WpfCrashLog
{
    private const string PathEnvironmentVariable = "AEGISSYNC_WPF_CRASH_LOG";

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AegisSync",
        "crash.log");

    public static void Register(System.Windows.Application application)
    {
        application.DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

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

            var builder = new StringBuilder()
                .AppendLine($"[{DateTimeOffset.Now:O}] {kind}")
                .AppendLine(exception?.ToString() ?? fallback ?? "<no exception object>")
                .AppendLine();

            File.AppendAllText(path, builder.ToString());
        }
        catch
        {
            // Crash logging must never become the crash.
        }
    }

    private static string ResolvePath()
    {
        var configured = Environment.GetEnvironmentVariable(PathEnvironmentVariable);
        return string.IsNullOrWhiteSpace(configured) ? DefaultPath : configured;
    }
}
