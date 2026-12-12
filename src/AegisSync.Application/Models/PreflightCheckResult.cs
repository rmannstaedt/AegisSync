namespace AegisSync.Application;

// Distinguishes blocking issues, warnings and informational preflight observations.
public enum PreflightSeverity { Info, Warning, Error }

// Describes one preflight observation and the folder pair or path it concerns.
public sealed record PreflightCheckResult(
    PreflightSeverity Severity,
    string Code,
    string Message,
    string? Subject = null);
