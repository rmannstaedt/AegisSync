namespace AegisSync.Application;

public enum PreflightSeverity { Info, Warning, Error }

public sealed record PreflightCheckResult(
    PreflightSeverity Severity,
    string Code,
    string Message,
    string? Subject = null);
