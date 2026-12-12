namespace AegisSync.Presentation.Wpf.Tests;

// Verifies UI runtime log behavior against its callers' expectations.
public sealed class UiRuntimeLogTests
{
    [Fact]
    public void WriteRemovesOnlyExpiredUiRuntimeLogs()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"aegissync-ui-log-test-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(directory);
            var legacyRuntimeLog = Path.Combine(directory, "aegissync-ui.log");
            var oldRuntimeLog = Path.Combine(directory, "aegissync-ui-20000101-000000-1.log");
            var currentRuntimeLog = Path.Combine(directory, "aegissync-ui-20260614-120000-1.log");
            var jobHistory = Path.Combine(directory, "job-action-history.jsonl");
            File.WriteAllText(legacyRuntimeLog, "legacy");
            File.WriteAllText(oldRuntimeLog, "old");
            File.WriteAllText(currentRuntimeLog, "current");
            File.WriteAllText(jobHistory, "audit");
            File.SetLastWriteTimeUtc(legacyRuntimeLog, new DateTime(2026, 6, 13, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(oldRuntimeLog, new DateTime(2026, 6, 13, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(currentRuntimeLog, new DateTime(2026, 6, 14, 11, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(jobHistory, new DateTime(2026, 6, 13, 0, 0, 0, DateTimeKind.Utc));

            var log = AegisSync.Presentation.Wpf.Services.UiRuntimeLog.CreateForTesting(
                directory,
                () => new DateTimeOffset(2026, 6, 14, 12, 30, 0, TimeSpan.Zero),
                TimeSpan.FromHours(24),
                maxBytes: 1024);

            log.Write("hello");

            Assert.False(File.Exists(legacyRuntimeLog));
            Assert.False(File.Exists(oldRuntimeLog));
            Assert.True(File.Exists(currentRuntimeLog));
            Assert.True(File.Exists(jobHistory));
            Assert.Contains("hello", File.ReadAllText(log.FilePath));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void WritePreservesLineWhileAppendHandleIsOpen()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"aegissync-ui-log-test-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(directory);
            var log = AegisSync.Presentation.Wpf.Services.UiRuntimeLog.CreateForTesting(
                directory,
                () => new DateTimeOffset(2026, 6, 14, 12, 30, 0, TimeSpan.Zero),
                TimeSpan.FromHours(24),
                maxBytes: 1024);

            log.Write("first");

            using var appendHandle = new FileStream(
                log.FilePath,
                FileMode.Append,
                FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete);

            log.Write("second");

            Assert.Contains("second", ReadAllTextCooperatively(log.FilePath));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void CrashLogCleanupRemovesExpiredCrashLogButLeavesJobHistory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"aegissync-crash-log-test-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(directory);
            var crashLog = Path.Combine(directory, "crash.log");
            var jobHistory = Path.Combine(directory, "job-action-history.jsonl");
            File.WriteAllText(crashLog, "old crash");
            File.WriteAllText(jobHistory, "audit");
            File.SetLastWriteTimeUtc(crashLog, new DateTime(2026, 6, 13, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(jobHistory, new DateTime(2026, 6, 13, 0, 0, 0, DateTimeKind.Utc));

            AegisSync.Presentation.Wpf.Services.WpfCrashLog.CleanupExpiredForTesting(
                crashLog,
                () => new DateTimeOffset(2026, 6, 14, 12, 30, 0, TimeSpan.Zero),
                TimeSpan.FromHours(24));

            Assert.False(File.Exists(crashLog));
            Assert.True(File.Exists(jobHistory));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void CrashLogPreservesLineWhileAppendHandleIsOpen()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"aegissync-crash-log-test-{Guid.NewGuid():N}");
        var previousPath = Environment.GetEnvironmentVariable("AEGISSYNC_WPF_CRASH_LOG");
        try
        {
            Directory.CreateDirectory(directory);
            var crashLog = Path.Combine(directory, "crash.log");
            Environment.SetEnvironmentVariable("AEGISSYNC_WPF_CRASH_LOG", crashLog);

            WriteCrashLogForTesting("first");

            using var appendHandle = new FileStream(
                crashLog,
                FileMode.Append,
                FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete);

            WriteCrashLogForTesting("second");

            Assert.Contains("second", ReadAllTextCooperatively(crashLog));
        }
        finally
        {
            Environment.SetEnvironmentVariable("AEGISSYNC_WPF_CRASH_LOG", previousPath);
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static void WriteCrashLogForTesting(string message)
    {
        var method = typeof(AegisSync.Presentation.Wpf.Services.WpfCrashLog).GetMethod(
            "Write",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method);
        method.Invoke(null, ["Test", null, message]);
    }

    private static string ReadAllTextCooperatively(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
