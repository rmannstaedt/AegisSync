namespace AegisSync.Application;

// Carries the requested inputs for scan across the caller boundary.
public sealed record ScanRequest(
    string RootPath,
    string OutputPath,
    string FolderPairId = "",
    string RunId = "",
    bool ComputeHash = false,
    IReadOnlyList<string>? HashRelativePaths = null,
    bool IncludeDirectories = false,
    ObservedSyncRoot? ObservedRoot = null,
    bool RootObservationOnly = false)
{
    internal WaitLimits Waits { get; init; } = WaitLimits.Defaults;
    internal Func<TimeSpan, Task>? YieldLane { get; init; }
    internal IEndpointLockJournal? LockJournal { get; init; }
    internal string? LockJournalPath { get; init; }
}
