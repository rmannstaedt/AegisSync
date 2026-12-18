using System.ComponentModel;

namespace AegisSync.Infrastructure;

// Retry only repeatable reads and publication steps. Never replay a payload rename or deletion here.
internal static class FileContention
{
    public static bool IsLock(Exception error)
    {
        if (error is FileBusyException)
            return true;
        while (error is IOException io)
        {
            if (io.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021))
                return true;
            if (io.InnerException is Win32Exception native)
                return native.NativeErrorCode is 32 or 33;
            if (io.InnerException is not IOException inner)
                break;
            error = inner;
        }
        return false;
    }

    // ReplaceFile can also leave a very short gap at the published name. Only an existing
    // journal is evidence that a missing name might be transient.
    public static async Task<T> RetryAsync<T>(string path, Func<Task<T>> action, CancellationToken ct,
        Func<bool>? expected = null, bool underAdmissionGate = false, TimeSpan? recordLimit = null,
        Func<TimeSpan>? readLimit = null)
    {
        long? started = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { return await action(); }
            catch (Exception ex) when (IsLock(ex) || ex is FileNotFoundException && expected?.Invoke() == true)
            {
                // The submission worker re-enters admission outside the gate until the full deadline.
                var locked = IsLock(ex);
                if (locked && !underAdmissionGate)
                    recordLimit ??= readLimit?.Invoke() ?? FileBusyException.RecordLimit;
                var budget = underAdmissionGate ? (locked ? TimeSpan.Zero : FileBusyException.RecordInterval)
                    : locked ? recordLimit!.Value : TimeSpan.FromSeconds(1);
                started ??= System.Diagnostics.Stopwatch.GetTimestamp();
                if (System.Diagnostics.Stopwatch.GetElapsedTime(started.Value) >= budget)
                {
                    if (IsLock(ex))
                        throw new FileBusyException(path, ex);
                    throw;
                }
                await Task.Delay(FileBusyException.RecordInterval, ct);
            }
        }
    }

    public static void Publish(string temp, string path)
    {
        if (File.Exists(path))
            File.Replace(temp, path, destinationBackupFileName: null);
        else
            File.Move(temp, path);
    }

    public static Task PublishAsync(string temp, string path, CancellationToken ct, TimeSpan? recordLimit = null) =>
        RetryAsync(path, () =>
        {
            Publish(temp, path);
            return Task.FromResult(true);
        }, ct, recordLimit: recordLimit);
}
