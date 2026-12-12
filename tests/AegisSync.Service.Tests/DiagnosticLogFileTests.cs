namespace AegisSync.Service.Tests;

// Verifies diagnostic log file behavior against its callers' expectations.
public sealed class DiagnosticLogFileTests
{
    [Fact]
    public void AppendRemovesOnlyExpiredServiceRuntimeLogs()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"aegissync-service-log-test-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(directory);
            var legacyRuntimeLog = Path.Combine(directory, "aegissync-service.log");
            var oldRuntimeLog = Path.Combine(directory, "aegissync-service-20000101-000000-1.log");
            var currentRuntimeLog = Path.Combine(directory, "aegissync-service-20260614-120000-1.log");
            var jobHistory = Path.Combine(directory, "job-action-history.jsonl");
            File.WriteAllText(legacyRuntimeLog, "legacy");
            File.WriteAllText(oldRuntimeLog, "old");
            File.WriteAllText(currentRuntimeLog, "current");
            File.WriteAllText(jobHistory, "audit");
            File.SetLastWriteTimeUtc(legacyRuntimeLog, new DateTime(2026, 6, 13, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(oldRuntimeLog, new DateTime(2026, 6, 13, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(currentRuntimeLog, new DateTime(2026, 6, 14, 11, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(jobHistory, new DateTime(2026, 6, 13, 0, 0, 0, DateTimeKind.Utc));

            var log = AegisSync.Service.Logging.DiagnosticLogFile.CreateForTesting(
                directory,
                () => new DateTimeOffset(2026, 6, 14, 12, 30, 0, TimeSpan.Zero),
                TimeSpan.FromHours(24),
                maxBytes: 1024);

            log.Append("hello");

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
}
