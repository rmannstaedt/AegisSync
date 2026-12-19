namespace AegisSync.Application;

// The signed request sets both budgets. Switching to a blocked transfer record
// must never grant a second window on a previously locked payload.
internal static class EndpointLockDeadline
{
    internal static DateTimeOffset For(EndpointFileLock file, WaitLimits waits) =>
        For(file.Since, file.RecordWait, waits);

    internal static bool Expired(EndpointWorkItemState state, DateTimeOffset now, WaitLimits waits) =>
        state.LockedSinceUtc is { } since && now >= For(since, state.RecordWait, waits);

    private static DateTimeOffset For(DateTimeOffset since, TransferRecordWait? record, WaitLimits waits)
    {
        if (record is null)
            return since.AddMinutes(waits.FileLockMinutes);
        var deadline = record.SinceUtc.AddMinutes(waits.TransferRecordMinutes);
        if (record.PayloadSinceUtc is { } start && start.AddMinutes(waits.FileLockMinutes) < deadline)
            return start.AddMinutes(waits.FileLockMinutes);
        return deadline;
    }
}
